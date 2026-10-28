// Molecular Viewer — GROMACS XTC trajectory reader.
//
// Faithful C# port of libxdrfile's XTC decompression (xdrfile.c:
// xdrfile_decompress_coord_float, decodebits, decodeints, sizeofint(s) — the
// bit-exact integer compression by Frans v. Hoesel). Coordinates come out in
// nanometers, big-endian XDR throughout. Supports random access via a frame
// offset index built by scanning the file once (frame sizes are either fixed
// for tiny systems (natoms ≤ 9, raw floats) or encoded in the frame itself).

using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace MolecularViewer
{
    public class XtcReader : IDisposable
    {
        const int Magic = 1995;
        const int FirstIdx = 9;

        // per the xdrfile magicints table (magicints[FirstIdx-1] == 0)
        static readonly int[] MagicInts =
        {
            0, 0, 0, 0, 0, 0, 0, 0, 0, 8,
            10, 12, 16, 20, 25, 32, 40, 50, 64, 80,
            101, 128, 161, 203, 256, 322, 406, 512, 645, 812,
            1024, 1290, 1625, 2048, 2580, 3250, 4096, 5060, 6501, 8192,
            10321, 13003, 16384, 20642, 26007, 32768, 41285, 52015, 65536, 82570,
            104031, 131072, 165140, 208063, 262144, 330280, 416127, 524287, 660561, 832255,
            1048576, 1321122, 1664510, 2097152, 2642245, 3329021, 4194304, 5284491, 6658042, 8388607,
            10568983, 13316085, 16777216
        };

        readonly FileStream _stream;
        readonly byte[] _word = new byte[4];

        public int AtomCount { get; }
        public int FrameCount => _offsets.Count;

        readonly List<long> _offsets = new List<long>();

        public class Frame
        {
            public int Step;
            public float Time;
            public Vector3[] PositionsNm; // nanometers, like the file
        }

        public XtcReader(string path)
        {
            _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                if (ReadInt() != Magic) throw new InvalidDataException("not an XTC file (magic mismatch)");
                AtomCount = ReadInt();
                BuildFrameIndex();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        void BuildFrameIndex()
        {
            long length = _stream.Length;
            long pos = 0;
            while (pos + 16 <= length)
            {
                _offsets.Add(pos);
                _stream.Seek(pos + 4, SeekOrigin.Begin);
                int natoms = ReadInt();
                if (natoms != AtomCount) throw new InvalidDataException($"inconsistent atom count in frame {_offsets.Count}: {natoms} != {AtomCount}");
                if (natoms <= 9)
                {
                    pos += 56 + 12 * natoms; // small header + raw floats
                }
                else
                {
                    _stream.Seek(pos + 88, SeekOrigin.Begin);
                    int coordBytes = ReadInt();
                    pos += 88 + 4 + ((coordBytes + 3) & ~3); // header(88) + length + opaque block (4-aligned)
                }
            }
            if (_offsets.Count == 0) throw new InvalidDataException("XTC file contains no frames");
        }

        /// <summary>Decode one frame. Positions in nanometers.</summary>
        public Frame ReadFrame(int index)
        {
            if (index < 0 || index >= _offsets.Count) throw new ArgumentOutOfRangeException(nameof(index));
            _stream.Seek(_offsets[index], SeekOrigin.Begin);

            if (ReadInt() != Magic) throw new InvalidDataException("magic mismatch in frame");
            int natoms = ReadInt();
            var frame = new Frame
            {
                Step = ReadInt(),
                Time = ReadFloat(),
            };
            _stream.Seek(36, SeekOrigin.Current); // 3x3 box, unused here
            frame.PositionsNm = new Vector3[natoms];

            if (natoms <= 9)
            {
                // uncompressed path: raw floats
                for (int atomIdx = 0; atomIdx < natoms; atomIdx++)
                    frame.PositionsNm[atomIdx] = new Vector3(ReadFloat(), ReadFloat(), ReadFloat());
                return frame;
            }

            if (ReadInt() != natoms) throw new InvalidDataException("coordinate block atom count mismatch");
            float precision = ReadFloat();
            float invPrecision = 1f / precision;

            var minInt = new[] { ReadInt(), ReadInt(), ReadInt() };
            var maxInt = new[] { ReadInt(), ReadInt(), ReadInt() };
            var sizeInt = new uint[]
            {
                (uint)(maxInt[0] - minInt[0] + 1),
                (uint)(maxInt[1] - minInt[1] + 1),
                (uint)(maxInt[2] - minInt[2] + 1)
            };

            int bitsize;
            var bitsizeInt = new int[3];
            if ((sizeInt[0] | sizeInt[1] | sizeInt[2]) > 0xffffff)
            {
                bitsizeInt[0] = SizeOfInt(sizeInt[0]);
                bitsizeInt[1] = SizeOfInt(sizeInt[1]);
                bitsizeInt[2] = SizeOfInt(sizeInt[2]);
                bitsize = 0; // flag: per-axis large sizes
            }
            else
            {
                bitsize = SizeOfInts(sizeInt);
            }

            int smallidx = ReadInt();
            int initialSmallidx = smallidx;
            int tmp = smallidx - 1;
            tmp = FirstIdx > tmp ? FirstIdx : tmp;
            int smaller = MagicInts[tmp] / 2;
            int smallnum = MagicInts[smallidx] / 2;
            uint smallSize = (uint)MagicInts[smallidx];

            int blobLength = ReadInt();
            var blob = new byte[blobLength];
            int read = 0;
            while (read < blobLength)
            {
                int n = _stream.Read(blob, read, blobLength - read);
                if (n == 0) throw new InvalidDataException("truncated XTC coordinate block");
                read += n;
            }

            // ---- bit-level decompression (port of xdrfile_decompress_coord_float)
            int cnt = 0;
            uint lastBits = 0, lastByte = 0;
            var ints = new int[natoms * 3];
            var sizes = new[] { smallSize, smallSize, smallSize }; // refreshed as smallidx moves
            int outIdx = 0;
            int i = 0;
            // run persists across chunks: flag=0 means "same run length as the
            // previous chunk" (libxdrfile keeps it at function scope); is_smaller
            // is re-read per chunk (0 when the flag bit is absent)
            int isSmaller = 0, run = 0;
            while (i < natoms)
            {
                int tc = i * 3;
                if (bitsize == 0)
                {
                    ints[tc] = DecodeBits(blob, ref cnt, ref lastBits, ref lastByte, bitsizeInt[0]) + minInt[0];
                    ints[tc + 1] = DecodeBits(blob, ref cnt, ref lastBits, ref lastByte, bitsizeInt[1]) + minInt[1];
                    ints[tc + 2] = DecodeBits(blob, ref cnt, ref lastBits, ref lastByte, bitsizeInt[2]) + minInt[2];
                }
                else
                {
                    DecodeInts(blob, ref cnt, ref lastBits, ref lastByte, 3, bitsize, sizeInt, ints, tc);
                    ints[tc] += minInt[0];
                    ints[tc + 1] += minInt[1];
                    ints[tc + 2] += minInt[2];
                }
                i++;

                int prevX = ints[tc], prevY = ints[tc + 1], prevZ = ints[tc + 2];

                int flag = DecodeBits(blob, ref cnt, ref lastBits, ref lastByte, 1);
                isSmaller = 0;
                if (flag == 1)
                {
                    run = DecodeBits(blob, ref cnt, ref lastBits, ref lastByte, 5);
                    isSmaller = run % 3;
                    run -= isSmaller;
                    isSmaller--;
                }

                if (outIdx + run + 1 > natoms) throw new InvalidDataException("buffer overrun during XTC decompression");

                if (run > 0)
                {
                    tc += 3;
                    for (int k = 0; k < run; k += 3)
                    {
                        DecodeInts(blob, ref cnt, ref lastBits, ref lastByte, 3, smallidx, sizes, ints, tc);
                        i++;
                        ints[tc] += prevX - smallnum;
                        ints[tc + 1] += prevY - smallnum;
                        ints[tc + 2] += prevZ - smallnum;
                        if (k == 0)
                        {
                            // interchange first with second atom for better
                            // compression of water molecules (xdrfile quirk)
                            int t = ints[tc]; ints[tc] = prevX; prevX = t;
                            t = ints[tc + 1]; ints[tc + 1] = prevY; prevY = t;
                            t = ints[tc + 2]; ints[tc + 2] = prevZ; prevZ = t;
                            frame.PositionsNm[outIdx++] = new Vector3(prevX * invPrecision, prevY * invPrecision, prevZ * invPrecision);
                        }
                        else
                        {
                            prevX = ints[tc]; prevY = ints[tc + 1]; prevZ = ints[tc + 2];
                        }
                        frame.PositionsNm[outIdx++] = new Vector3(ints[tc] * invPrecision, ints[tc + 1] * invPrecision, ints[tc + 2] * invPrecision);
                    }
                }
                else
                {
                    frame.PositionsNm[outIdx++] = new Vector3(ints[tc] * invPrecision, ints[tc + 1] * invPrecision, ints[tc + 2] * invPrecision);
                }

                smallidx += isSmaller;
                if (isSmaller < 0)
                {
                    smallnum = smaller;
                    smaller = smallidx > FirstIdx ? MagicInts[smallidx - 1] / 2 : 0;
                }
                else if (isSmaller > 0)
                {
                    smaller = smallnum;
                    smallnum = MagicInts[smallidx] / 2;
                }
                sizes[0] = sizes[1] = sizes[2] = (uint)MagicInts[smallidx]; // refresh with smallidx!
                if (i >= 2385 && i <= 2392)
                    Debug.Log($"[XTC DBG2] i={i} smallidx={smallidx} ints[{tc}]=[{ints[tc]},{ints[tc + 1]},{ints[tc + 2]}]");
                if (MagicInts[smallidx] == 0)
                    throw new InvalidDataException(
                        $"invalid smallidx {smallidx} after {i}/{natoms} atoms (hdr: prec={precision}, " +
                        $"min=[{minInt[0]},{minInt[1]},{minInt[2]}], max=[{maxInt[0]},{maxInt[1]},{maxInt[2]}], " +
                        $"smallidx0={initialSmallidx}, bitsize={bitsize}, blob={blob.Length})");
            }
            if (outIdx != natoms) throw new InvalidDataException($"decoded {outIdx} of {natoms} atoms");
            return frame;
        }

        // ------------------------------------------------------------------ bit decoding

        // lastBits/lastByte are unsigned in libxdrfile — logical shifts matter once the
        // bit accumulator passes 2^31 (int would sign-extend and corrupt the stream)
        static int DecodeBits(byte[] cbuf, ref int cnt, ref uint lastBits, ref uint lastByte, int numBits)
        {
            int mask = (1 << numBits) - 1;
            int num = 0;
            while (numBits >= 8)
            {
                lastByte = (lastByte << 8) | cbuf[cnt++];
                num |= (int)(lastByte >> (int)lastBits) << (numBits - 8);
                numBits -= 8;
            }
            if (numBits > 0)
            {
                if (lastBits < numBits)
                {
                    lastBits += 8;
                    lastByte = (lastByte << 8) | cbuf[cnt++];
                }
                lastBits -= (uint)numBits;
                num |= (int)((lastByte >> (int)lastBits) & (uint)((1 << numBits) - 1));
            }
            return num & mask;
        }

        static void DecodeInts(byte[] cbuf, ref int cnt, ref uint lastBits, ref uint lastByte,
            int numInts, int numBits, uint[] sizes, int[] nums, int offset)
        {
            Span<int> bytes = stackalloc int[32];
            bytes[1] = bytes[2] = bytes[3] = 0;
            int numBytes = 0;
            while (numBits > 8)
            {
                bytes[numBytes++] = DecodeBits(cbuf, ref cnt, ref lastBits, ref lastByte, 8);
                numBits -= 8;
            }
            if (numBits > 0) bytes[numBytes++] = DecodeBits(cbuf, ref cnt, ref lastBits, ref lastByte, numBits);

            for (int i = numInts - 1; i > 0; i--)
            {
                int num = 0;
                for (int j = numBytes - 1; j >= 0; j--)
                {
                    num = (num << 8) | bytes[j];
                    int p = num / (int)sizes[i];
                    bytes[j] = p;
                    num -= p * (int)sizes[i];
                }
                nums[offset + i] = num;
            }
            nums[offset] = bytes[0] | (bytes[1] << 8) | (bytes[2] << 16) | (bytes[3] << 24);
        }

        static int SizeOfInt(uint size)
        {
            uint num = 1;
            int bits = 0;
            while (size >= num && bits < 32)
            {
                bits++;
                num <<= 1;
            }
            return bits;
        }

        static int SizeOfInts(uint[] sizes)
        {
            var bytes = new uint[32];
            bytes[0] = 1; // the C reference seeds the big-integer product with 1 —
                          // starting from 0 returns bits=0, which collides with the
                          // per-axis flag in the decompressor
            int numBytes = 1;
            for (int i = 0; i < sizes.Length; i++)
            {
                uint tmp = 0;
                int bytecnt;
                for (bytecnt = 0; bytecnt < numBytes; bytecnt++)
                {
                    tmp = bytes[bytecnt] * sizes[i] + tmp;
                    bytes[bytecnt] = tmp & 0xff;
                    tmp >>= 8;
                }
                while (tmp != 0)
                {
                    bytes[bytecnt++] = tmp & 0xff;
                    tmp >>= 8;
                }
                numBytes = bytecnt;
            }
            int num = 1;
            numBytes--;
            int numBits = 0;
            while (bytes[numBytes] >= num)
            {
                numBits++;
                num *= 2;
            }
            return numBits + numBytes * 8;
        }

        // ------------------------------------------------------------------ XDR primitives

        int ReadInt()
        {
            ReadWord();
            return (_word[0] << 24) | (_word[1] << 16) | (_word[2] << 8) | _word[3];
        }

        float ReadFloat()
        {
            ReadWord();
            uint bits = (uint)((_word[0] << 24) | (_word[1] << 16) | (_word[2] << 8) | _word[3]);
            return BitConverter.Int32BitsToSingle((int)bits);
        }

        void ReadWord()
        {
            int total = 0;
            while (total < 4)
            {
                int n = _stream.Read(_word, total, 4 - total);
                if (n == 0) throw new EndOfStreamException("unexpected end of XTC file");
                total += n;
            }
        }

        public void Dispose() => _stream?.Dispose();
    }
}
