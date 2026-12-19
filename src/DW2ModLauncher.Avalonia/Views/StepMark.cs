using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using DW2ModLauncher.Avalonia.Services;

namespace DW2ModLauncher.Avalonia.Views
{
    /// <summary>
    /// The mark that shows where one step stands: an hourglass while it waits, a spinner while it runs, a green check when it is done, a red
    /// cross when it failed, a dash when it does not apply, nothing at all before it is due. Shared by the steps box and the batch grid.
    /// </summary>
    internal sealed class StepMark : Grid
    {
        // "hourglass", "check" and "close", Material Design Icons, Apache-2.0
        private const string HourglassPath = "M6 2v6h.01L6 8.01 10 12l-4 4 .01.01H6V22h12v-5.99h-.01L18 16l-4-4 4-3.99-.01-.01H18V2H6zm10 14.5V20H8v-3.5l4-4 4 4zm-4-5l-4-4V4h8v3.5l-4 4z";
        private const string CheckPath = "M9 16.17 4.83 12l-1.42 1.41L9 19 21 7l-1.41-1.41z";
        private const string ClosePath = "M19 6.41L17.59 5 12 10.59 6.41 5 5 6.41 10.59 12 5 17.59 6.41 19 12 13.41 17.59 19 19 17.59 13.41 12z";

        private readonly Control waiting, running, done, failed, notApplicable;

        public StepMark(IBrush gold, IBrush green, IBrush red, double box, double icon, double spinner)
        {
            Width = box;
            Height = box;
            waiting = Icon(HourglassPath, Brushes.Gray, icon);
            running = new Arc { Classes = { "spinner" }, Width = spinner, Height = spinner, StartAngle = 0, SweepAngle = 270, StrokeThickness = spinner / 7, Stroke = gold, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            done = Icon(CheckPath, green, icon);
            failed = Icon(ClosePath, red, icon);
            notApplicable = new TextBlock { Text = "\u2014", Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Children.Add(waiting);
            Children.Add(running);
            Children.Add(done);
            Children.Add(failed);
            Children.Add(notApplicable);
            Set(StepState.None);
        }

        private static Control Icon(string data, IBrush brush, double size)
        {
            return new PathIcon { Data = Geometry.Parse(data), Width = size, Height = size, Foreground = brush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }

        public void Set(StepState state)
        {
            waiting.IsVisible = state == StepState.Waiting;
            running.IsVisible = state == StepState.Running;
            done.IsVisible = state == StepState.Done;
            failed.IsVisible = state == StepState.Failed;
            notApplicable.IsVisible = state == StepState.NotApplicable;
        }
    }
}
