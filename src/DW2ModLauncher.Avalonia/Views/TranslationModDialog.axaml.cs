using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;

namespace DW2ModLauncher.Avalonia.Views
{
    /// <summary>
    /// Modal prompt for a new translation Mod: its language (an editable drop-down) and its name, together. Closes with { language text, name }, or null if cancelled.
    /// OK stays disabled until the language is valid and the name is not blank.
    /// </summary>
    public partial class TranslationModDialog : Window
    {
        public TranslationModDialog()
        {
            InitializeComponent();
        }

        public TranslationModDialog(string title, string languageLabel, IList<string> languages, string nameLabel, string okText, string cancelText,
            Func<string, bool> languageInvalid, Func<string, string> languageHint, Func<string, string> nameHint) : this()
        {
            Title = title;
            LanguageLabel.Text = languageLabel;
            NameLabel.Text = nameLabel;
            OkButton.Content = okText;
            CancelButton.Content = cancelText;
            LanguageBox.ItemsSource = languages;
            Opened += delegate { LanguageBox.Focus(); };

            void Update()
            {
                string language = LanguageBox.Text ?? "";
                string name = NameBox.Text ?? "";
                bool languageOk = language.Trim().Length > 0 && !languageInvalid(language.Trim());
                OkButton.IsEnabled = languageOk && name.Trim().Length > 0;
                LanguageHint.Text = language.Trim().Length == 0 ? "" : languageHint(language);
                NameHint.Text = name.Trim().Length == 0 ? "" : nameHint(name);
            }
            NameBox.TextChanged += delegate { Update(); };
            LanguageBox.PropertyChanged += (sender, e) =>
            {
                if (e.Property == ComboBox.TextProperty || e.Property == SelectingItemsControl.SelectedItemProperty) Update();
            };
            Update();

            OkButton.Click += delegate { Accept(); };
            CancelButton.Click += delegate { Close(null); };
            NameBox.KeyDown += (sender, e) =>
            {
                if (e.Key == Key.Enter) { Accept(); e.Handled = true; }
            };
        }

        private void Accept()
        {
            if (OkButton.IsEnabled) Close(new[] { (LanguageBox.Text ?? "").Trim(), (NameBox.Text ?? "").Trim() });
        }
    }
}
