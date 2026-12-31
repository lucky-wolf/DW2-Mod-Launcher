using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DW2ModLauncher.Avalonia.Services;

namespace DW2ModLauncher.Avalonia.Views
{
    /// <summary>
    /// Modal grid for publishing several mods: one row per mod, with a column for the check (run down every row first), one for the Steam upload and
    /// one for the GitHub release (both run along a row, one mod after the other), and the version being sent. The user can't dismiss it; the caller
    /// closes it by disposing the handle. A Cancel button appears after <c>cancelAfter</c>.
    /// </summary>
    public partial class BatchGridDialog : Window, IBatchGridHandle
    {
        private readonly List<StepMark[]> marks = new List<StepMark[]>();
        private readonly List<TextBlock> versions = new List<TextBlock>();
        private readonly DispatcherTimer cancelTimer;
        private readonly SortedDictionary<int, string> notices = new SortedDictionary<int, string>();
        private bool finished;
        private TaskCompletionSource<bool> choice;
        private CancellationTokenSource cancel;

        public BatchGridDialog()
        {
            InitializeComponent();
        }

        public BatchGridDialog(string title, IReadOnlyList<string> names, IReadOnlyList<string> headers, string cancelText, TimeSpan cancelAfter, CancellationTokenSource cancel) : this()
        {
            Title = title;
            Table.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            for (int c = 0; c < 3; c++) Table.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            Table.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto) { MinWidth = 60 });
            Table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (int c = 0; c < 5; c++)
            {
                TextBlock header = new TextBlock { Text = headers[c], Foreground = (IBrush)this.FindResource("Dw2Muted"), FontWeight = FontWeight.SemiBold, HorizontalAlignment = c is >= 1 and <= 3 ? HorizontalAlignment.Center : HorizontalAlignment.Left };
                Grid.SetColumn(header, c);
                Table.Children.Add(header);
            }
            IBrush gold = (IBrush)this.FindResource("Dw2Gold"), green = (IBrush)this.FindResource("Dw2Green"), red = (IBrush)this.FindResource("Dw2Red");
            for (int r = 0; r < names.Count; r++)
            {
                Table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                TextBlock name = new TextBlock { Text = names[r], VerticalAlignment = VerticalAlignment.Center, MaxWidth = 320, TextTrimming = TextTrimming.CharacterEllipsis };
                ToolTip.SetTip(name, names[r]);
                Grid.SetRow(name, r + 1);
                Table.Children.Add(name);
                StepMark[] row = new StepMark[3];
                for (int c = 0; c < 3; c++)
                {
                    row[c] = new StepMark(gold, green, red, 28, 22, 22) { HorizontalAlignment = HorizontalAlignment.Center };
                    Grid.SetRow(row[c], r + 1);
                    Grid.SetColumn(row[c], c + 1);
                    Table.Children.Add(row[c]);
                }
                marks.Add(row);
                TextBlock version = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
                Grid.SetRow(version, r + 1);
                Grid.SetColumn(version, 4);
                Table.Children.Add(version);
                versions.Add(version);
            }
            // Size from the table itself: its width is fixed (only the height may be dragged), a long list starts no taller than 720.
            Table.Measure(Size.Infinity);
            double tableWidth = Table.DesiredSize.Width, tableHeight = Table.DesiredSize.Height;
            MinWidth = MaxWidth = Width = Math.Max(520, tableWidth + 48);
            Height = Math.Min(720, tableHeight + 42 + 58);
            this.cancel = cancel;
            CancelButton.Content = cancelText;
            CancelButton.Click += delegate
            {
                if (choice != null) { choice.TrySetResult(false); return; }
                CancelButton.IsEnabled = false;
                this.cancel.Cancel();
            };
            RetryButton.Click += delegate { choice?.TrySetResult(true); };
            // The window's own close button means Close once the run is over.
            Closed += delegate { choice?.TrySetResult(false); };
            cancelTimer = new DispatcherTimer { Interval = cancelAfter };
            cancelTimer.Tick += delegate
            {
                cancelTimer.Stop();
                CancelButton.IsVisible = true;
            };
            cancelTimer.Start();
        }

        public void Set(int row, BatchColumn column, StepState state)
        {
            marks[row][(int)column].Set(state);
        }

        public void SetVersion(int row, string version)
        {
            versions[row].Text = version;
        }

        public void SetNotice(int row, string text)
        {
            if (text == null) notices.Remove(row);
            else notices[row] = text;
            ShowSummary(string.Join("\n", notices.Values));
        }

        /// <summary>The text under the grid, with the window made taller by what it needs, up to the usual limit; past that it scrolls.</summary>
        private void ShowSummary(string text)
        {
            SummaryText.Text = text;
            SummaryText.IsVisible = !string.IsNullOrEmpty(text);
            SummaryText.MaxWidth = Width - 48;
            SummaryText.Measure(new Size(Width - 48, double.PositiveInfinity));
            Height = Math.Max(Height, Math.Min(720, Table.DesiredSize.Height + SummaryText.DesiredSize.Height + 18 + 42 + 58));
        }

        public Task<bool> WaitForChoiceAsync(string summary, string retryText, string closeText)
        {
            cancelTimer?.Stop();
            choice = new TaskCompletionSource<bool>();
            notices.Clear();
            RetryButton.Content = retryText;
            RetryButton.IsVisible = retryText != null;
            CancelButton.Content = closeText;
            CancelButton.IsEnabled = true;
            CancelButton.IsVisible = true;
            finished = true;
            ShowSummary(summary);
            return choice.Task;
        }

        public void Resume(string cancelText, CancellationTokenSource cancel)
        {
            this.cancel = cancel;
            choice = null;
            finished = false;
            SummaryText.IsVisible = false;
            RetryButton.IsVisible = false;
            CancelButton.Content = cancelText;
        }

        public void HideCancel()
        {
            cancelTimer?.Stop();
            CancelButton.IsVisible = false;
        }

        public void Dispose()
        {
            finished = true;
            cancelTimer?.Stop();
            Close();
        }

        protected override void OnClosing(WindowClosingEventArgs e)
        {
            if (!finished) e.Cancel = true;
            base.OnClosing(e);
        }
    }
}
