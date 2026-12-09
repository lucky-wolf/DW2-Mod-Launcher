using System;
using System.Collections.Generic;
using System.Text;

namespace DW2ModLauncher.Loader
{
    // Which mods' problems the player has taken a copy of. Copying a mod's details from the flyout counts as acknowledging what it shows: the mod
    // is drawn as ok (not yellow or red) until it reports something different. A mod's problems are identified by their text (Signature), so
    // the same ones coming back keep it quiet and any new error or warning, or a changed one, brings the colour back.
    public sealed class Acknowledgements
    {
        readonly Dictionary<string, string> _acknowledged = new Dictionary<string, string>(StringComparer.Ordinal);

        // What a mod's warnings and errors are right now; null when it has none.
        public static string Signature(ModStatusSnapshot m)
        {
            if (m.Level < StatusLevel.Warn) return null;
            var sb = new StringBuilder();
            sb.Append(m.LoadError);
            foreach (string e in m.Errors) sb.Append('|').Append(e);
            foreach (StatusDetail d in m.Details)
            {
                if (d.Level >= StatusLevel.Warn) sb.Append('|').Append(d.Key).Append(':').Append(d.Text);
            }
            if (sb.Length == 0) sb.Append(m.Summary);
            return sb.ToString();
        }

        public void Acknowledge(ModStatusSnapshot m)
        {
            string signature = Signature(m);
            if (signature != null) _acknowledged[m.Id] = signature;
        }

        // The snapshot as the widget draws it: a mod whose problems are all acknowledged is ok and marked Acknowledged; the rest are as they were.
        public List<ModStatusSnapshot> Apply(List<ModStatusSnapshot> mods)
        {
            foreach (ModStatusSnapshot m in mods)
            {
                string signature = Signature(m);
                if (signature != null && _acknowledged.TryGetValue(m.Id, out string known) && known == signature)
                {
                    m.Level = StatusLevel.Ok;
                    m.Acknowledged = true;
                }
            }
            return mods;
        }
    }
}
