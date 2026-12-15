using System;
using System.Collections.Generic;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DW2ModLauncher.Avalonia.Services;

namespace DW2ModLauncher.Avalonia.Views
{
    /// <summary>
    /// Modal box listing the steps of one job (a publish to Steam, then to GitHub), each with a mark: an hourglass while it waits, a spinner
    /// while it runs, a green check when it is done, a red cross when it failed. The user can't dismiss it; the caller closes it by disposing
    /// the handle. A Cancel button appears after <c>cancelAfter</c> in case the work never finishes.
    /// </summary>
    public partial class StepsDialog : Window, IStepsHandle
    {
        private readonly List<StepMark> rows = new List<StepMark>();
        private readonly DispatcherTimer cancelTimer;
        private bool finished;

        public StepsDialog()
        {
            InitializeComponent();
        }

        public StepsDialog(string title, IReadOnlyList<string> labels, string cancelText, TimeSpan cancelAfter, CancellationTokenSource cancel) : this()
        {
            Title = title;
            foreach (string label in labels) Rows.Children.Add(Build(label));
            CancelButton.Content = cancelText;
            CancelButton.Click += delegate
            {
                CancelButton.IsEnabled = false;
                cancel.Cancel();
            };
            cancelTimer = new DispatcherTimer { Interval = cancelAfter };
            cancelTimer.Tick += delegate
            {
                cancelTimer.Stop();
                CancelButton.IsVisible = true;
            };
            cancelTimer.Start();
            for (int i = 0; i < rows.Count; i++) Set(i, StepState.Waiting);
        }

        private Control Build(string label)
        {
            StepMark mark = new StepMark((IBrush)this.FindResource("Dw2Gold"), (IBrush)this.FindResource("Dw2Green"), (IBrush)this.FindResource("Dw2Red"), 32, 26, 28);
            rows.Add(mark);
            StackPanel line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
            line.Children.Add(mark);
            line.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 });
            return line;
        }

        /// <summary>Marks step <paramref name="index"/> (on the UI thread).</summary>
        public void Set(int index, StepState state)
        {
            rows[index].Set(state);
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
