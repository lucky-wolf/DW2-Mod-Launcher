using System;
using System.Linq;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using DW2ModLauncher.Avalonia.ViewModels;

namespace DW2ModLauncher.Avalonia.Views
{
    public partial class ModsView : UserControl
    {
        // The drag is run in-app (pointer capture + a rendered ghost of the row + an insertion line)
        // rather than through DragDrop.DoDragDropAsync, which is the OS drag and can't show a drag image.
        private const double DragThreshold = 6;
        private const double GapHeight = 6; // rows at/after the drop point slide down by this much

        private ModRowViewModel dragRow;
        private Point pressPoint;
        private Point grabOffset;
        private bool dragging;
        private int insertIndex;
        private Control sourceContainer;
        private RenderTargetBitmap ghostBitmap;
        private List<ModRowViewModel> limitFollow = new List<ModRowViewModel>();   // rows the dragged mod must stay below
        private List<ModRowViewModel> limitPrecede = new List<ModRowViewModel>();  // rows it must stay above

        public ModsView()
        {
            InitializeComponent();
            DescriptionView.LinkClicked += url => (DataContext as MainViewModel).OpenDescriptionLink(url);
            ModList.AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
            ModList.AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
            ModList.AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
            ModList.AddHandler(PointerCaptureLostEvent, delegate { EndDrag(false); }, RoutingStrategies.Tunnel);
            ModList.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            // Escape in the search box clears it; with it already empty the key goes on to whatever is next.
            FilterBox.KeyDown += (sender, e) => { if (e.Key == Key.Escape && !string.IsNullOrEmpty(FilterBox.Text)) { FilterBox.Text = ""; e.Handled = true; } };
            // Ctrl+F jumps to the search box with its text selected, wherever the focus is in the main window.
            AttachedToVisualTree += (sender, e) =>
            {
                TopLevel top = TopLevel.GetTopLevel(this);
                top?.AddHandler(KeyDownEvent, (s, args) =>
                {
                    if (args.Key != Key.F || args.KeyModifiers != KeyModifiers.Control || !IsEffectivelyVisible) return;
                    FilterBox.Focus();
                    FilterBox.SelectAll();
                    args.Handled = true;
                }, RoutingStrategies.Tunnel);
            };
            PreviewBorder.DoubleTapped += delegate { if (DataContext is MainViewModel m && m.OpenSteamPageCommand.CanExecute(null)) m.OpenSteamPageCommand.Execute(null); };
            // Bring the remembered selection into view once the list has been laid out (a restored row can be far down).
            Loaded += delegate { global::Avalonia.Threading.Dispatcher.UIThread.Post(() => ScrollToSelection(true), global::Avalonia.Threading.DispatcherPriority.Background); };
            DataContextChanged += delegate
            {
                if (DataContext is MainViewModel main)
                {
                    main.CaptureListScroll = CaptureScroll;
                    main.RevealSelectionRequested += delegate { global::Avalonia.Threading.Dispatcher.UIThread.Post(() => ScrollToSelection(false), global::Avalonia.Threading.DispatcherPriority.Background); };
                }
            };
            ModList.SelectionChanged += delegate { if (DataContext is MainViewModel picked) picked.SetSelectedRows(ModList.SelectedItems.OfType<ModRowViewModel>()); };
            ModList.DoubleTapped += delegate { if (DataContext is MainViewModel m && m.ModSettingsCommand.CanExecute(null)) m.ModSettingsCommand.Execute(null); };
            DetailsToggle.Click += delegate { SetDetailsCollapsed(DetailsPane.IsVisible); RememberCollapsed(); };
            ToolbarGrid.SizeChanged += delegate { PlaceSplitter(); };
            // The split is remembered when a drag ends; collapsed / open is a separate flag, so hiding the pane never overwrites the width.
            DetailsSplitter.DragCompleted += delegate { RememberSplit(); };
            Loaded += delegate { ApplySavedLayout(); };
            HeaderPanel.AddHandler(PointerPressedEvent, OnHeaderPressed, RoutingStrategies.Tunnel);
            HeaderPanel.AddHandler(PointerMovedEvent, OnHeaderMoved, RoutingStrategies.Tunnel);
            HeaderPanel.AddHandler(PointerReleasedEvent, OnHeaderReleased, RoutingStrategies.Tunnel);
            // Taking the capture from the pressed header button raises a capture-lost on the button first; only the panel's own counts.
            HeaderPanel.AddHandler(PointerCaptureLostEvent, delegate (object s, PointerCaptureLostEventArgs e) { if (e.Source == HeaderPanel) EndColumnDrag(); }, RoutingStrategies.Tunnel);
        }

