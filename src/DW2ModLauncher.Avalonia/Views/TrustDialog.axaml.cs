using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace DW2ModLauncher.Avalonia.Views
{
    /// <summary>Everything the trust question shows, already in the player's language.</summary>
    public class TrustPrompt
    {
        public string Title { get; set; }
        public string Heading { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public string Author { get; set; }
        public string Detail { get; set; }
        /// <summary>The mod's own short description; may be empty.</summary>
        public string Description { get; set; }
        /// <summary>Shown in orange under the heading when this ID was trusted before at another source or author; empty otherwise.</summary>
        public string Notice { get; set; }
        public string Warning { get; set; }
        public string Question { get; set; }
        public string Footnote { get; set; }
        public string YesText { get; set; }
        public string NoText { get; set; }
        /// <summary>The mod's cover art, or null when it has none or it could not be fetched (an empty slot; no other image is shown).</summary>
        public Bitmap Cover { get; set; }
    }

    /// <summary>
    /// Asks whether the player trusts one code mod's author before the mod is downloaded. The author's name, the mod's name and version, and
    /// the cover art are shown large, because the point is that the player knows whose code they are about to run. Closes true only on Yes;
    /// No is the default button, and Esc is No.
    /// </summary>
    public partial class TrustDialog : Window
    {
        public TrustDialog()
        {
            InitializeComponent();
        }

        public TrustDialog(TrustPrompt prompt) : this()
        {
            Title = prompt.Title;
            HeadingText.Text = prompt.Heading;
            NameText.Text = prompt.Name;
            VersionText.Text = prompt.Version;
            AuthorText.Text = prompt.Author;
            DetailText.Text = prompt.Detail;
            DescriptionText.Text = prompt.Description;
            DescriptionText.IsVisible = !string.IsNullOrEmpty(prompt.Description);
            NoticeText.Text = prompt.Notice;
            NoticeText.IsVisible = !string.IsNullOrEmpty(prompt.Notice);
            WarningText.Text = prompt.Warning;
            QuestionText.Text = prompt.Question;
            FootnoteText.Text = prompt.Footnote;
            YesButton.Content = prompt.YesText;
            NoButton.Content = prompt.NoText;
            CoverImage.Source = prompt.Cover;
            YesButton.Click += delegate { Close(true); };
            NoButton.Click += delegate { Close(false); };
        }
    }
}
