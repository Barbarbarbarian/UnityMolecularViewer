// Molecular Viewer — tiny text helpers shared by the PDB and mmCIF parsers
// (previously duplicated as private ParseInt in both files).

namespace MolecularViewer
{
    internal static class PdbText
    {
        /// <summary>Forgiving integer parse for fixed-column PDB fields: blank or malformed
        /// → 0 (several columns are legitimately blank in wild files).</summary>
        public static int ParseInt(string s) => int.TryParse(s, out var v) ? v : 0;
    }
}