        // ---- Dragging a column header to reorder the mod list's columns (the order is saved with the settings).

        private string draggedColumn;
        private Point columnPress;
        private bool columnDragging;
        private int columnTarget;

        private void OnHeaderPressed(object sender, PointerPressedEventArgs e)
        {
            draggedColumn = null;
            if (!e.GetCurrentPoint(HeaderPanel).Properties.IsLeftButtonPressed) return;
            Button header = (e.Source as Visual)?.FindAncestorOfType<Button>(true);
            if (header == null) return;
            draggedColumn = ColumnRowPanel.GetColumnId(header);
            columnPress = e.GetPosition(HeaderPanel);
        }

        private void OnHeaderMoved(object sender, PointerEventArgs e)
        {
            if (draggedColumn == null) return;
            Point at = e.GetPosition(HeaderPanel);
            if (!columnDragging)
            {
                if (Math.Abs(at.X - columnPress.X) < DragThreshold) return;
                columnDragging = true;
                e.Pointer.Capture(HeaderPanel);
                foreach (Control cell in HeaderPanel.InLayoutOrder())
                {
                    if (ColumnRowPanel.GetColumnId(cell) == draggedColumn) cell.Opacity = 0.5;
                }
            }
            List<Control> others = HeaderPanel.InLayoutOrder().Where(c => ColumnRowPanel.GetColumnId(c) != draggedColumn).ToList();
            columnTarget = others.Count(c => c.Bounds.X + c.Bounds.Width / 2 < at.X);
            double lineX = others.Count == 0 ? 0 : columnTarget < others.Count ? others[columnTarget].Bounds.X : others[others.Count - 1].Bounds.Right;
            ColumnDropLine.Margin = new Thickness(Math.Max(0, lineX - 1), 0, 0, 0);
            ColumnDropLine.IsVisible = true;
        }

        private void OnHeaderReleased(object sender, PointerReleasedEventArgs e)
        {
            if (!columnDragging)
            {
                draggedColumn = null;
                return;
            }
            // a drag is not a click on the header (sorting)
            e.Handled = true;
            string id = draggedColumn;
            int index = columnTarget;
            EndColumnDrag();
            if (DataContext is MainViewModel main) main.MoveColumn(id, index);
        }

        private void EndColumnDrag()
        {
            columnDragging = false;
            draggedColumn = null;
            ColumnDropLine.IsVisible = false;
            foreach (Control cell in HeaderPanel.Children) cell.Opacity = 1;
        }

        private bool layoutApplied;
        private const double MinDetailsFraction = 0.15;
        private const double MaxDetailsFraction = 0.7;

        /// <summary>Puts the split and the collapsed state back as they were when the launcher last closed.</summary>
        private void ApplySavedLayout()
        {
            if (layoutApplied || DataContext is not MainViewModel main) return;
            layoutApplied = true;
            if (main.DetailsFraction is double saved)
            {
                double f = Math.Clamp(saved, MinDetailsFraction, MaxDetailsFraction);
                RootGrid.ColumnDefinitions[0].Width = new GridLength(1 - f, GridUnitType.Star);
                RootGrid.ColumnDefinitions[2].Width = new GridLength(f, GridUnitType.Star);
            }
            PlaceSplitter();
            if (main.DetailsCollapsed) SetDetailsCollapsed(true);
        }

