using System;
using System.Collections.Generic;
using System.Linq;

namespace DW2ModLauncher.Core.Services
{
    /// <summary>
    /// The launcher's "Game monitor" choice: the drop-down lists the launcher's own "Automatic" (leave the game where it puts itself) and then one entry per
    /// monitor, "monitor name and its size" (a second identical one is numbered). The stored value is that text; the video card is looked up from the monitor at launch. At launch <see cref="Find"/> turns it
    /// back into a monitor: a choice that no longer matches any monitor is reported, never replaced by another one.
    /// </summary>
    public static class DisplayChoices
    {
        /// <summary>The label of every monitor, in the order <see cref="DisplayEnumerator"/> lists them (the primary one is not moved to the front, so the order stays stable).</summary>
        public static List<string> Labels(IList<DisplayInfo> displays)
        {
            return Labels(displays, false);
        }

        /// <summary>
        /// The stored label is the monitor alone ("name size"): the video card is not part of it, so the card cabled to the monitor is found at every launch (it follows the monitor if it is moved to another card).
        /// <paramref name="withCard"/> gives the older "monitor on card" form, which is only read, so choices saved by earlier versions still find their monitor.
        /// </summary>
        private static List<string> Labels(IList<DisplayInfo> displays, bool withCard)
        {
            List<string> labels = new List<string>();
            Dictionary<string, int> seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (DisplayInfo display in displays)
            {
                string label = string.IsNullOrWhiteSpace(display.MonitorName) ? "Monitor" : display.MonitorName.Trim();
                // the size tells apart monitors a driver names alike ("Generic PnP Monitor")
                if (display.Width > 0 && display.Height > 0) label += " " + display.Width + "x" + display.Height;
                if (withCard && !string.IsNullOrWhiteSpace(display.AdapterName)) label += " on " + display.AdapterName.Trim();
                seen.TryGetValue(label, out int count);
                seen[label] = count + 1;
                labels.Add(count == 0 ? label : label + " (" + (count + 1) + ")");
            }
            return labels;
        }

        /// <summary>The schema's own options followed by the monitors on this machine.</summary>
        public static List<string> Options(IEnumerable<string> own, IList<DisplayInfo> displays)
        {
            List<string> options = new List<string>(own ?? Enumerable.Empty<string>());
            options.AddRange(Labels(displays));
            return options;
        }

        /// <summary>
        /// What the loader needs for a stored choice: the monitor's rectangle ("x,y,width,height" in true pixels), its video card and its own refresh rate (never the main monitor's). Blank choice (Automatic): both blank, no problem.
        /// A choice that names no connected monitor gives blank values and the problem text, which the launcher reports; no other monitor is used instead.
        /// </summary>
        public static string Resolve(string choice, IList<DisplayInfo> displays, out string rect, out string adapter, out int refreshRate)
        {
            return Resolve(choice, "", displays, null, out rect, out adapter, out refreshRate);
        }

        /// <summary>
        /// The monitor and the video card are two separate choices. A blank card is Automatic: the card cabled to the chosen monitor. A named card is used whichever monitor is chosen
        /// (the finished frames are then copied to the monitor's own card); one that is not installed gives a problem text and the game uses its own choice. <paramref name="cards"/>
        /// is the installed cards (<see cref="DisplayEnumerator.ListCards"/>); null skips the check.
        /// </summary>
        public static string Resolve(string choice, string card, IList<DisplayInfo> displays, IList<string> cards, out string rect, out string adapter, out int refreshRate)
        {
            rect = "";
            adapter = "";
            refreshRate = 0;
            string problem = null;
            if (!string.IsNullOrWhiteSpace(choice))
            {
                DisplayInfo display = Find(choice, displays);
                if (display == null) problem = "The monitor \"" + choice.Trim() + "\" chosen for the game is not connected, so the game starts where it normally does.";
                else
                {
                    rect = display.X + "," + display.Y + "," + display.Width + "," + display.Height;
                    adapter = display.AdapterName ?? "";
                    refreshRate = display.RefreshRate;
                }
            }
            if (!string.IsNullOrWhiteSpace(card))
            {
                string wanted = card.Trim();
                string installed = cards?.FirstOrDefault(c => string.Equals(c, wanted, StringComparison.OrdinalIgnoreCase));
                if (cards != null && installed == null)
                {
                    string missing = "The video card \"" + wanted + "\" chosen for the game is not installed, so the game uses its own choice.";
                    problem = problem == null ? missing : problem + " " + missing;
                }
                else adapter = installed ?? wanted;
            }
            return problem;
        }

        /// <summary>The monitor a stored choice names, or null when it names none (compared without regard to case).</summary>
        public static DisplayInfo Find(string choice, IList<DisplayInfo> displays)
        {
            if (string.IsNullOrWhiteSpace(choice)) return null;
            string wanted = choice.Trim();
            int at = Labels(displays).FindIndex(l => string.Equals(l, wanted, StringComparison.OrdinalIgnoreCase));
            if (at < 0) at = Labels(displays, true).FindIndex(l => string.Equals(l, wanted, StringComparison.OrdinalIgnoreCase));
            return at < 0 ? null : displays[at];
        }
    }
}
