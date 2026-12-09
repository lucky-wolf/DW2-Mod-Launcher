using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace DW2ModLauncher.Loader
{
    // The in-game status line and its expandable panel.
    //
    // One line of text in the lower left of the screen summarises every code mod (StatusText.Line); clicking it opens a dialog: the
    // screen is dimmed, and a panel above the line shows one block per mod. The dim layer and the blocks take the clicks, so nothing
    // underneath is reachable while it is open, and any click closes it. The widgets are the game's own DWButton controls registered as custom controls, so they are drawn with
    // the rest of the interface and hide with it.
    //
    // Harmony is referenced at compile time (Lib.Harmony.Ref; the game's own 0Harmony.dll is used at runtime). Entry calls Install inside
    // a try/catch, so a missing or incompatible Harmony fails there and changes nothing for the mods.
    //
    // The rest runs on reflection. The loader is built on CI machines that do not have the game installed, so it cannot be
    // compiled against the game's assemblies; every game type, field and method is looked up by name once in Bind, and anything
    // missing throws there (one line in dw2modlauncher.log) instead of failing later on the render thread. A failed install changes nothing
    // for the mods or the game: the registry and dw2modlauncher.log still record everything.
    //
    // The game clears its custom controls whenever the interface is rebuilt (scaling change, new game), so a postfix on the
    // per-frame UserInterfaceController.Update adds the controls back whenever they are missing and keeps text and position current.
    internal static partial class StatusWidget
    {
        const string LineName = "DW2ML_StatusLine";
        const string RowPrefix = "DW2ML_StatusRow_";
        const string BackdropName = "DW2ML_StatusBackdrop";
        const string FlyoutName = "DW2ML_StatusFlyout";
        // in from the left of the screen; 5 past the old 10 to line up with the game's focus widget above it (matched by eye)
        const float IndentX = 23f;
        // The line's box has 5 px of padding under its text; it is let down by 3 so the text sits nearer the bottom edge (the box's lower edge is 2 px off the screen)
        // instead of crowding the widgets above. Code mods' clocks and the like use the same number (Settings Keeper's ScreenClock).
        const float BottomDrop = 3f;
        const long RefreshMs = 500;

        static Action<string> _log;
        static Game _g;
        static object _line;
        static object _backdrop;
        static bool _wasExpanded;
        static readonly List<object> _rows = new List<object>();
        static bool _expanded;
        static long _shownRevision = -1;
        static long _lastRefresh;
        static int _lastWidth;
        static int _lastHeight;
        static bool _reported;
        // The collapsed line can be shrunk to its marker, and the problems it shows can be dismissed until something new is reported.
        static bool _minimized;
        static string _dismissedSignature;
        // Rows before the actions: the header plus one per mod. Clicking a mod row opens its details in a flyout beside the list.
        static int _textRows;
        static readonly List<string> _modRowIds = new List<string>();
        static string _selectedId;
        static object _flyout;
        static bool _flyoutShown;
        static long _flyCopiedAt;
        static object _flyNote;
        static readonly ErrorNoteTracker _errorNote = new ErrorNoteTracker();
        static readonly Acknowledgements _acknowledged = new Acknowledgements();
        static object _errorNoteControl;
        const string ErrorNoteName = ModsPrefix + "ErrorNote";
        const string FlyNoteName = ModsPrefix + "FlyoutCopiedNote";
        static readonly List<RowAction> _actions = new List<RowAction>();
        enum RowAction { Dismiss, Minimize, PreviousPage, NextPage }
        static int _page;

        // For code outside the widget (ModMenu) that needs to put a line in the loader log once the widget is up.
        internal static void Log(string message) => _log?.Invoke(message);

        public static void Install(Action<string> log)
        {
            _log = log;
            _g = Game.Bind();

            MethodInfo target = _g.Controller.GetMethod("Update", BindingFlags.Public | BindingFlags.Static);
            if (target == null) throw new MissingMethodException("UserInterfaceController.Update not found");
            MethodInfo postfix = typeof(StatusWidget).GetMethod(nameof(UpdatePostfix), BindingFlags.Public | BindingFlags.Static);

            new Harmony("DW2ModLauncher.Loader.StatusWidget").Patch(target, postfix: new HarmonyMethod(postfix));
            _log("OK status widget: hooked UserInterfaceController.Update.");
        }

        // Harmony fills the two ints from Update's own parameters of the same names.
        public static void UpdatePostfix(int screenWidth, int screenHeight)
        {
            if (_g == null) return;
            try
            {
                if (_line == null) _line = NewButton(LineName, Kind.Line);
                if (_backdrop == null) _backdrop = NewButton(BackdropName, Kind.Backdrop);
                if (_flyout == null) _flyout = NewButton(FlyoutName, Kind.Row);

                StatusRegistry registry = ModStatus.Registry;
                long now = Environment.TickCount64;
                if (registry.Revision != _shownRevision || now - _lastRefresh >= RefreshMs
                    || screenWidth != _lastWidth || screenHeight != _lastHeight)
                {
                    _shownRevision = registry.Revision;
                    _lastRefresh = now;
                    _lastWidth = screenWidth;
                    _lastHeight = screenHeight;
                    List<ModStatusSnapshot> snapshot = registry.Snapshot();
                    _errorNote.Observe(snapshot, now);
                    Refresh(_acknowledged.Apply(snapshot), screenWidth, screenHeight);
                }

                // The dialog's controls exist only while it is open. Controls are drawn in the order they were added, so opening it
                // takes the line out first and puts it back last: dim layer, blocks, then the line on top.
                if (_expanded != _wasExpanded)
                {
                    _wasExpanded = _expanded;
                    EnsureAbsent(_line);
                }
                if (_expanded)
                {
                    EnsurePresent(_backdrop);
                    foreach (object row in _rows) EnsurePresent(row);
                    if (_flyoutShown) EnsurePresent(_flyout); else EnsureAbsent(_flyout);
                }
                else
                {
                    EnsureAbsent(_backdrop);
                    EnsureAbsent(_flyout);
                    foreach (object row in _rows) EnsureAbsent(row);
                }
                EnsurePresent(_line);

                UpdateErrorNote(now);

                // the note over the flyout fades every frame, not on the slower refresh
                if (_expanded && _flyoutShown && _flyCopiedAt != 0)
                {
                    UpdateCopiedNote(ref _flyNote, FlyNoteName, _flyCopiedAt, 23003f);
                }
                else if (_flyNote != null)
                {
                    EnsureAbsent(_flyNote);
                }

                MenuTick(screenWidth, screenHeight);
            }
            catch (Exception ex)
            {
                // never throw into the game's frame loop; report once and go quiet
                if (!_reported)
                {
                    _reported = true;
                    _log("ERROR status widget stopped: " + ex);
                }
                _g = null;
            }
        }

        static void Refresh(List<ModStatusSnapshot> mods, int screenWidth, int screenHeight)
        {
            Game g = _g;
            StatusLevel worst = StatusText.Worst(mods);
            string signature = worst >= StatusLevel.Warn ? Signature(mods) : null;
            bool dismissed = signature != null && signature == _dismissedSignature;
            if (dismissed) worst = StatusLevel.Ok;

            string marker = _expanded ? "[-]" : "[+]";
            string line = dismissed ? StatusStrings.Get("WidgetDismissedLine", ("Count", mods.Count)) : StatusText.Line(mods);
            string text = _minimized && !_expanded
                ? marker + (worst == StatusLevel.Error ? " /!\\" : worst == StatusLevel.Warn ? " !" : "")
                : marker + (worst == StatusLevel.Error ? " /!\\ " : " ") + line;
            object color = worst == StatusLevel.Error ? g.Bad : worst == StatusLevel.Warn ? g.Warn : g.Dim;

            float lineTop = PlaceAboveEdge(_line, text, color, screenWidth * 0.8f, 0f, screenHeight - 1f + BottomDrop);

            if (_expanded)
            {
                g.SetSizeAndPosition.Invoke(_backdrop, new object[] { g.Vec2(screenWidth, screenHeight), g.Vec2(0f, 0f) });
            }

            if (!_expanded)
            {
                return;
            }

            // The list is one short row per mod; the details of the selected mod open in a single flyout beside it, so the height
            // depends on the number of mods only and never on how much each mod reports.
            List<ModStatusSnapshot> all = StatusText.Ordered(mods);

            // Only as many mods as fit above the line are listed at once; the rest are on further pages (Previous / Next rows below).
            // The fixed rows are the header, up to two actions and up to two pager rows.
            g.MeasureSize("Ag", screenWidth, out _, out float sampleHeight);
            float rowHeight = sampleHeight + g.Margin.Get<float>(_line) * 2f + 4f;
            int perPage = Math.Max(3, (int)((lineTop - 8f) / rowHeight) - 5);
            int pages = Math.Max(1, (all.Count + perPage - 1) / perPage);
            if (_page >= pages) _page = pages - 1;
            List<ModStatusSnapshot> ordered = pages == 1 ? all : all.GetRange(_page * perPage, Math.Min(perPage, all.Count - _page * perPage));
            if (_selectedId != null && !ordered.Exists(m => m.Id == _selectedId)) _selectedId = null;
            var panel = new List<PanelRow>
            {
                new PanelRow { Level = StatusLevel.Ok, Text = StatusStrings.Get("WidgetHeader", ("Count", mods.Count)) }
            };
            _modRowIds.Clear();
            foreach (ModStatusSnapshot m in ordered)
            {
                _modRowIds.Add(m.Id);
                panel.Add(new PanelRow { Level = m.Level, Id = m.Id, Text = (m.Id == _selectedId ? "> " : "   ") + StatusText.Entry(m) });
            }
            _textRows = panel.Count;
            _actions.Clear();
            if (signature != null && !dismissed)
            {
                _actions.Add(RowAction.Dismiss);
                panel.Add(new PanelRow { Level = StatusLevel.Ok, Text = StatusStrings.Get("WidgetDismiss") });
            }
            if (_page > 0)
            {
                _actions.Add(RowAction.PreviousPage);
                panel.Add(new PanelRow { Level = StatusLevel.Ok, Text = StatusStrings.Get("WidgetPreviousPage", ("Page", _page), ("Pages", pages)) });
            }
            if (_page < pages - 1)
            {
                _actions.Add(RowAction.NextPage);
                panel.Add(new PanelRow { Level = StatusLevel.Ok, Text = StatusStrings.Get("WidgetNextPage", ("Page", _page + 2), ("Pages", pages), ("Count", all.Count)) });
            }
            _actions.Add(RowAction.Minimize);
            panel.Add(new PanelRow { Level = StatusLevel.Ok, Text = StatusStrings.Get(_minimized ? "WidgetShowLine" : "WidgetMinimize") });
            if (_rows.Count != panel.Count)
            {
                foreach (object row in _rows) EnsureAbsent(row);
                _rows.Clear();
                for (int i = 0; i < panel.Count; i++) _rows.Add(NewButton(RowPrefix + i, Kind.Row));
            }

            // one common width so the blocks line up; wrap at 60% of the screen
            float maxWidth = screenWidth * 0.6f;
            float width = 0f;
            foreach (PanelRow row in panel)
            {
                width = Math.Max(width, g.MeasureWidth(row.Text, maxWidth));
            }

            // blocks are stacked with no gaps; the first (worst) is at the top and the last sits directly on the line
            float bottom = lineTop;
            float selectedBottom = 0f;
            for (int i = panel.Count - 1; i >= 0; i--)
            {
                object rowColor = panel[i].Level == StatusLevel.Error ? g.Bad : panel[i].Level == StatusLevel.Warn ? g.Warn : g.Dim;
                if (panel[i].Id != null && panel[i].Id == _selectedId) selectedBottom = bottom;
                bottom = PlaceAboveEdge(_rows[i], panel[i].Text, rowColor, maxWidth, width, bottom);
            }

            _flyoutShown = _selectedId != null;
            if (!_flyoutShown)
            {
                return;
            }

            // The flyout sits right of the list with its bottom level with the selected row, pushed down if that would leave the screen.
            ModStatusSnapshot selected = ordered.Find(m => m.Id == _selectedId);
            float flyX = IndentX + width + g.Margin.Get<float>(_rows[0]) * 4f + 8f + 2f;
            float flyWidth = Math.Max(screenWidth * 0.2f, Math.Min(screenWidth * 0.5f, screenWidth - flyX - IndentX));
            object flyColor = selected.Level == StatusLevel.Error ? g.Bad : selected.Level == StatusLevel.Warn ? g.Warn : g.Dim;
            // clicking the flyout copies its text; a note over it says so (UpdatePostfix draws it)
            string flyText = StatusText.Block(selected);
            float flyTop = PlaceAboveEdge(_flyout, flyText, flyColor, flyWidth, 0f, selectedBottom, flyX);
            if (flyTop < 0f)
            {
                PlaceAboveEdge(_flyout, flyText, flyColor, flyWidth, 0f, selectedBottom - flyTop, flyX);
            }
        }

        // Sets text and colour and puts the control's bottom edge at bottomY, IndentX in from the left of the screen. Returns the top edge.
        // fixedWidth 0 = fit the text.
        static float PlaceAboveEdge(object button, string text, object color, float maxWidth, float fixedWidth, float bottomY, float x = IndentX)
        {
            Game g = _g;
            float margin = g.Margin.Get<float>(button);
            g.MeasureSize(text, maxWidth, out float textWidth, out float textHeight);
            float w = (fixedWidth > 0f ? fixedWidth : textWidth) + margin * 4f + 8f;
            float h = textHeight + margin * 2f + 4f;
            if (!string.Equals((string)g.Text.Get(button), text, StringComparison.Ordinal))
            {
                g.Text.Set(button, text);
            }
            g.ForeColor.Set(button, color);
            g.ButtonColor.Set(button, g.PanelBack);
            g.ButtonColorHover.Set(button, g.PanelBackHover);
            float top = bottomY - h;
            g.SetSizeAndPosition.Invoke(button, new object[] { g.Vec2(w, h), g.Vec2(x, top) });
            return top;
        }

        // What the problems currently are, so a dismissal holds until a different problem shows up.
        static string Signature(List<ModStatusSnapshot> mods)
        {
            var sb = new System.Text.StringBuilder();
            foreach (ModStatusSnapshot m in mods)
            {
                if (m.Level < StatusLevel.Warn) continue;
                sb.Append(m.Id).Append('|').Append(m.LoadError);
                foreach (string e in m.Errors) sb.Append('|').Append(e);
                foreach (StatusDetail d in m.Details)
                {
                    if (d.Level >= StatusLevel.Warn) sb.Append('|').Append(d.Key).Append(':').Append(d.Text);
                }
                sb.Append('#');
            }
            return sb.ToString();
        }

        enum Kind { Line, Row, Backdrop }

        static object NewButton(string name, Kind kind)
        {
            Game g = _g;
            object b = Activator.CreateInstance(g.Button);
            g.Name.Set(b, name);
            g.Visible.Set(b, true);
            g.PostScene.Set(b, true);
            // above the game's own interface, including its Game Menu panel (layer 22000) and the Mods dialog (22500), which the status
            // dialog can be opened from: dim layer under the blocks under the line.
            g.Layer.Set(b, kind == Kind.Backdrop ? 23000f : kind == Kind.Row ? 23001f : 23002f);
            g.ClipToRegion.Set(b, false);
            g.Margin.Set(b, 3f);
            g.TextAlignment.Set(b, g.AlignLeft);
            g.Initialize.Invoke(b, new object[] { g.FontSmall, g.FontSmall, null });
            // the line is bare text (a backing shows only while hovered); blocks have a dark backing so text stays readable
            g.ShowTexture.Set(b, kind != Kind.Line);
            g.ShowTextureHovered.Set(b, true);
            switch (kind)
            {
                case Kind.Backdrop:
                    g.ButtonColor.Set(b, g.DimLayer);
                    g.ButtonColorHover.Set(b, g.DimLayer);
                    break;
                case Kind.Row:
                    g.ButtonColor.Set(b, g.PanelBack);
                    g.ButtonColorHover.Set(b, g.PanelBackHover);
                    break;
                default:
                    g.ButtonColorHover.Set(b, g.PanelBackHover);
                    break;
            }
            g.ClickEvent.Set(b, Delegate.CreateDelegate(g.ClickEvent.Type, typeof(StatusWidget).GetMethod(nameof(OnClick), BindingFlags.NonPublic | BindingFlags.Static)));
            return b;
        }

        // A click on the line toggles the dialog and a click anywhere else on it closes it; the next frame's Refresh lays it out.
        static void OnClick(object sender, object args)
        {
            string name = sender == null ? null : (string)_g?.Name.Get(sender);
            if (name != null && name.StartsWith(ModsPrefix, StringComparison.Ordinal))
            {
                OnMenuClick(name);
                return;
            }
            if (name == FlyoutName)
            {
                CopyFlyout();
                return;
            }
            if (name != null && name.StartsWith(RowPrefix, StringComparison.Ordinal)
                && int.TryParse(name.Substring(RowPrefix.Length), out int modRow) && modRow >= 1 && modRow <= _modRowIds.Count)
            {
                string id = _modRowIds[modRow - 1];
                _selectedId = id == _selectedId ? null : id;
                _shownRevision = -1;
                return;
            }
            if (name != null && name.StartsWith(RowPrefix, StringComparison.Ordinal)
                && int.TryParse(name.Substring(RowPrefix.Length), out int index) && index >= _textRows && index - _textRows < _actions.Count)
            {
                RowAction action = _actions[index - _textRows];
                if (action == RowAction.PreviousPage || action == RowAction.NextPage)
                {
                    // paging keeps the dialog open; the flyout belongs to a row on the old page, so it closes
                    _page += action == RowAction.NextPage ? 1 : -1;
                    _selectedId = null;
                    _shownRevision = -1;
                    return;
                }
                if (action == RowAction.Minimize) _minimized = !_minimized;
                else _dismissedSignature = Signature(_acknowledged.Apply(ModStatus.Registry.Snapshot()));
            }
            _expanded = !_expanded;
            _shownRevision = -1;
        }

        // Puts the selected mod's errors (or all its details when it has none) on the clipboard (for a bug report) and lets the next Refresh show the confirmation.
        static void CopyFlyout()
        {
            ModStatusSnapshot selected = StatusText.Ordered(ModStatus.Registry.Snapshot()).Find(m => m.Id == _selectedId);
            if (selected == null) return;
            if (Clipboard.SetText(StatusText.CopyText(selected)))
            {
                _flyCopiedAt = Environment.TickCount64;
                // taking a copy acknowledges what it holds: the mod stops showing yellow or red until it reports something new
                _acknowledged.Acknowledge(selected);
                _shownRevision = -1;
            }
            else
            {
                _log("WARN status widget: could not copy the mod details to the clipboard.");
            }
        }

        static bool IsPresent(object control)
        {
            Game g = _g;
            string name = (string)g.Name.Get(control);
            lock (g.CustomControlLock.GetStatic())
            {
                return ((IDictionary)g.CustomControls.GetStatic()).Contains(name);
            }
        }

        static void EnsurePresent(object control)
        {
            if (!IsPresent(control)) _g.AddCustomControl.Invoke(null, new[] { control });
        }

        static void EnsureAbsent(object control)
        {
            if (IsPresent(control)) _g.RemoveCustomControl.Invoke(null, new[] { control });
        }

        // A field or property looked up by name, so callers do not care which one the game declares.
        sealed class Slot
        {
            readonly FieldInfo _field;
            readonly PropertyInfo _property;

            Slot(FieldInfo f, PropertyInfo p)
            {
                _field = f;
                _property = p;
            }

            public Type Type => _field != null ? _field.FieldType : _property.PropertyType;

            public static Slot Find(Type owner, string name, BindingFlags scope)
            {
                FieldInfo f = owner.GetField(name, scope);
                if (f != null) return new Slot(f, null);
                PropertyInfo p = owner.GetProperty(name, scope);
                if (p != null) return new Slot(null, p);
                throw new MissingMemberException(owner.Name + "." + name + " not found");
            }

            public object Get(object o) => _field != null ? _field.GetValue(o) : _property.GetValue(o);

            public T Get<T>(object o) => (T)Convert.ChangeType(Get(o), typeof(T));

            public object GetStatic() => Get(null);

            public void Set(object o, object value)
            {
                if (_field != null) _field.SetValue(o, value); else _property.SetValue(o, value);
            }
        }

        // Every game member the widget touches, resolved once.
        sealed class Game
        {
            const BindingFlags Inst = BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy;
            const BindingFlags Stat = BindingFlags.Public | BindingFlags.Static;

            public Type Button;
            public Type Renderer;
            public Slot GameMenuPanel;
            Slot _themeText, _themeBack, _themeBackHover;
            public Type Controller;
            public Slot Name, Visible, PostScene, Layer, ClipToRegion, Margin, TextAlignment, ForeColor, Text;
            public Slot Size, Position, Enabled;
            public object FontNormalSize => Enum.Parse(Initialize.GetParameters()[0].ParameterType, "Normal");
            public object FontLargeSize => Enum.Parse(Initialize.GetParameters()[0].ParameterType, "Large");
            public Slot ShowTexture, ShowTextureHovered, ButtonColor, ButtonColorHover, ClickEvent, FontNormal;
            public Slot CustomControls, CustomControlLock;
            public MethodInfo Initialize, SetSizeAndPosition, AddCustomControl, RemoveCustomControl, Measure;
            public object FontSmall, AlignLeft;
            public object Warn, Bad, DimLayer, Yellow;

            // the game's current theme, read each time so a changed colour theme shows up without a restart
            public object Dim => _themeText.GetStatic();
            public object PanelBack => _themeBack.GetStatic();
            public object PanelBackHover => _themeBackHover.GetStatic();

            Type _vec2;
            Slot _vx, _vy;
            ConstructorInfo _vec2Ctor;
            Func<int, int, int, int, object> _color;
            object _measureFont;

            public static Game Bind()
            {
                var g = new Game();
                Assembly ui = Assembly.Load("DistantWorlds.UI");
                Assembly types = Assembly.Load("DistantWorlds.Types");

                g.Button = ui.GetType("DistantWorlds.UI.DWButton", throwOnError: true);
                g.Controller = ui.GetType("DistantWorlds.UI.UserInterfaceController", throwOnError: true);
                Type drawing = types.GetType("DistantWorlds.Types.DrawingHelper", throwOnError: true);

                g.Name = Slot.Find(g.Button, "Name", Inst);
                g.Size = Slot.Find(g.Button, "Size", Inst);
                g.Position = Slot.Find(g.Button, "Position", Inst);
                g.Enabled = Slot.Find(g.Button, "Enabled", Inst);
                g.Renderer = FindType("DistantWorlds2.DWRendererBase");
                g.GameMenuPanel = Slot.Find(g.Renderer, "GameMenuPanel", Stat);
                g.Visible = Slot.Find(g.Button, "Visible", Inst);
                g.PostScene = Slot.Find(g.Button, "PostScene", Inst);
                g.Layer = Slot.Find(g.Button, "Layer", Inst);
                g.ClipToRegion = Slot.Find(g.Button, "ClipToRegion", Inst);
                g.Margin = Slot.Find(g.Button, "Margin", Inst);
                g.TextAlignment = Slot.Find(g.Button, "TextAlignment", Inst);
                g.ForeColor = Slot.Find(g.Button, "ForeColor", Inst);
                g.Text = Slot.Find(g.Button, "Text", Inst);
                g.ShowTexture = Slot.Find(g.Button, "ShowTexture", Inst);
                g.ShowTextureHovered = Slot.Find(g.Button, "ShowTextureHovered", Inst);
                g.ButtonColor = Slot.Find(g.Button, "ButtonColor", Inst);
                g.ButtonColorHover = Slot.Find(g.Button, "ButtonColorHover", Inst);
                g.ClickEvent = Slot.Find(g.Button, "ClickEvent", Inst);
                g.FontNormal = Slot.Find(g.Button, "FontNormal", Inst);
                g.CustomControls = Slot.Find(g.Controller, "CustomControls", Stat);
                g.CustomControlLock = Slot.Find(g.Controller, "CustomControlLock", Stat);

                g.SetSizeAndPosition = RequireMethod(g.Button, "SetSizeAndPosition", 2);
                g.Initialize = RequireMethod(g.Button, "Initialize", 3);
                g.AddCustomControl = g.Controller.GetMethod("AddCustomControl", Stat) ?? throw new MissingMethodException("AddCustomControl");
                g.RemoveCustomControl = g.Controller.GetMethod("RemoveCustomControl", Stat) ?? throw new MissingMethodException("RemoveCustomControl");

                // enums and structs are taken from the members that use them, so no assembly or namespace is hard-coded
                g.AlignLeft = Enum.Parse(g.TextAlignment.Type, "Left");
                g.FontSmall = Enum.Parse(g.Initialize.GetParameters()[0].ParameterType, "Small");
                g.BindStructs(g.ForeColor.Type, RequireField(g.Button, "Position").FieldType);

                // Measure(string, SpriteFont, float) -> Vector2
                foreach (MethodInfo m in drawing.GetMethods(Stat))
                {
                    ParameterInfo[] ps = m.GetParameters();
                    if (m.Name == "MeasureStringDropShadowWordWrapWithSize" && ps.Length == 3 && ps[0].ParameterType == typeof(string)
                        && ps[1].ParameterType == g.FontNormal.Type && ps[2].ParameterType == typeof(float))
                    {
                        g.Measure = m;
                        break;
                    }
                }
                if (g.Measure == null) throw new MissingMethodException("DrawingHelper.MeasureStringDropShadowWordWrapWithSize(string, SpriteFont, float)");

                g.Warn = g._color(240, 190, 80, 255);
                g.Yellow = g._color(255, 255, 0, 255);
                g.Bad = g._color(255, 90, 90, 255);
                Type colors = types.GetType("DistantWorlds.Types.ColorHelper", throwOnError: true);
                g._themeText = Slot.Find(colors, "ForeColor", Stat);
                g._themeBack = Slot.Find(colors, "ButtonColor", Stat);
                g._themeBackHover = Slot.Find(colors, "ButtonColorHover", Stat);
                g.DimLayer = g._color(0, 0, 0, 150);
                return g;
            }

            void BindStructs(Type colorType, Type vectorType)
            {
                _vec2 = vectorType;
                _vec2Ctor = vectorType.GetConstructor(new[] { typeof(float), typeof(float) }) ?? throw new MissingMethodException("Vector2(float, float)");
                _vx = Slot.Find(vectorType, "X", BindingFlags.Public | BindingFlags.Instance);
                _vy = Slot.Find(vectorType, "Y", BindingFlags.Public | BindingFlags.Instance);

                ConstructorInfo byteCtor = colorType.GetConstructor(new[] { typeof(byte), typeof(byte), typeof(byte), typeof(byte) });
                ConstructorInfo floatCtor = colorType.GetConstructor(new[] { typeof(float), typeof(float), typeof(float), typeof(float) });
                if (byteCtor != null)
                {
                    _color = (r, gr, b, a) => byteCtor.Invoke(new object[] { (byte)r, (byte)gr, (byte)b, (byte)a });
                }
                else if (floatCtor != null)
                {
                    _color = (r, gr, b, a) => floatCtor.Invoke(new object[] { r / 255f, gr / 255f, b / 255f, a / 255f });
                }
                else
                {
                    throw new MissingMethodException("Color(byte, byte, byte, byte)");
                }
            }

            public float VecX(object v) => _vx.Get<float>(v);

            public float VecY(object v) => _vy.Get<float>(v);

            static Type FindType(string fullName)
            {
                foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type t = a.GetType(fullName);
                    if (t != null) return t;
                }
                throw new TypeLoadException(fullName + " not found in any loaded assembly");
            }

            public object Vec2(float x, float y) => _vec2Ctor.Invoke(new object[] { x, y });

            // the font is the one the buttons use (small), read from a live control the first time it is needed
            public void MeasureSize(string text, float maxWidth, out float width, out float height)
            {
                object size = Measure.Invoke(null, new[] { text, MeasureFont(), (object)maxWidth });
                width = _vx.Get<float>(size);
                height = _vy.Get<float>(size);
            }

            public float MeasureWidth(string text, float maxWidth)
            {
                MeasureSize(text, maxWidth, out float w, out _);
                return w;
            }

            object MeasureFont()
            {
                if (_measureFont == null)
                {
                    // a throwaway button initialised with the same font size as the real ones
                    object probe = Activator.CreateInstance(Button);
                    Initialize.Invoke(probe, new object[] { FontSmall, FontSmall, null });
                    _measureFont = FontNormal.Get(probe);
                }
                return _measureFont;
            }

            static MethodInfo RequireMethod(Type owner, string name, int parameterCount)
            {
                foreach (MethodInfo m in owner.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (m.Name == name && m.GetParameters().Length == parameterCount) return m;
                }
                throw new MissingMethodException(owner.Name + "." + name + "(" + parameterCount + " parameters) not found");
            }

            static FieldInfo RequireField(Type owner, string name)
                => owner.GetField(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy)
                   ?? throw new MissingFieldException(owner.Name + "." + name);
        }
    }
}