        /// <summary>The splitter starts level with the list, below the toolbar row (which the details pane shares).</summary>
        private void PlaceSplitter()
        {
            DetailsSplitter.Margin = new Thickness(0, ToolbarGrid.Bounds.Height + ToolbarGrid.Margin.Bottom, 0, 0);
        }

        private void RememberSplit()
        {
            if (DataContext is not MainViewModel main || !DetailsPane.IsVisible) return;
            double list = RootGrid.ColumnDefinitions[0].ActualWidth;
            double details = RootGrid.ColumnDefinitions[2].ActualWidth;
            if (list + details <= 0) return;
            main.SetDetailsFraction(details / (list + details));
        }

        private void RememberCollapsed()
        {
            if (DataContext is MainViewModel main) main.SetDetailsCollapsed(!DetailsPane.IsVisible);
        }

        private const double DetailsMinWidth = 220;
        private GridLength listWidthBeforeCollapse = new GridLength(7, GridUnitType.Star);
        private GridLength detailsWidthBeforeCollapse = new GridLength(3, GridUnitType.Star);

        /// <summary>Hides the details pane and gives its room to the list, or brings it back at the width it had.</summary>
        private void SetDetailsCollapsed(bool collapsed)
        {
            ColumnDefinition ListColumn = RootGrid.ColumnDefinitions[0];
            ColumnDefinition DetailsColumn = RootGrid.ColumnDefinitions[2];
            if (collapsed)
            {
                listWidthBeforeCollapse = ListColumn.Width;
                detailsWidthBeforeCollapse = DetailsColumn.Width;
                ListColumn.Width = new GridLength(1, GridUnitType.Star);
                DetailsColumn.MinWidth = 0;
                DetailsColumn.Width = new GridLength(0);
            }
            else
            {
                ListColumn.Width = listWidthBeforeCollapse;
                DetailsColumn.MinWidth = DetailsMinWidth;
                DetailsColumn.Width = detailsWidthBeforeCollapse;
            }
            DetailsPane.IsVisible = !collapsed;
            DetailsSplitter.IsVisible = !collapsed;
            // The toggle sits over the right end of the row; with the pane gone the list's toolbar makes room for it.
            ToolbarGrid.Margin = new Thickness(0, 0, collapsed ? DetailsToggle.Bounds.Width + 10 : 0, 10);
            DetailsToggleIcon.Data = Geometry.Parse(collapsed ? "M15.41 7.41L14 6l-6 6 6 6 1.41-1.41L10.83 12z" : "M10 6L8.59 7.41 13.17 12l-4.58 4.59L10 18l6-6z");
        }

        /// <summary>Notes the list's scroll offset and returns the action that puts it back (null before the list has been laid out).</summary>
        private Action CaptureScroll()
        {
            ScrollViewer scroller = ModList.FindDescendantOfType<ScrollViewer>();
            if (scroller == null || scroller.Viewport.Height <= 0) return null;
            double offset = scroller.Offset.Y;
            return () =>
            {
                ModList.UpdateLayout();
                double max = Math.Max(0, scroller.Extent.Height - scroller.Viewport.Height);
                scroller.Offset = scroller.Offset.WithY(Math.Min(offset, max));
            };
        }

