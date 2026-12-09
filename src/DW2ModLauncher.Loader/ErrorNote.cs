using System;
using System.Collections.Generic;

namespace DW2ModLauncher.Loader
{
    // Decides when the on-screen error note is up and which mods it names. The note is the red twin of the yellow "Copied to clipboard"
    // note: it appears as soon as a mod reports an error it has not reported before, holds, then fades. A further new error while it is up
    // adds to it and holds it again; once it has faded the next new error starts a fresh note. Pure logic (the clock is passed in), drawn by StatusWidget.
    public sealed class ErrorNoteTracker
    {
        public const long HoldMs = 4000;
        public const long FadeMs = 1000;

        readonly HashSet<string> _seen = new HashSet<string>(StringComparer.Ordinal);
        readonly List<string> _names = new List<string>();
        readonly Dictionary<string, int> _counts = new Dictionary<string, int>(StringComparer.Ordinal);
        long _lastNewAt;
        bool _any;

        // The mods named by the note, in the order their errors arrived, each with how many new errors it reported while the note was up.
        public IReadOnlyList<KeyValuePair<string, int>> Mods
        {
            get
            {
                var list = new List<KeyValuePair<string, int>>();
                foreach (string name in _names) list.Add(new KeyValuePair<string, int>(name, _counts[name]));
                return list;
            }
        }

        // Looks at the registry's snapshot; every error text not seen before (per mod) is new.
        public void Observe(List<ModStatusSnapshot> mods, long now)
        {
            foreach (ModStatusSnapshot m in mods)
            {
                foreach (string problem in Problems(m))
                {
                    if (!_seen.Add(m.Id + "\n" + problem)) continue;
                    if (!_any || now - _lastNewAt >= HoldMs + FadeMs)
                    {
                        _names.Clear();
                        _counts.Clear();
                    }
                    _any = true;
                    _lastNewAt = now;
                    string name = m.Name ?? m.Id;
                    if (_counts.TryGetValue(name, out int n)) _counts[name] = n + 1;
                    else
                    {
                        _names.Add(name);
                        _counts[name] = 1;
                    }
                }
            }
        }

        // 0 when there is no note, 1 while held, falling to 0 over the fade.
        public float Alpha(long now)
        {
            if (!_any) return 0f;
            long age = now - _lastNewAt;
            if (age >= HoldMs + FadeMs) return 0f;
            return age <= HoldMs ? 1f : 1f - (age - HoldMs) / (float)FadeMs;
        }

        static IEnumerable<string> Problems(ModStatusSnapshot m)
        {
            if (m.LoadError != null) yield return m.LoadError;
            foreach (string e in m.Errors) yield return e;
            foreach (StatusDetail d in m.Details)
            {
                if (d.Level == StatusLevel.Error) yield return d.Text;
            }
            // a mod that set its own level to error with a summary and nothing else to point at
            if (m.Level == StatusLevel.Error && m.LoadError == null && m.Errors.Count == 0 && !m.Details.Exists(d => d.Level == StatusLevel.Error) && !string.IsNullOrWhiteSpace(m.Summary))
                yield return m.Summary;
        }
    }
}
