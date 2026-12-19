using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using DW2ModLauncher.Core.Services;

namespace DW2ModLauncher.Avalonia.Views
{
    /// <summary>
    /// Shows BBCode text the way Steam would (headings, bold, italic, underline, strike, lists, quotes, code, rules and links; see <see cref="BbCode"/>).
    /// Each paragraph is its own selectable text block. A click on a link raises <see cref="LinkClicked"/> with its address.
    /// </summary>
    public sealed class BbCodeView : Decorator
    {
        public static readonly StyledProperty<string> TextProperty = AvaloniaProperty.Register<BbCodeView, string>(nameof(Text), "");
        /// <summary>The "{Author} wrote:" line above a quote that names its author.</summary>
        public static readonly StyledProperty<string> QuoteByFormatProperty = AvaloniaProperty.Register<BbCodeView, string>(nameof(QuoteByFormat), "{Author}:");

        /// <summary>The right-click item that copies the address of the link under the pointer.</summary>
        public static readonly StyledProperty<string> CopyLinkTextProperty = AvaloniaProperty.Register<BbCodeView, string>(nameof(CopyLinkText), "Copy link address");
        /// <summary>The right-click item that copies the selected text.</summary>
        public static readonly StyledProperty<string> CopyTextProperty = AvaloniaProperty.Register<BbCodeView, string>(nameof(CopyText), "Copy");

        private const double ParagraphGap = 6;
        private const double ClickSlop = 4; // screen pixels a click may move between press and release
        private static readonly double[] HeadingSizes = { 0, 20, 17, 15 };

        static BbCodeView()
        {
            TextProperty.Changed.AddClassHandler<BbCodeView>((view, e) => view.Rebuild());
            QuoteByFormatProperty.Changed.AddClassHandler<BbCodeView>((view, e) => view.Rebuild());
            CopyLinkTextProperty.Changed.AddClassHandler<BbCodeView>((view, e) => view.Rebuild());
            CopyTextProperty.Changed.AddClassHandler<BbCodeView>((view, e) => view.Rebuild());
        }

        public string Text { get { return GetValue(TextProperty); } set { SetValue(TextProperty, value); } }
        public string CopyLinkText { get { return GetValue(CopyLinkTextProperty); } set { SetValue(CopyLinkTextProperty, value); } }
        public string CopyText { get { return GetValue(CopyTextProperty); } set { SetValue(CopyTextProperty, value); } }
        public string QuoteByFormat { get { return GetValue(QuoteByFormatProperty); } set { SetValue(QuoteByFormatProperty, value); } }

        /// <summary>Raised with the address of the link the player clicked.</summary>
        public event Action<string> LinkClicked;

        public BbCodeView()
        {
            // Clicking a paragraph focuses it, and the details pane then scrolls the whole (tall) paragraph into view, moving the text out from under the click.
            AddHandler(RequestBringIntoViewEvent, (object sender, RequestBringIntoViewEventArgs e) => e.Handled = true);
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            Rebuild();
        }

        private void Rebuild()
        {
            // colours come from the app's resources, which are only reachable once the control is in the window
            if (VisualRoot == null) return;
            List<BbBlock> blocks = BbCode.Parse(Text);
            Child = blocks.Count == 0 ? null : Build(blocks);
            IsVisible = blocks.Count > 0;
        }

        private IBrush Brush(string key)
        {
            object found = this.FindResource(key);
            if (found is IBrush brush) return brush;
            throw new InvalidOperationException("The launcher style has no brush named " + key + ".");
        }

        private StackPanel Build(IEnumerable<BbBlock> blocks)
        {
            StackPanel panel = new StackPanel { Spacing = ParagraphGap };
            foreach (BbBlock block in blocks) panel.Children.Add(BuildBlock(block));
            return panel;
        }

