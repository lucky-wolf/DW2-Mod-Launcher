using Avalonia.Controls;
using DW2ModLauncher.Avalonia.ViewModels;

namespace DW2ModLauncher.Avalonia.Views
{
    /// <summary>Hosts the settings page in its own modal window. OK validates and saves; anything else that closes it discards the edits.</summary>
    public partial class SettingsDialog : Window
    {
        private bool accepted;

        public SettingsDialog()
        {
            InitializeComponent();
            ScreenFit.Attach(this);
            OkButton.Click += async delegate
            {
                if (DataContext is SettingsViewModel settings && !await settings.TrySaveAsync()) return;
                accepted = true;
                Close();
            };
            CancelButton.Click += delegate { Close(); };
        }

        /// <summary>Shows the general settings, or with <paramref name="authoring"/> the page for people who make mods. Both edit the same view model, so either OK saves everything.</summary>
        public SettingsDialog(SettingsViewModel settings, bool authoring) : this()
        {
            DataContext = settings;
            GeneralPage.IsVisible = !authoring;
            AuthoringPage.IsVisible = authoring;
            ResetButton.IsVisible = !authoring;
            if (authoring) Title = settings.L["SettingsSectionAuthoring"];
        }

        protected override void OnClosed(System.EventArgs e)
        {
            base.OnClosed(e);
            if (!accepted && DataContext is SettingsViewModel settings) settings.DiscardPathEdits();
        }
    }
}
