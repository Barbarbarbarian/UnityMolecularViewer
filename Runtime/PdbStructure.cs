// Molecular Viewer — PDB structure parsing.
//
// Parses legacy RCSB PDB coordinate files (fixed 80-column records) into
// render-ready data: per-atom element/position/chain plus per-residue
// secondary-structure assignment derived from HELIX/SHEET records.
//
// Column layout (1-based, per PDB spec v3.3):
//   ATOM/HETATM: record 1-6 | serial 7-11 | name 13-16 | altLoc 17 | resName 18-20
//                | chain 22 | resSeq 23-26 | x 31-38 | y 39-46 | z 47-54
//                | occupancy 55-60 | tempFactor 61-66 | element 77-78
//   HELIX:       initResName 16-18 | initChain 20 | initSeq 22-25
//                | endResName 28-30 | endChain 32 | endSeq 34-37
//   SHEET:       initResName 18-20 | initChain 22 | initSeq 23-26
//                | endResName 29-31 | endChain 33 | endSeq 34-37
//
// Polymer (ATOM) connectivity is NOT stored in legacy PDB — bonds must be
// inferred (not needed for spacefill/cartoon, so not parsed here).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace MolecularViewer
{
    public enum SecondaryStructure
    {
        Coil = 0,
        Helix = 1,
        Sheet = 2
    }

    public struct PdbAtom
    {
        public byte ElementId;   // index into PdbElements.Table
        public Vector3 Position; // Å
        public byte ChainIndex;  // index into PdbStructure.Chains
        public bool Polymer;     // true = ATOM record, false = HETATM
        public int Serial;       // 1-based atom serial in the source file — maps
                                 // structure atoms onto trajectory-frame indices
        public int ResidueIndex; // index into the parent chain's Residues (-1 = non-polymer)
    }

    public class PdbResidue
    {
        public int Seq;
        public string Name;
        public int Index = -1;  // index into the owning chain's Residues (assigned on creation)
        public int CaAtom = -1; // index into PdbStructure.Atoms, -1 = not resolved
        public int OAtom = -1;  // carbonyl oxygen, -1 = not resolved
        public SecondaryStructure SS = SecondaryStructure.Coil;
    }

    public class PdbChain
    {
        public char Id;
        public string SubunitName;
        public List<PdbResidue> Residues = new List<PdbResidue>();
        public Dictionary<int, PdbResidue> BySeq = new Dictionary<int, PdbResidue>();

        /// <summary>Short GameObject-friendly name from the COMPND molecule name:
        /// "ATP SYNTHASE SUBUNIT ALPHA, MITOCHONDRIAL" → "alpha_A"; a chain without a
        /// parsed name falls back to "chain_X" (blank ids become "x").</summary>
        public string DisplayName()
        {
            string name = SubunitName ?? "";
            int cut = name.IndexOf(',');
            if (cut > 0) name = name.Substring(0, cut);
            name = name.Trim().ToLowerInvariant();
            const string synthasePrefix = "atp synthase ";
            if (name.StartsWith(synthasePrefix, StringComparison.Ordinal)) name = name.Substring(synthasePrefix.Length);
            const string subunitPrefix = "subunit ";
            if (name.StartsWith(subunitPrefix, StringComparison.Ordinal)) name = name.Substring(subunitPrefix.Length);
            name = name.Trim();
            if (name.Length == 0) name = "chain";
            var idChar = char.IsLetterOrDigit(Id) ? Id.ToString() : "x";
            return name + "_" + idChar;
        }
    }

    /// <summary>Parsed PDB file. Coordinates are kept in Å; render code applies
    /// scale + centering via <see cref="BuildPosRadius"/> / <see cref="ScaledPosition"/>.</summary>
    public class PdbStructure
    {
        public string Title = "";
        public List<PdbAtom> Atoms = new List<PdbAtom>();
        public List<PdbChain> Chains = new List<PdbChain>();
        public Bounds Bounds; // Å, over all parsed atoms
        public Vector3 Center => Bounds.center;

        readonly Dictionary<char, PdbChain> _chainById = new Dictionary<char, PdbChain>();
        float _minX = float.MaxValue, _minY = float.MaxValue, _minZ = float.MaxValue;
        float _maxX = float.MinValue, _maxY = float.MinValue, _maxZ = float.MinValue;

        /// <summary>Water residue names across conventions (RCSB HOH, GROMACS SOL/WAT,
        /// AMBER TIP3).</summary>
        internal static bool IsWater(string resName)
            => resName == "HOH" || resName == "DOD" || resName == "WAT" || resName == "SOL" || resName == "TIP3";

        /// <summary>Shared atom insertion for both the legacy-PDB and mmCIF parsers:
        /// chain bookkeeping, element lookup, bounds accumulation, backbone indexing.</summary>
        internal int InsertAtom(char chainId, string resName, int resSeq, int serial, string atomName,
            string elementSymbol, Vector3 position, bool polymer)
        {
            var chain = GetOrAddChain(chainId);
            byte chainIndex = (byte)Chains.IndexOf(chain);
            var atom = new PdbAtom
            {
                ElementId = (byte)PdbElements.IdOf(elementSymbol),
                Position = position,
                ChainIndex = chainIndex,
                Polymer = polymer,
                Serial = serial,
                ResidueIndex = -1
            };
            int atomIndex = Atoms.Count;
            // residue link must be set BEFORE Add: PdbAtom is a struct and the list stores a
            // copy of it — assignments after Add only touch the local, not the stored atom
            if (polymer)
            {
                var residue = EnsureResidue(chain, resSeq, resName);
                atom.ResidueIndex = residue.Index;
                if (atomName == "CA") residue.CaAtom = atomIndex;
                else if (atomName == "O") residue.OAtom = atomIndex;
            }
            Atoms.Add(atom);

            if (position.x < _minX) _minX = position.x; if (position.x > _maxX) _maxX = position.x;
            if (position.y < _minY) _minY = position.y; if (position.y > _maxY) _maxY = position.y;
            if (position.z < _minZ) _minZ = position.z; if (position.z > _maxZ) _maxZ = position.z;
            return atomIndex;
        }

        internal void FinalizeBounds()
        {
            Bounds = Atoms.Count > 0
                ? new Bounds(
                    new Vector3((_minX + _maxX) * 0.5f, (_minY + _maxY) * 0.5f, (_minZ + _maxZ) * 0.5f),
                    new Vector3(Mathf.Max(_maxX - _minX, 0.001f), Mathf.Max(_maxY - _minY, 0.001f), Mathf.Max(_maxZ - _minZ, 0.001f)))
                : new Bounds(Vector3.zero, Vector3.one * 0.001f);
        }

        public PdbChain GetOrAddChain(char id)
        {
            if (_chainById.TryGetValue(id, out var chain)) return chain;
            chain = new PdbChain { Id = id, SubunitName = "Chain " + id };
            _chainById[id] = chain;
            Chains.Add(chain);
            return chain;
        }

        /// <summary>Atom count grouped by element symbol (e.g. "C"=x, "MG"=y).</summary>
        public Dictionary<string, int> ElementCensus()
        {
            var census = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Atoms.Count; i++)
            {
                var symbol = PdbElements.Table[Atoms[i].ElementId].Symbol;
                census.TryGetValue(symbol, out var n);
                census[symbol] = n + 1;
            }
            return census;
        }

        /// <summary>Atom count per chain (index-aligned with <see cref="Chains"/>).</summary>
        public int[] AtomCountsByChain()
        {
            var counts = new int[Chains.Count];
            for (int i = 0; i < Atoms.Count; i++) counts[Atoms[i].ChainIndex]++;
            return counts;
        }

        /// <summary>Residue sequence numbers of a chain (sorted); gaps reveal disordered
        /// regions the experiment could not resolve.</summary>
        public int[] ResidueSeqs(char chainId)
        {
            var chain = _chainById.TryGetValue(chainId, out var c) ? c : null;
            if (chain == null) return new int[0];
            var seqs = new int[chain.Residues.Count];
            for (int i = 0; i < seqs.Length; i++) seqs[i] = chain.Residues[i].Seq;
            return seqs;
        }

        /// <summary>Three-letter PDB residue codes to one-letter amino acid codes. Standard 20,
        /// plus ambiguity codes (ASX/GLX), selenocysteine/pyrrolysine, the common
        /// selenomethionine expression tag (MSE), and UNK. Anything else maps to X.</summary>
        static readonly Dictionary<string, char> AminoAcidCodes = new Dictionary<string, char>(StringComparer.Ordinal)
        {
            ["ALA"] = 'A', ["ARG"] = 'R', ["ASN"] = 'N', ["ASP"] = 'D', ["CYS"] = 'C',
            ["GLN"] = 'Q', ["GLU"] = 'E', ["GLY"] = 'G', ["HIS"] = 'H', ["ILE"] = 'I',
            ["LEU"] = 'L', ["LYS"] = 'K', ["MET"] = 'M', ["PHE"] = 'F', ["PRO"] = 'P',
            ["SER"] = 'S', ["THR"] = 'T', ["TRP"] = 'W', ["TYR"] = 'Y', ["VAL"] = 'V',
            ["ASX"] = 'B', ["GLX"] = 'Z', ["SEC"] = 'U', ["PYL"] = 'O', ["MSE"] = 'M',
            ["UNK"] = 'X',
        };

        /// <summary>Write one FASTA file per polymer chain into <paramref name="directory"/>
        /// ("{prefix}_chain_{Id}.fasta"). Sequences come from the ATOM-derived residues in file
        /// order; non-standard residues become X; the header records the first/last resSeq so a
        /// sequence index can be mapped back to structure numbering (numbering may be
        /// non-contiguous — the residue list, not arithmetic, is the map). Chain ids may differ
        /// only in case (6J5J has chains A..S AND a..u) and many file systems are case-sensitive
        /// in name only — a colliding id gets a numeric suffix ("_chain_a_2.fasta"). Returns the
        /// written file paths (the header always carries the true chain id).</summary>
        public List<string> WriteChainFastas(string directory, string prefix)
        {
            Directory.CreateDirectory(directory);
            var paths = new List<string>();
            var usedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var chain in Chains)
            {
                if (chain.Residues.Count == 0) continue;
                var letters = new char[chain.Residues.Count];
                for (int i = 0; i < chain.Residues.Count; i++)
                {
                    var name = chain.Residues[i].Name ?? "";
                    letters[i] = AminoAcidCodes.TryGetValue(name.ToUpperInvariant(), out var code) ? code : 'X';
                }
                string seq = new string(letters);
                string header = ">" + prefix + "_chain_" + chain.Id
                    + " subunit=" + chain.DisplayName()
                    + " residues=" + chain.Residues.Count
                    + " resSeq " + chain.Residues[0].Seq + "-" + chain.Residues[chain.Residues.Count - 1].Seq
                    + " (ATOM-derived; numbering may be non-contiguous)";
                string body = "";
                for (int i = 0; i < seq.Length; i += 60)
                    body += (i > 0 ? "\n" : "") + seq.Substring(i, Math.Min(60, seq.Length - i));
                string stem = prefix + "_chain_" + chain.Id;
                string candidate = stem;
                for (int n = 2; !usedFiles.Add(candidate); n++) candidate = stem + "_" + n;
                string path = Path.Combine(directory, candidate + ".fasta");
                File.WriteAllText(path, header + "\n" + body + "\n");
                paths.Add(path);
            }
            return paths;
        }

        /// <summary>Position of atom <paramref name="i"/> centered and scaled (Å → scene units).</summary>
        public Vector3 ScaledPosition(int i, float scale) => (Atoms[i].Position - Center) * scale;

        /// <summary>Atom positions + van-der-Waals radii as float4(x,y,z,r), centered and scaled.</summary>
        public Vector4[] BuildPosRadius(float scale)
        {
            var data = new Vector4[Atoms.Count];
            for (int i = 0; i < Atoms.Count; i++)
            {
                var p = (Atoms[i].Position - Center) * scale;
                float r = PdbElements.Table[Atoms[i].ElementId].VdwRadius * scale;
                data[i] = new Vector4(p.x, p.y, p.z, r);
            }
            return data;
        }

        /// <summary>CPK color per atom, keyed by element.</summary>
        public Vector4[] BuildElementColors()
        {
            var colors = new Vector4[Atoms.Count];
            for (int i = 0; i < Atoms.Count; i++)
            {
                var c = PdbElements.Table[Atoms[i].ElementId].Color;
                colors[i] = new Vector4(c.r, c.g, c.b, 1f);
            }
            return colors;
        }

        /// <summary>Per-chain atom color assignment using a golden-ratio hue palette.</summary>
        public Vector4[] BuildChainColors()
        {
            var colors = new Vector4[Atoms.Count];
            for (int i = 0; i < Atoms.Count; i++)
            {
                var c = ChainPaletteColor(Atoms[i].ChainIndex);
                colors[i] = new Vector4(c.r, c.g, c.b, 1f);
            }
            return colors;
        }

        /// <summary>Stable per-chain color from a golden-ratio hue walk (distinct neighbors).</summary>
        public static Color ChainPaletteColor(int chainIndex)
            => Color.HSVToRGB((chainIndex * 0.618034f) % 1f, 0.62f, 0.95f);

        // ------------------------------------------------------------------ parse

        public static PdbStructure Parse(string content, bool keepHydrogens = false)
        {
            var pdb = new PdbStructure();
            var ssRanges = new List<(char chain, int from, int to, SecondaryStructure ss)>();
            var chainNames = new Dictionary<char, string>();
            var compnd = new CompndState();
            bool seenModel = false;

            using var reader = new System.IO.StringReader(content);
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.StartsWith("MODEL", StringComparison.Ordinal))
                {
                    if (seenModel) break; // multi-model files (NMR): first model only
                    seenModel = true;
                    continue;
                }
                if (line.StartsWith("TITLE ", StringComparison.Ordinal))
                {
                    if (pdb.Title.Length < 120) pdb.Title += (pdb.Title.Length > 0 ? " " : "") + Sub(line, 10, 70);
                    continue;
                }
                if (line.StartsWith("COMPND", StringComparison.Ordinal)) { ParseCompndLine(line, compnd, chainNames); continue; }
                if (line.StartsWith("HELIX", StringComparison.Ordinal)) { ParseHelixLine(line, ssRanges); continue; }
                if (line.StartsWith("SHEET", StringComparison.Ordinal)) { ParseSheetLine(line, ssRanges); continue; }
                if (line.StartsWith("END", StringComparison.Ordinal)) break;

                bool isAtom = line.StartsWith("ATOM  ", StringComparison.Ordinal);
                bool isHet = line.StartsWith("HETATM", StringComparison.Ordinal);
                if (!isAtom && !isHet) continue;

                string resName = Sub(line, 17, 3);
                if (IsWater(resName)) continue;
                char altLoc = line.Length > 16 ? line[16] : ' ';
                if (altLoc != ' ' && altLoc != 'A') continue;       // keep first alternate location

                string elementSymbol = Sub(line, 76, 2);
                if (elementSymbol.Length == 0)
                {
                    // element column missing: fall back to leading letters of the atom name
                    string atomName = Sub(line, 12, 4);
                    int letters = 0;
                    while (letters < atomName.Length && char.IsLetter(atomName[letters])) letters++;
                    elementSymbol = atomName.Substring(0, Math.Min(letters, 2));
                }
                if (!keepHydrogens && elementSymbol.Equals("H", StringComparison.OrdinalIgnoreCase)) continue;

                char chainId = line.Length > 21 ? line[21] : ' ';
                int serial = ParseInt(Sub(line, 6, 5));
                int resSeq = ParseInt(Sub(line, 22, 4));
                float x = ParseFloat(Sub(line, 30, 8));
                float y = ParseFloat(Sub(line, 38, 8));
                float z = ParseFloat(Sub(line, 46, 8));

                pdb.InsertAtom(chainId, resName, resSeq, serial, Sub(line, 12, 4), elementSymbol, new Vector3(x, y, z), isAtom);
            }

            pdb.FinalizeBounds();

            foreach (var kv in chainNames)
                if (pdb._chainById.TryGetValue(kv.Key, out var chain))
                    chain.SubunitName = kv.Value;

            ApplySecondaryStructure(pdb, ssRanges);
            foreach (var chain in pdb.Chains)
                chain.Residues.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            return pdb;
        }

        internal static PdbResidue EnsureResidue(PdbChain chain, int seq, string name)
        {
            if (!chain.BySeq.TryGetValue(seq, out var residue))
            {
                residue = new PdbResidue { Seq = seq, Name = name, Index = chain.Residues.Count };
                chain.BySeq[seq] = residue;
                chain.Residues.Add(residue);
            }
            return residue;
        }

        internal static void ApplySecondaryStructure(PdbStructure pdb, List<(char chain, int from, int to, SecondaryStructure ss)> ranges)
        {
            foreach (var (chainId, from, to, ss) in ranges)
            {
                if (!pdb._chainById.TryGetValue(chainId, out var chain)) continue;
                foreach (var residue in chain.Residues)
                    if (residue.Seq >= from && residue.Seq <= to)
                        residue.SS = ss;
            }
        }

        // COMPND accumulator: "MOL_ID: n" starts a block; "MOLECULE: name" accumulates;
        // "CHAIN: A, B" binds the accumulated name to chains.
        class CompndState
        {
            public string MolId = "";
            public readonly List<string> NameParts = new List<string>();
            public bool NamePending;
        }

        static void ParseCompndLine(string line, CompndState compnd, Dictionary<char, string> chainNames)
        {
            string body = line.Length > 10 ? line.Substring(10).Trim() : "";
            if (body.StartsWith("MOL_ID:", StringComparison.Ordinal))
            {
                compnd.MolId = body.Substring(7).Trim(' ', ';');
                compnd.NameParts.Clear();
                compnd.NamePending = false;
            }
            else if (body.StartsWith("MOLECULE:", StringComparison.Ordinal))
            {
                compnd.NameParts.Add(body.Substring(9).Trim(' ', ';'));
                compnd.NamePending = true;
            }
            else if (body.StartsWith("CHAIN:", StringComparison.Ordinal) && compnd.NamePending)
            {
                string name = string.Join(" ", compnd.NameParts).Trim(' ', ',', ';', '.');
                if (name.Length > 60) name = name.Substring(0, 60);
                foreach (var chStr in body.Substring(6).Split(','))
                {
                    var ch = chStr.Trim().Trim(';');
                    if (ch.Length == 1 && ch != " ") chainNames[ch[0]] = name;
                }
            }
        }

        // HELIX    1 AA1 GLU A    7  ALA A   19  1 ... 13
        static void ParseHelixLine(string line, List<(char, int, int, SecondaryStructure)> ranges)
        {
            char chain = line.Length > 19 ? line[19] : ' ';
            char endChain = line.Length > 31 ? line[31] : ' ';
            int from = ParseInt(Sub(line, 21, 4));
            int to = ParseInt(Sub(line, 33, 4));
            if (chain == endChain && from > 0 && to >= from) ranges.Add((chain, from, to, SecondaryStructure.Helix));
        }

        // SHEET    1 AA1 7 GLY A  29  VAL A  31  0
        static void ParseSheetLine(string line, List<(char, int, int, SecondaryStructure)> ranges)
        {
            char chain = line.Length > 21 ? line[21] : ' ';
            char endChain = line.Length > 32 ? line[32] : ' ';
            int from = ParseInt(Sub(line, 22, 4));
            int to = ParseInt(Sub(line, 33, 4));
            if (chain == endChain && from > 0 && to >= from) ranges.Add((chain, from, to, SecondaryStructure.Sheet));
        }

        static string Sub(string line, int start, int len)
        {
            if (line.Length <= start) return "";
            return line.Substring(start, Math.Min(len, line.Length - start)).Trim();
        }

        static int ParseInt(string s)
            => int.TryParse(s, out var v) ? v : 0;

        static float ParseFloat(string s)
            => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0f;
    }

    /// <summary>Element properties: van-der-Waals radius (Å) and CPK color.
    /// Values follow common convention tables (Bondi radii / CPK-Jmol colors).</summary>
    public static class PdbElements
    {
        public struct Entry
        {
            public string Symbol;
            public float VdwRadius;
            public Color Color;

            public Entry(string symbol, float vdwRadius, float r, float g, float b)
            {
                Symbol = symbol;
                VdwRadius = vdwRadius;
                Color = new Color(r, g, b, 1f);
            }
        }

        public static readonly Entry[] Table =
        {
            new Entry("H",  1.20f, 0.90f, 0.90f, 0.90f),
            new Entry("C",  1.70f, 0.56f, 0.56f, 0.56f),
            new Entry("N",  1.55f, 0.20f, 0.30f, 0.90f),
            new Entry("O",  1.52f, 0.90f, 0.20f, 0.20f),
            new Entry("S",  1.80f, 0.95f, 0.90f, 0.30f),
            new Entry("P",  1.80f, 0.95f, 0.50f, 0.15f),
            new Entry("MG", 1.73f, 0.30f, 0.90f, 0.40f),
            new Entry("NA", 2.27f, 0.76f, 0.50f, 0.80f),
            new Entry("K",  2.75f, 0.56f, 0.12f, 0.94f),
            new Entry("CL", 1.75f, 0.30f, 0.90f, 0.30f),
            new Entry("CA", 2.31f, 0.94f, 0.85f, 0.60f),
            new Entry("FE", 2.00f, 0.80f, 0.45f, 0.20f),
            new Entry("ZN", 1.39f, 0.49f, 0.50f, 0.69f),
            new Entry("CU", 1.40f, 0.85f, 0.35f, 0.25f),
            new Entry("MN", 2.05f, 0.65f, 0.45f, 0.75f),
            new Entry("I",  1.98f, 0.58f, 0.00f, 0.58f),
            new Entry("BR", 1.85f, 0.65f, 0.16f, 0.16f),
            new Entry("SE", 1.90f, 1.00f, 0.63f, 0.00f),
            new Entry("?",  1.70f, 0.85f, 0.85f, 0.85f), // unknown elements
        };

        public static Entry Default => Table[Table.Length - 1];

        static readonly Dictionary<string, byte> _lookup = BuildLookup();

        static Dictionary<string, byte> BuildLookup()
        {
            var dict = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
            for (byte i = 0; i < Table.Length; i++)
                if (Table[i].Symbol != "?") dict[Table[i].Symbol] = i;
            return dict;
        }

        /// <summary>Element table index for a symbol; unknown symbols map to the trailing default entry.</summary>
        public static int IdOf(string symbol)
            => _lookup.TryGetValue(symbol, out var id) ? id : Table.Length - 1;
    }
}