        /// <summary>
        /// Brings the selected row into view, centred as far as the list's ends allow. A row already fully on screen stays where it is, unless
        /// <paramref name="always"/> (start-up: the remembered row is centred wherever it is). Waits for the list to be laid out first.
        /// </summary>
        private void ScrollToSelection(bool always, int attempt = 0)
        {
            if (DataContext is not MainViewModel m || m.SelectedRow == null) return;
            ScrollViewer view = ModList.FindDescendantOfType<ScrollViewer>();
            if (view == null || view.Viewport.Height <= 0)
            {
                // not laid out yet (start-up): try again shortly rather than scrolling by numbers that are not real yet
                if (attempt < 20) global::Avalonia.Threading.Dispatcher.UIThread.Post(() => ScrollToSelection(always, attempt + 1), global::Avalonia.Threading.DispatcherPriority.Background);
                return;
            }
            int current = m.VisibleMods.IndexOf(m.SelectedRow);
            if (!always && current >= 0 && ModList.ContainerFromIndex(current) is Control shown
                && shown.TranslatePoint(new Point(0, 0), view) is Point at
                && at.Y >= 0 && at.Y + shown.Bounds.Height <= view.Viewport.Height) return;
            ModList.ScrollIntoView(m.SelectedRow);
            // Then centre the row in the viewport where there is room (the offset is clamped, so rows near either end just stay put). Rows of a
            // virtualized list are measured as they appear, so the first pass can be off; a second pass settles it.
            for (int pass = 0; pass < 2; pass++)
            {
                ModList.UpdateLayout();
                int index = m.VisibleMods.IndexOf(m.SelectedRow);
                if (index < 0 || ModList.ContainerFromIndex(index) is not Control row) return;
                Point top = row.TranslatePoint(new Point(0, 0), view) ?? new Point(0, 0);
                double target = view.Offset.Y + top.Y + row.Bounds.Height / 2 - view.Viewport.Height / 2;
                double max = Math.Max(0, view.Extent.Height - view.Viewport.Height);
                view.Offset = view.Offset.WithY(Math.Max(0, Math.Min(target, max)));
            }
        }

        private static ModRowViewModel RowAt(Visual source)
        {
            ListBoxItem item = source?.FindAncestorOfType<ListBoxItem>(true);
            return item?.DataContext as ModRowViewModel;
        }

        private void OnPressed(object sender, PointerPressedEventArgs e)
        {
            dragRow = null;
            if (!e.GetCurrentPoint(ModList).Properties.IsLeftButtonPressed) return;
            // A click on the enable/disable glyph is a toggle, not the start of a drag.
            if ((e.Source as Visual)?.FindAncestorOfType<Button>(true) != null) return;
            dragRow = RowAt(e.Source as Visual);
            pressPoint = e.GetPosition(ModList);
            // Pressed runs before the list changes its selection: a plain click on the one selected row will deselect it on release.
            clickDeselects = dragRow != null && ModList.SelectedItems.Count == 1 && ReferenceEquals(ModList.SelectedItems[0], dragRow)
                && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) == KeyModifiers.None;
        }

        private bool clickDeselects;

        private void OnMoved(object sender, PointerEventArgs e)
        {
            if (dragRow == null) return;
            if (!e.GetCurrentPoint(ModList).Properties.IsLeftButtonPressed) { EndDrag(false); return; }
            Point now = e.GetPosition(ModList);
            if (!dragging)
            {
                if (Math.Abs(now.X - pressPoint.X) < DragThreshold && Math.Abs(now.Y - pressPoint.Y) < DragThreshold) return;
                if (DataContext is MainViewModel filtered && filtered.IsFiltering)
                {
                    dragRow = null;
                    filtered.SetStatus(filtered.L["DragNeedsNoFilter"]);
                    return;
                }
                if (!BeginDrag(e)) { dragRow = null; return; }
            }
            UpdateDrag(now);
        }

        private bool BeginDrag(PointerEventArgs e)
        {
            int from = IndexOf(dragRow);
            ListBoxItem container = from < 0 ? null : ModList.ContainerFromIndex(from) as ListBoxItem;
            if (container == null || container.Bounds.Width < 1 || container.Bounds.Height < 1) return false;

            double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            PixelSize size = new PixelSize((int)Math.Ceiling(container.Bounds.Width * scale), (int)Math.Ceiling(container.Bounds.Height * scale));
            RenderTargetBitmap bitmap = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
            bitmap.Render(container);
            ghostBitmap = bitmap;
            GhostImage.Source = bitmap;
            Ghost.Width = container.Bounds.Width;
            Ghost.Height = container.Bounds.Height;

            Point origin = container.TranslatePoint(new Point(0, 0), ModList) ?? new Point(0, 0);
            grabOffset = new Point(pressPoint.X - origin.X, pressPoint.Y - origin.Y);

            sourceContainer = container;
            if (DataContext is MainViewModel limits) limits.DragLimits(dragRow, out limitFollow, out limitPrecede);
            container.Opacity = 0.35;
            ModList.Cursor = new Cursor(StandardCursorType.DragMove);
            e.Pointer.Capture(ModList);
            dragging = true;
            if (DataContext is MainViewModel dragStarted) dragStarted.DragActive = true;
            Ghost.IsVisible = true;
            DropLine.IsVisible = true;
            return true;
        }

