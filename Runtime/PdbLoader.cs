// Molecular Viewer — async PDB loading.

using System;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

namespace MolecularViewer
{
    public static class PdbLoader
    {
        /// <summary>Parse a PDB file on a background thread (3 MB files take ~0.3 s).</summary>
        public static Task<PdbStructure> LoadFromFileAsync(string path, bool keepHydrogens = false)
            => Task.Run(() => LoadFromFile(path, keepHydrogens));

        /// <summary>Parse `<project>/Assets/StreamingAssets/Pdb/<fileName>` on a background thread.</summary>
        public static Task<PdbStructure> LoadFromStreamingAssetsAsync(string fileName, bool keepHydrogens = false)
            => LoadFromFileAsync(StreamingAssetsPath(fileName), keepHydrogens);

        public static string StreamingAssetsPath(string fileName)
            => Path.Combine(Application.streamingAssetsPath, "Pdb", fileName);

        /// <summary>Synchronous parse — fine in Editor tooling; use the async variants at runtime.
        /// Format auto-detected: .cif/.mmcif or a `data_` header parses as mmCIF, else legacy PDB.</summary>
        public static PdbStructure LoadFromFile(string path, bool keepHydrogens = false)
            => ParseContent(File.ReadAllText(path), path, keepHydrogens);

        /// <summary>Parse text with format detection (mmCIF vs legacy PDB).</summary>
        public static PdbStructure ParseContent(string content, string path = null, bool keepHydrogens = false)
        {
            var ext = path != null ? Path.GetExtension(path).ToLowerInvariant() : "";
            if (ext == ".cif" || ext == ".mmcif") return MmCifParser.Parse(content, keepHydrogens);
            if (content.StartsWith("data_", StringComparison.Ordinal)) return MmCifParser.Parse(content, keepHydrogens);
            return PdbStructure.Parse(content, keepHydrogens);
        }
    }
}
