using Avalonia;
using Avalonia.Controls;

namespace DW2ModLauncher.Avalonia.Views
{
    /// <summary>
    /// A mod's name followed straight away by its marks (status dots, changelog count, warning). The first child is the name: it takes
    /// only the width it needs, and is trimmed (its own ellipsis) only when the marks would otherwise run out of the space, so the marks
    /// always stay in view right after the name. Every other child is a mark, laid out left to right, vertically centered.
    /// </summary>
    public class NameMarksPanel : Panel
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            if (Children.Count == 0) return default;
            double marksWidth = 0, height = 0;
            for (int i = 1; i < Children.Count; i++)
            {
                Control mark = Children[i];
                mark.Measure(new Size(double.PositiveInfinity, availableSize.Height));
                marksWidth += mark.DesiredSize.Width;
                height = System.Math.Max(height, mark.DesiredSize.Height);
            }
            double nameRoom = double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : System.Math.Max(0, availableSize.Width - marksWidth);
            Control name = Children[0];
            name.Measure(new Size(nameRoom, availableSize.Height));
            height = System.Math.Max(height, name.DesiredSize.Height);
            return new Size(name.DesiredSize.Width + marksWidth, height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (Children.Count == 0) return finalSize;
            double x = 0;
            for (int i = 0; i < Children.Count; i++)
            {
                Control child = Children[i];
                double width = child.DesiredSize.Width;
                double top = System.Math.Max(0, (finalSize.Height - child.DesiredSize.Height) / 2);
                child.Arrange(new Rect(x, top, width, child.DesiredSize.Height));
                x += width;
            }
            return finalSize;
        }
    }
}
