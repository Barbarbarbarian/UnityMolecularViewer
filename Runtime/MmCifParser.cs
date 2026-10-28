// Molecular Viewer — PDBx-mmCIF parsing (the successor of the legacy PDB format).
//
// Consumes the subset of the CIF syntax the render pipeline needs and emits the
// same PdbStructure as the legacy parser: the _atom_site loop (atoms), the
// _entity/_struct_asym categories (subunit names via COMPND-equivalent entity
// descriptions), and _struct_conf / _struct_sheet_range (secondary structure).
// Handles quoted values ('…' / "…"), semicolon-delimited multiline values, and
// multi-model files (first model only). Auth ids are used for chain identity so
// an mmCIF and its legacy PDB twin parse to identical structures.

using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace MolecularViewer
{
    public static class MmCifParser
    {
        public static PdbStructure Parse(string content, bool keepHydrogens = false)
        {
            var tokens = new List<string>(1 << 16);
            Tokenize(content, tokens);

            var pdb = new PdbStructure();
            var ssRanges = new List<(char chain, int from, int to, SecondaryStructure ss)>();
            var entityDescription = new Dictionary<string, string>(); // entity_id -> pdbx_description
            var entityIsPolymer = new HashSet<string>(StringComparer.Ordinal);
            var asymEntity = new Dictionary<string, string>(StringComparer.Ordinal); // label_asym_id -> entity_id
            var chainEntity = new Dictionary<char, string>();                        // auth chain -> entity (polymer preferred)
            string firstModel = null;
            var pending = new PendingItems();

            int pos = 0;
            while (pos < tokens.Count)
            {
                var tk = tokens[pos];
                if (tk == "loop_")
                {
                    pending.Flush(entityDescription, entityIsPolymer, asymEntity);
                    pos = ParseLoop(tokens, pos + 1, pdb, ssRanges, entityDescription, entityIsPolymer,
                        asymEntity, chainEntity, ref firstModel, keepHydrogens);
                }
                else if (tk.Length > 0 && tk[0] == '_' && pos + 1 < tokens.Count)
                {
                    HandleItem(tk, tokens[pos + 1], pdb, entityDescription, entityIsPolymer, asymEntity, pending);
                    pos += 2;
                }
                else
                {
                    pending.Flush(entityDescription, entityIsPolymer, asymEntity);
                    pos++; // data_ blocks, '#', save_/stop_ frames, stray tokens
                }
            }
            pending.Flush(entityDescription, entityIsPolymer, asymEntity);

            // chain -> subunit name via entity descriptions (polymer entities preferred;
            // order-independent: _entity may appear before or after _atom_site)
            foreach (var chain in pdb.Chains)
            {
                if (chainEntity.TryGetValue(chain.Id, out var entityId) &&
                    entityDescription.TryGetValue(entityId, out var description))
                    chain.SubunitName = Truncate(description, 60);
            }

            PdbStructure.ApplySecondaryStructure(pdb, ssRanges);
            foreach (var chain in pdb.Chains)
                chain.Residues.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            pdb.FinalizeBounds();
            if (pdb.Atoms.Count == 0 && content.Contains("_atom_site."))
                Debug.LogWarning("[MolecularViewer] mmCIF parsed 0 atoms — the file may be malformed " +
                                 "(e.g. a semicolon text block whose content lines start with ';' never closes).");
            return pdb;
        }

        /// <summary>Key-value (non-loop) form of the entity/struct_asym categories —
        /// CIF allows single items outside loops; accumulate and flush on category change.</summary>
        class PendingItems
        {
            public string EntityId, EntityDesc, EntityType;
            public bool EntityActive;
            public string AsymId, AsymEntityId;
            public bool AsymActive;

            public void Flush(Dictionary<string, string> entityDescription, HashSet<string> entityIsPolymer,
                Dictionary<string, string> asymEntity)
            {
                if (EntityActive && EntityId != null)
                {
                    if (EntityDesc != null) entityDescription[EntityId] = EntityDesc;
                    if (EntityType == "polymer") entityIsPolymer.Add(EntityId);
                }
                EntityActive = false; EntityId = null; EntityDesc = null; EntityType = null;

                if (AsymActive && AsymId != null && AsymEntityId != null) asymEntity[AsymId] = AsymEntityId;
                AsymActive = false; AsymId = null; AsymEntityId = null;
            }
        }

        static void HandleItem(string name, string value, PdbStructure pdb,
            Dictionary<string, string> entityDescription, HashSet<string> entityIsPolymer,
            Dictionary<string, string> asymEntity, PendingItems pending)
        {
            switch (name)
            {
                case "_struct.title":
                    pdb.Title = Truncate(value, 120);
                    return;
                case "_entity.id":
                    // a new id starts a new entity — flush the previous one
                    if (pending.EntityActive && pending.EntityId != value)
                        pending.Flush(entityDescription, entityIsPolymer, asymEntity);
                    pending.EntityActive = true;
                    pending.EntityId = value == "." || value == "?" ? null : value;
                    return;
                case "_entity.type":
                    pending.EntityActive = true;
                    pending.EntityType = value == "." || value == "?" ? null : value;
                    return;
                case "_entity.pdbx_description":
                    pending.EntityActive = true;
                    pending.EntityDesc = value == "." || value == "?" ? null : value;
                    return;
                case "_struct_asym.id":
                    if (pending.AsymActive && pending.AsymId != value)
                        pending.Flush(entityDescription, entityIsPolymer, asymEntity);
                    pending.AsymActive = true;
                    pending.AsymId = value == "." || value == "?" ? null : value;
                    return;
                case "_struct_asym.entity_id":
                    pending.AsymActive = true;
                    pending.AsymEntityId = value == "." || value == "?" ? null : value;
                    return;
            }
        }

        // ------------------------------------------------------------------ loop

        static int ParseLoop(List<string> tokens, int pos, PdbStructure pdb,
            List<(char, int, int, SecondaryStructure)> ssRanges,
            Dictionary<string, string> entityDescription, HashSet<string> entityIsPolymer,
            Dictionary<string, string> asymEntity, Dictionary<char, string> chainEntity,
            ref string firstModel, bool keepHydrogens)
        {
            var names = new List<string>();
            while (pos < tokens.Count && tokens[pos].Length > 0 && tokens[pos][0] == '_')
            {
                names.Add(tokens[pos]);
                pos++;
            }
            if (names.Count == 0) return pos;

            int dot = names[0].IndexOf('.');
            string category = dot > 0 ? names[0].Substring(1, dot - 1) : names[0];
            var cols = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < names.Count; i++)
            {
                int d = names[i].IndexOf('.');
                if (d > 0) cols[names[i].Substring(d + 1)] = i;
            }

            var row = new string[names.Count];
            while (pos + names.Count <= tokens.Count)
            {
                var head = tokens[pos];
                if (head.Length > 0 && (head[0] == '_' || head == "loop_" || head.StartsWith("data_", StringComparison.Ordinal) || head == "save_" || head == "stop_"))
                    break;
                for (int k = 0; k < row.Length; k++) row[k] = tokens[pos + k];
                pos += row.Length;

                switch (category)
                {
                    case "atom_site":
                        HandleAtomRow(row, cols, pdb, chainEntity, asymEntity, ref firstModel, keepHydrogens);
                        break;
                    case "struct_conf":
                        HandleConfRow(row, cols, ssRanges);
                        break;
                    case "struct_sheet_range":
                        HandleSheetRow(row, cols, ssRanges);
                        break;
                    case "entity":
                        var entityId = Get(row, cols, "id");
                        if (entityId == null) break;
                        var description = Get(row, cols, "pdbx_description");
                        if (description != null) entityDescription[entityId] = description;
                        if (Get(row, cols, "type") == "polymer") entityIsPolymer.Add(entityId);
                        break;
                    case "struct_asym":
                        var asymId = Get(row, cols, "id");
                        var asymEntityId = Get(row, cols, "entity_id");
                        if (asymId != null && asymEntityId != null) asymEntity[asymId] = asymEntityId;
                        break;
                }
            }
            return pos;
        }

        // ------------------------------------------------------------------ rows

        static void HandleAtomRow(string[] row, Dictionary<string, int> cols, PdbStructure pdb,
            Dictionary<char, string> chainEntity, Dictionary<string, string> asymEntity,
            ref string firstModel, bool keepHydrogens)
        {
            string model = Get(row, cols, "pdbx_PDB_model_num");
            if (model != null)
            {
                if (firstModel == null) firstModel = model;
                else if (model != firstModel) return; // multi-model files: first model only
            }

            bool isPolymer = Get(row, cols, "group_PDB") != "HETATM";
            string comp = Get(row, cols, "label_comp_id");
            if (comp != null && PdbStructure.IsWater(comp)) return;

            string alt = Get(row, cols, "label_alt_id"); // "." → null (no altloc)
            if (alt != null && alt != "A") return;

            string atomName = Get(row, cols, "auth_atom_id") ?? Get(row, cols, "label_atom_id") ?? "";
            string element = Get(row, cols, "type_symbol");
            if (string.IsNullOrEmpty(element)) element = GuessElement(atomName);
            if (!keepHydrogens && element.Equals("H", StringComparison.OrdinalIgnoreCase)) return;

            float? x = ParseFloat(Get(row, cols, "Cartn_x"));
            float? y = ParseFloat(Get(row, cols, "Cartn_y"));
            float? z = ParseFloat(Get(row, cols, "Cartn_z"));
            if (x == null || y == null || z == null) return; // ideal/deposited-less rows

            string chainStr = Get(row, cols, "auth_asym_id") ?? Get(row, cols, "label_asym_id") ?? "";
            char chainId = chainStr.Length > 0 ? chainStr[0] : ' ';
            int seq = ParseInt(Get(row, cols, "auth_seq_id") ?? Get(row, cols, "label_seq_id"));

            // entity → subunit naming (polymer entities win over ligands sharing the auth chain)
            var entity = Get(row, cols, "label_entity_id");
            if (entity == null)
            {
                var labelAsym = Get(row, cols, "label_asym_id");
                if (labelAsym != null) asymEntity.TryGetValue(labelAsym, out entity);
            }
            if (entity != null)
            {
                if (isPolymer || !chainEntity.ContainsKey(chainId)) chainEntity[chainId] = entity;
            }

            int serial = ParseInt(Get(row, cols, "id"));
            pdb.InsertAtom(chainId, comp, seq, serial, atomName, element, new Vector3(x.Value, y.Value, z.Value), isPolymer);
        }

        static void HandleConfRow(string[] row, Dictionary<string, int> cols,
            List<(char, int, int, SecondaryStructure)> ssRanges)
        {
            var type = Get(row, cols, "conf_type_id");
            if (type == null) return;
            SecondaryStructure ss;
            if (type.StartsWith("HELX", StringComparison.Ordinal)) ss = SecondaryStructure.Helix;
            else if (type.StartsWith("STRN", StringComparison.Ordinal)) ss = SecondaryStructure.Sheet;
            else return; // turns etc.

            var from = ConfRange(row, cols, "beg");
            var to = ConfRange(row, cols, "end");
            if (from == null || to == null) return;
            if (from.Value.chain == to.Value.chain && from.Value.seq > 0 && to.Value.seq >= from.Value.seq)
                ssRanges.Add((from.Value.chain, from.Value.seq, to.Value.seq, ss));
        }

        static void HandleSheetRow(string[] row, Dictionary<string, int> cols,
            List<(char, int, int, SecondaryStructure)> ssRanges)
        {
            var from = ConfRange(row, cols, "beg");
            var to = ConfRange(row, cols, "end");
            if (from == null || to == null) return;
            if (from.Value.chain == to.Value.chain && from.Value.seq > 0 && to.Value.seq >= from.Value.seq)
                ssRanges.Add((from.Value.chain, from.Value.seq, to.Value.seq, SecondaryStructure.Sheet));
        }

        static (char chain, int seq)? ConfRange(string[] row, Dictionary<string, int> cols, string prefix)
        {
            var chainStr = Get(row, cols, prefix + "_auth_asym_id") ?? Get(row, cols, prefix + "_label_asym_id");
            var seq = ParseInt(Get(row, cols, prefix + "_auth_seq_id") ?? Get(row, cols, prefix + "_label_seq_id"));
            if (string.IsNullOrEmpty(chainStr)) return null;
            return (chainStr[0], seq);
        }

        // ------------------------------------------------------------------ tokenizer

        static void Tokenize(string content, List<string> tokens)
        {
            var lines = content.Split('\n');
            var sb = new System.Text.StringBuilder();
            for (int li = 0; li < lines.Length; li++)
            {
                var line = lines[li].TrimEnd('\r');
                if (line.Length == 0) continue;

                if (line[0] == ';')
                {
                    // semicolon-delimited multiline value (starts at column 0 per CIF spec)
                    sb.Clear();
                    if (line.Length > 1) sb.Append(line, 1, line.Length - 1);
                    li++;
                    while (li < lines.Length && (lines[li].Length == 0 || lines[li][0] != ';'))
                    {
                        sb.Append('\n').Append(lines[li].TrimEnd('\r'));
                        li++;
                    }
                    tokens.Add(sb.ToString());
                    continue;
                }
                if (line[0] == '#') continue; // comment line

                int i = 0;
                while (i < line.Length)
                {
                    char c = line[i];
                    if (char.IsWhiteSpace(c)) { i++; continue; }
                    if (c == '#') break; // trailing comment
                    if (c == '\'' || c == '"')
                    {
                        char quote = c;
                        int start = ++i;
                        while (i < line.Length && !(line[i] == quote && (i + 1 >= line.Length || char.IsWhiteSpace(line[i + 1]))))
                            i++;
                        tokens.Add(line.Substring(start, i - start));
                        i++; // closing quote
                    }
                    else
                    {
                        int start = i;
                        while (i < line.Length && !char.IsWhiteSpace(line[i])) i++;
                        tokens.Add(line.Substring(start, i - start));
                    }
                }
            }
        }

        // ------------------------------------------------------------------ helpers

        static string Get(string[] row, Dictionary<string, int> cols, string column)
        {
            if (!cols.TryGetValue(column, out int i)) return null;
            var v = row[i];
            return v == "." || v == "?" ? null : v; // CIF null markers
        }

        static string GuessElement(string atomName)
        {
            if (string.IsNullOrEmpty(atomName)) return "";
            int letters = 0;
            while (letters < atomName.Length && char.IsLetter(atomName[letters])) letters++;
            return atomName.Substring(0, Math.Min(letters, 2));
        }

        static string Truncate(string s, int max) => s.Length <= max ? s : s.Substring(0, max);

        static int ParseInt(string s) => int.TryParse(s, out var v) ? v : 0;

        static float? ParseFloat(string s)
            => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : (float?)null;
    }
}