        private void UpdateDrag(Point now)
        {
            Canvas.SetLeft(Ghost, 0);
            Canvas.SetTop(Ghost, now.Y - grabOffset.Y);

            // Insertion point: before the first row whose midpoint is below the pointer, else after the last.
            int count = ModList.ItemCount;
            insertIndex = count;
            for (int i = 0; i < count; i++)
            {
                if (ModList.ContainerFromIndex(i) is not Control c) continue;
                Point top = c.TranslatePoint(new Point(0, 0), ModList) ?? new Point(0, 0);
                if (now.Y < top.Y + c.Bounds.Height / 2) { insertIndex = i; break; }
            }
            // A rule (loadAfter / loadBefore) stops the row at the nearest place it may go; the nearest row it cannot pass in each direction is tinted.
            ClampToLimits();
            // Only enabled mods are ordered, so an enabled mod gains nothing from going below the last other enabled one; the line stops there.
            if (DataContext is MainViewModel ceiling && dragRow != null && ceiling.DragInsertCeiling(dragRow) is int maxInsert)
            {
                // Never above its own row (that would be a move with no effect on the order); at or after it the row stays put or moves down only that far.
                if (insertIndex > maxInsert) insertIndex = Math.Max(maxInsert, ceiling.Mods.IndexOf(dragRow));
            }
            // Only the two rows that bracket the allowed range are tinted: the nearest one above that it must follow, the nearest below that it must precede.
            ModRowViewModel upperLimit = null, lowerLimit = null;
            if (DataContext is MainViewModel limited)
            {
                upperLimit = limitFollow.OrderByDescending(r => limited.Mods.IndexOf(r)).FirstOrDefault();
                lowerLimit = limitPrecede.OrderBy(r => limited.Mods.IndexOf(r)).FirstOrDefault();
            }
            for (int i = 0; i < count; i++)
            {
                if (ModList.ContainerFromIndex(i) is ListBoxItem item)
                    item.Classes.Set("dragLimit", item.DataContext is ModRowViewModel r && (r == upperLimit || r == lowerLimit));
            }
            // The line sits above the row now at the insertion point, or under the last row; rows that are not on screen leave it where it was.
            double lineY = 0;
            bool haveLine = false;
            if (insertIndex < count && ModList.ContainerFromIndex(insertIndex) is Control at)
            {
                lineY = (at.TranslatePoint(new Point(0, 0), ModList) ?? new Point(0, 0)).Y;
                haveLine = true;
            }
            else if (insertIndex >= count && count > 0 && ModList.ContainerFromIndex(count - 1) is Control last)
            {
                lineY = (last.TranslatePoint(new Point(0, 0), ModList) ?? new Point(0, 0)).Y + last.Bounds.Height;
                haveLine = true;
            }
            ApplyGap(insertIndex < count ? insertIndex : int.MaxValue);
            // Line sits in the middle of the gap; at the very end there is no gap, so it hugs the last row.
            double lineTop = insertIndex < count ? lineY + (GapHeight - DropLine.Height) / 2 : lineY - DropLine.Height;
            DropLine.Width = ModList.Bounds.Width;
            Canvas.SetLeft(DropLine, 0);
            Canvas.SetTop(DropLine, Math.Max(0, Math.Min(lineTop, ModList.Bounds.Height - DropLine.Height)));
            DropLine.IsVisible = haveLine;

            AutoScroll(now.Y);
        }

