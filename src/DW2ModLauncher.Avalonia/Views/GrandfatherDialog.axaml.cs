using Avalonia.Controls;

namespace DW2ModLauncher.Avalonia.Views
{
    /// <summary>Everything the first-run trust question shows, already in the player's language.</summary>
    public class GrandfatherPrompt
    {
        public string Title { get; set; }
        public string Heading { get; set; }
        public string Warning { get; set; }
        public string Explain { get; set; }
        public string Count { get; set; }
        /// <summary>The mods in question, one per line.</summary>
        public string Mods { get; set; }
        public string Question { get; set; }
        public string Footnote { get; set; }
        public string YesText { get; set; }
        public string NoText { get; set; }
    }

    /// <summary>
    /// The one question asked the first time the launcher sees Steam Workshop code mods that are already in use: trust all of them, or choose which. Says plainly
    /// what trusting a code mod means. Closes true only on "trust all"; the other button is the default, and Esc is that one.
    /// </summary>
    public partial class GrandfatherDialog : Window
    {
        public GrandfatherDialog()
        {
            InitializeComponent();
        }

        public GrandfatherDialog(GrandfatherPrompt prompt) : this()
        {
            Title = prompt.Title;
            HeadingText.Text = prompt.Heading;
            WarningText.Text = prompt.Warning;
            ExplainText.Text = prompt.Explain;
            CountText.Text = prompt.Count;
            ModsText.Text = prompt.Mods;
            QuestionText.Text = prompt.Question;
            FootnoteText.Text = prompt.Footnote;
            YesButton.Content = prompt.YesText;
            NoButton.Content = prompt.NoText;
            YesButton.Click += delegate { Close(true); };
            NoButton.Click += delegate { Close(false); };
        }
    }
}
