using Avalonia.Controls;
using DW2ModLauncher.Avalonia.ViewModels;

namespace DW2ModLauncher.Avalonia.Views
{
    /// <summary>The Browse window over the mod catalog. It fetches the catalog when it opens.</summary>
    public partial class CatalogDialog : Window
    {
        public CatalogDialog()
        {
            InitializeComponent();
            ScreenFit.Attach(this);
            CloseButton.Click += delegate { Close(); };
            Closing += OnClosing;
        }

        private bool asking;

        /// <summary>Closing while a mod downloads asks whether to cancel it; only a Yes (and the download stopping) lets the window close.</summary>
        private async void OnClosing(object sender, WindowClosingEventArgs e)
        {
            if (asking || !(DataContext is CatalogViewModel catalog) || !catalog.IsInstalling) return;
            e.Cancel = true;
            asking = true;
            try
            {
                if (await catalog.ConfirmCloseAsync()) Close();
            }
            finally { asking = false; }
        }

        public CatalogDialog(CatalogViewModel catalog) : this()
        {
            DataContext = catalog;
            Opened += async delegate { await catalog.LoadAsync(); };
        }
    }
}