        private Control BuildBlock(BbBlock block)
        {
            switch (block)
            {
                case BbParagraph paragraph: return BuildParagraph(paragraph);
                case BbRule _: return new Border { Height = 1, Background = Brush("Dw2Blue"), Margin = new Thickness(0, 4) };
                case BbCodeBlock code:
                    return new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)),
                        Padding = new Thickness(8, 6),
                        Child = new SelectableTextBlock { Text = code.Text, FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,DejaVu Sans Mono,monospace"), TextWrapping = TextWrapping.Wrap, Foreground = Brush("Dw2Text") }
                    };
                case BbQuote quote: return BuildQuote(quote);
                case BbList list: return BuildList(list);
                default: throw new InvalidOperationException("Unknown BBCode block " + block.GetType().Name + ".");
            }
        }

        private Control BuildQuote(BbQuote quote)
        {
            StackPanel inner = new StackPanel { Spacing = ParagraphGap };
            if (!string.IsNullOrEmpty(quote.Author))
                inner.Children.Add(new TextBlock { Text = NamedText.Fill(QuoteByFormat, ("Author", quote.Author)), FontStyle = FontStyle.Italic, Foreground = Brush("Dw2Gold") });
            foreach (BbBlock block in quote.Blocks) inner.Children.Add(BuildBlock(block));
            return new Border { BorderBrush = Brush("Dw2BlueGlow"), BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(10, 2, 0, 2), Margin = new Thickness(6, 0, 0, 0), Child = inner };
        }

        private Control BuildList(BbList list)
        {
            StackPanel items = new StackPanel { Spacing = 3, Margin = new Thickness(10, 0, 0, 0) };
            int number = 1;
            foreach (List<BbBlock> item in list.Items)
            {
                Grid row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
                TextBlock marker = new TextBlock
                {
                    Text = list.Ordered ? (number++) + "." : "•",
                    MinWidth = 22,
                    TextAlignment = TextAlignment.Right,
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Top,
                    Foreground = Brush("Dw2Muted")
                };
                StackPanel content = Build(item);
                content.Spacing = 3;
                Grid.SetColumn(content, 1);
                row.Children.Add(marker);
                row.Children.Add(content);
                items.Children.Add(row);
            }
            return items;
        }

        private Control BuildParagraph(BbParagraph paragraph)
        {
            SelectableTextBlock text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brush(paragraph.HeadingLevel > 0 ? "Dw2Text" : "Dw2Muted") };
            if (paragraph.HeadingLevel > 0)
            {
                text.FontSize = HeadingSizes[paragraph.HeadingLevel];
                text.FontWeight = FontWeight.SemiBold;
                text.Margin = new Thickness(0, paragraph.HeadingLevel == 1 ? 6 : 3, 0, 0);
            }
            Dictionary<IBrush, string> links = new Dictionary<IBrush, string>();
            foreach (BbSpan span in paragraph.Spans)
            {
                Run run = new Run(span.Text);
                if (span.Bold) run.FontWeight = FontWeight.Bold;
                if (span.Italic) run.FontStyle = FontStyle.Italic;
                bool underline = span.Underline || span.Url != null;
                if (underline || span.Strike)
                {
                    TextDecorationCollection decorations = new TextDecorationCollection();
                    if (underline) decorations.Add(new TextDecoration { Location = TextDecorationLocation.Underline });
                    if (span.Strike) decorations.Add(new TextDecoration { Location = TextDecorationLocation.Strikethrough });
                    run.TextDecorations = decorations;
                }
                if (span.Url != null)
                {
                    // each link gets a brush of its own: the text layout reports the brush of the run under the pointer, which names the link
                    // without counting characters (a count drifts from the layout's own text positions)
                    IBrush linkBrush = new SolidColorBrush(((ISolidColorBrush)Brush("Dw2Gold")).Color);
                    run.Foreground = linkBrush;
                    links.Add(linkBrush, span.Url);
                }
                text.Inlines.Add(run);
            }
            if (links.Count > 0) WireLinks(text, links);
            return text;
        }

        /// <summary>
        /// The address of the link under a point of the text block, or null. The layout's own IsInside flag is not used: it reads false over plain link text
        /// here. A character's own box does not do either: the boxes leave gaps, so the spaces between characters would not count. The point must be within
        /// the text of its line (past the end of a line the nearest character is not under the pointer); the character found there names the link.
        /// </summary>
        private static string LinkAt(SelectableTextBlock text, Dictionary<IBrush, string> links, Point point)
        {
            var layout = text.TextLayout;
            int position = layout.HitTestPoint(point).TextPosition;
            foreach (var line in layout.TextLines)
            {
                if (position < line.FirstTextSourceIndex || position >= line.FirstTextSourceIndex + line.Length) continue;
                bool onText = point.X >= line.Start && point.X <= line.Start + line.Width;
                return onText ? LinkAtLayout(text, links, position) : null;
            }
            return null;
        }

        private static string LinkAtLayout(SelectableTextBlock text, Dictionary<IBrush, string> links, int position)
        {
            foreach (var line in text.TextLayout.TextLines)
            {
                int start = line.FirstTextSourceIndex;
                if (position < start || position >= start + line.Length) continue;
                foreach (var run in line.TextRuns)
                {
                    if (position < start + run.Length)
                    {
                        IBrush brush = run.Properties?.ForegroundBrush;
                        return brush != null && links.TryGetValue(brush, out string url) ? url : null;
                    }
                    start += run.Length;
                }
            }
            return null;
        }

        private void WireLinks(SelectableTextBlock text, Dictionary<IBrush, string> links)
        {
            Cursor hand = new Cursor(StandardCursorType.Hand);
            Cursor beam = new Cursor(StandardCursorType.Ibeam);
            string pressedLink = null;
            Point pressedAt = default;
            // The text block's own menu has a Copy that stays off over a link (nothing is selected by a click), so a paragraph with links gets a menu of its own:
            // copy the selection, and copy the address of the link under the pointer.
            MenuItem copyText = new MenuItem { Header = CopyText, IsVisible = false };
            MenuItem copyLink = new MenuItem { Header = CopyLinkText, IsVisible = false };
            string menuLink = null;
            copyText.Click += (sender, e) => text.Copy();
            copyLink.Click += async (sender, e) =>
            {
                IClipboard clipboard = TopLevel.GetTopLevel(text)?.Clipboard ?? throw new InvalidOperationException("The system gave the launcher no clipboard.");
                await clipboard.SetTextAsync(menuLink);
            };
            ContextMenu menu = new ContextMenu { Items = { copyText, copyLink } };
            // each item is there only when it applies (Copy with a selection, Copy link address with no selection and the pointer on a link); with neither there is no menu
            menu.Opening += (sender, e) => e.Cancel = !copyText.IsVisible && !copyLink.IsVisible;
            text.ContextMenu = menu;
            // SelectableTextBlock handles its own pointer events (to select text), so a plain += handler never hears them: ask for handled events too
            text.AddHandler(InputElement.PointerMovedEvent, (object sender, PointerEventArgs e) =>
            {
                string url = LinkAt(text, links, e.GetPosition(text));
                text.Cursor = url != null ? hand : beam;
                ToolTip.SetTip(text, url);
            }, RoutingStrategies.Bubble, true);
            // The link is decided when the button goes down and the click is judged by where the mouse is on screen: the pane can scroll between press and
            // release, which moves the text under the pointer. A press that is dragged away is a text selection, not a click.
            text.AddHandler(InputElement.PointerPressedEvent, (object sender, PointerPressedEventArgs e) =>
            {
                // The menu opens on the right button, and the text block marks its context request handled, so what the menu offers is worked out here.
                if (e.GetCurrentPoint(text).Properties.IsRightButtonPressed)
                {
                    menuLink = LinkAt(text, links, e.GetPosition(text));
                    // a selection is copied as text; the link's address is offered only when nothing is selected
                    bool selected = text.SelectionStart != text.SelectionEnd;
                    copyText.IsVisible = selected;
                    copyLink.IsVisible = !selected && menuLink != null;
                }
                pressedLink = e.GetCurrentPoint(text).Properties.IsLeftButtonPressed ? LinkAt(text, links, e.GetPosition(text)) : null;
                pressedAt = e.GetPosition(TopLevel.GetTopLevel(text));
            }, RoutingStrategies.Bubble, true);
            text.AddHandler(InputElement.PointerReleasedEvent, (object sender, PointerReleasedEventArgs e) =>
            {
                string url = pressedLink;
                pressedLink = null;
                if (url == null || e.InitialPressMouseButton != MouseButton.Left) return;
                Point now = e.GetPosition(TopLevel.GetTopLevel(text));
                if (Math.Abs(now.X - pressedAt.X) > ClickSlop || Math.Abs(now.Y - pressedAt.Y) > ClickSlop) return;
                LinkClicked?.Invoke(url);
            }, RoutingStrategies.Bubble, true);
        }
    }
}