        /// <summary>
        /// Moves <see cref="insertIndex"/> to the nearest place the dragged mod's load-order rules allow. Returns the row it could not pass
        /// (the one the pointer is beyond), or null when the pointer is somewhere allowed. Rules that contradict each other clamp nothing.
        /// </summary>
        private ModRowViewModel ClampToLimits()
        {
            if (DataContext is not MainViewModel main || dragRow == null || (limitFollow.Count == 0 && limitPrecede.Count == 0)) return null;
            int from = main.Mods.IndexOf(dragRow);
            if (from < 0) return null;
            int wanted = insertIndex > from ? insertIndex - 1 : insertIndex;   // where the row would end up
            int Pos(ModRowViewModel r) { int i = main.Mods.IndexOf(r); return i > from ? i - 1 : i; }
            ModRowViewModel lowerRow = limitFollow.OrderByDescending(Pos).FirstOrDefault();
            ModRowViewModel upperRow = limitPrecede.OrderBy(Pos).FirstOrDefault();
            int lower = lowerRow == null ? 0 : Pos(lowerRow) + 1;
            int upper = upperRow == null ? main.Mods.Count - 1 : Pos(upperRow);
            if (lower > upper) return null;
            int clamped = Math.Max(lower, Math.Min(upper, wanted));
            if (clamped == wanted) return null;
            insertIndex = clamped >= from ? clamped + 1 : clamped;
            return wanted < lower ? lowerRow : upperRow;
        }

        // Opens the visual gap by translating the realized rows (render-only; layout and hit-testing are unchanged).
        private void ApplyGap(int gapBefore)
        {
            for (int i = 0; i < ModList.ItemCount; i++)
            {
                if (ModList.ContainerFromIndex(i) is not Control c) continue;
                c.RenderTransform = i >= gapBefore ? new TranslateTransform(0, GapHeight) : null;
            }
        }

        private void AutoScroll(double y)
        {
            ScrollViewer scroller = ModList.FindDescendantOfType<ScrollViewer>();
            if (scroller == null) return;
            const double edge = 36, step = 18;
            if (y < edge) scroller.Offset = scroller.Offset.WithY(Math.Max(0, scroller.Offset.Y - step));
            else if (y > ModList.Bounds.Height - edge) scroller.Offset = scroller.Offset.WithY(scroller.Offset.Y + step);
        }

        private void OnReleased(object sender, PointerReleasedEventArgs e)
        {
            // Only release the capture after a real drag: doing it on a plain click cancels the enable button's own click.
            bool wasDragging = dragging;
            ModRowViewModel pressed = dragRow;
            EndDrag(wasDragging);
            if (wasDragging) e.Pointer.Capture(null);
            else if (clickDeselects && pressed != null && ReferenceEquals(RowAt(e.Source as Visual), pressed)) ModList.SelectedItems.Clear();
            clickDeselects = false;
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && dragging) EndDrag(false);
        }

        private void EndDrag(bool drop)
        {
            ModRowViewModel moving = dragRow;
            int ins = insertIndex;
            bool wasDragging = dragging;
            dragRow = null;
            dragging = false;
            if (DataContext is MainViewModel dragEnded) dragEnded.DragActive = false;

            Ghost.IsVisible = false;
            DropLine.IsVisible = false;
            GhostImage.Source = null;
            ghostBitmap?.Dispose();
            ghostBitmap = null;
            ModList.Cursor = Cursor.Default;
            ApplyGap(int.MaxValue);
            for (int i = 0; i < ModList.ItemCount; i++)
            {
                if (ModList.ContainerFromIndex(i) is ListBoxItem item) item.Classes.Set("dragLimit", false);
            }
            limitFollow = new List<ModRowViewModel>();
            limitPrecede = new List<ModRowViewModel>();
            if (sourceContainer != null) sourceContainer.Opacity = 1;
            sourceContainer = null;

            if (!wasDragging || !drop || moving == null || DataContext is not MainViewModel main) return;
            int from = main.Mods.IndexOf(moving);
            if (from < 0) return;
            main.MoveRow(moving, ins > from ? ins - 1 : ins);
        }

        private int IndexOf(ModRowViewModel row)
        {
            return DataContext is MainViewModel main ? main.Mods.IndexOf(row) : -1;
        }
    }
}
