using Avalonia.Controls;
using DW2ModLauncher.Avalonia.ViewModels;

namespace DW2ModLauncher.Avalonia.Views
{
    /// <summary>Lists the mods the player trusts; unticking one takes the trust away. Closes true when the player pressed OK.</summary>
    public partial class TrustedModsDialog : Window
    {
        public TrustedModsDialog()
        {
            InitializeComponent();
            ScreenFit.Attach(this);
        }

        public TrustedModsDialog(TrustedModsViewModel model, string title, string note, string empty, string okText, string cancelText) : this()
        {
            DataContext = model;
            Title = title;
            NoteText.Text = note;
            EmptyText.Text = empty;
            OkButton.Content = okText;
            CancelButton.Content = cancelText;
            OkButton.Click += delegate { Close(true); };
            CancelButton.Click += delegate { Close(false); };
        }
    }
}
