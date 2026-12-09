using System;
using System.Collections.Generic;
using System.Reflection;

namespace DW2ModLauncher.Loader
{
    // The Mods item on the game's Game Menu (the Esc panel) and the dialog it opens (docs/Mod Menu.md).
    //
    // The game's panel is a fixed list of hand-placed buttons with no extension point, so each frame (from the status widget's Update
    // postfix) while the panel is visible this adds two real game buttons to it: Mods, over the Random Seed label (which is hidden),
    // and a Random Seed button below it that copies the seed to the clipboard. The panel is made one row taller to fit. Mods opens a
    // modal Dialog (the game's own class, used for Settings) with one button per entry, centered like Settings.
    //
    // Like the status widget this is all reflection, and everything it needs is looked up once in MenuGame.Bind; a failure there
    // logs one line and leaves only this feature out.
    internal static partial class StatusWidget
    {
        const string ModsPrefix = "DW2ML_Mods";
        const string ModsButtonName = ModsPrefix + "Button";
        const string SeedButtonName = ModsPrefix + "SeedButton";
        const string ModsCloseName = ModsPrefix + "Close";
        const string ModsCloseAllName = ModsPrefix + "CloseAll";
        const string ModsBackName = ModsPrefix + "Back";
        // A click this soon after a dialog opens is the one that opened it (or the one that closed the dialog under it), not the player's
        // next: it must not press a button of the new dialog (a Close under the cursor would leave the whole menu).
        const long ClickGuardMs = 250;
        const string ModsItemPrefix = ModsPrefix + "Item_";
        const string LauncherLabel = "DW2 Mod Launcher";
        const string CopiedLabelName = ModsPrefix + "CopiedLabel";
        // the "Copied to clipboard" note on the launcher's dialogs holds, then fades out
        const long NoteHoldMs = 600;
        const long NoteFadeMs = 1000;
        const long CopiedMs = 2000;

        static MenuGame _m;
        static bool _menuFailed;
        static bool _launcherEntryAdded;
        static object _menuPanel;
        static object _modsButton;
        static object _seedButton;
        static object _dialog;
        static List<MenuEntrySnapshot> _menuShown = new List<MenuEntrySnapshot>();
        static string _seedText;
        static long _copiedAt;
        static float _grownFor;
        // what clicking the text of the launcher dialog (loaded mods / game data) copies, and when it was last copied
        static string _aboutCopyText;
        static long _aboutCopiedAt;

        // Called every frame from the Update postfix; cheap unless the Game Menu is up.
        static void MenuTick(int screenWidth, int screenHeight)
        {
            if (_menuFailed) return;
            try
            {
                if (_m == null) _m = MenuGame.Bind(_g);
                _m.TickCopyOverlay();
                JoinEscapeStack();
                if (ModMenu.TakeShowRequest() && _g.GameMenuPanel.GetStatic() is object open && _g.Visible.Get<bool>(open) && _dialog == null)
                {
                    OpenDialog();
                }
                if (ModMenu.TakeReturnRequest() && _g.GameMenuPanel.GetStatic() is object up && _g.Visible.Get<bool>(up) && _dialog == null)
                {
                    ReturnToGame();
                }
                if (!_launcherEntryAdded)
                {
                    _launcherEntryAdded = true;
                    // the launcher's own group: Starting Mods (what built this game) and Current Mods (what is loaded now)
                    ModMenu.Registry.AddGroup(MenuRegistry.LauncherId, LauncherLabel);
                    ModMenu.Registry.AddChild(MenuRegistry.LauncherId, MenuRegistry.LauncherId + ".starting", StatusStrings.Get("WidgetMenuStartingMods"), OpenGameData);
                    ModMenu.Registry.AddChild(MenuRegistry.LauncherId, MenuRegistry.LauncherId + ".current", StatusStrings.Get("WidgetMenuCurrentMods"), OpenStatusFromMenu);
                }

                object panel = _g.GameMenuPanel.GetStatic();
                if (panel == null || !_g.Visible.Get<bool>(panel))
                {
                    CloseDialog();
                    return;
                }
                if (!ReferenceEquals(panel, _menuPanel)) AttachToPanel(panel);
                LayoutPanel(panel);
            }
            catch (Exception ex)
            {
                _menuFailed = true;
                _log("ERROR mods menu stopped: " + ex);
            }
        }

        static void AttachToPanel(object panel)
        {
            MenuGame m = _m;
            _menuPanel = panel;
            _grownFor = 0f;
            _seedText = null;
            _modsButton = m.NewButton(ModsButtonName, StatusStrings.Get("WidgetMenuMods"));
            _seedButton = m.NewButton(SeedButtonName, "");
            m.AddControl.Invoke(panel, new[] { _modsButton });
            m.AddControl.Invoke(panel, new[] { _seedButton });
        }

        // The game lays the panel out again every time it is shown, so this puts things back each frame (it only writes what differs).
        static void LayoutPanel(object panel)
        {
            Game g = _g;
            MenuGame m = _m;
            object label = m.SeedLabel.Get(panel);
            if (label == null) return;

            // the label is the game's "Random Seed: N" text; it is replaced, but still the source of the number
            string labelText = (string)m.LabelText(label).Get(label);
            if (!string.IsNullOrEmpty(labelText) && labelText != _seedText) _seedText = labelText;
            g.Visible.Set(label, false);

            object pos = g.Position.Get(label);
            object size = g.Size.Get(label);
            float x = g.VecX(pos), y = g.VecY(pos), h = g.VecY(size);
            float gap = m.SmallGap;

            g.SetSizeAndPosition.Invoke(_modsButton, new object[] { size, pos });
            g.SetSizeAndPosition.Invoke(_seedButton, new object[] { size, g.Vec2(x, y + h + gap) });

            // one more row: the game sizes the panel when it is shown, so grow it once per showing
            object panelSize = g.Size.Get(panel);
            float panelWidth = g.VecX(panelSize), panelHeight = g.VecY(panelSize);
            if (_grownFor == 0f || panelHeight < _grownFor - 0.5f)
            {
                float grown = panelHeight + h + gap + m.BottomPadding;
                g.SetSizeAndPosition.Invoke(panel, new object[] { g.Vec2(panelWidth, grown), g.Position.Get(panel) });
                _grownFor = grown;
            }

            bool copied = _copiedAt != 0 && Environment.TickCount64 - _copiedAt < CopiedMs;
            if (_copiedAt != 0 && !copied) _copiedAt = 0;
            string seedButtonText = copied ? StatusStrings.Get("WidgetMenuCopied") : string.IsNullOrEmpty(_seedText) ? StatusStrings.Get("WidgetMenuSeed") : _seedText;
            if (!string.Equals((string)g.Text.Get(_seedButton), seedButtonText, StringComparison.Ordinal))
            {
                g.Text.Set(_seedButton, seedButtonText);
            }
        }

        static long _dialogOpenedAt;

        // Escape goes up one level, using the Escape stack Settings Keeper offers as a live channel (its contract: Action<string name,
        // Func<bool> isOpen, Action close>, v1). Settings Keeper loads after the loader starts, so it is asked for until it is there; without it
        // Escape does what it always did (it closes the Game Menu, and the dialogs with it).
        const string EscapeChannel = "settings-keeper.escape-stack";
        static bool _escapeJoined;
        static long _escapeAskedAt;

        static void JoinEscapeStack()
        {
            if (_escapeJoined) return;
            long now = Environment.TickCount64;
            if (now - _escapeAskedAt < 1000) return;
            _escapeAskedAt = now;
            if (LiveChannels.ProviderOf(EscapeChannel) == null) return;
            if (LiveChannels.Get("DW2ModLauncher.Loader", EscapeChannel, 1, typeof(Action<string, Func<bool>, Action>)) is Action<string, Func<bool>, Action> register)
            {
                register("mod-launcher.menu", () => _dialog != null || (_m != null && _m.AboutIsUp), EscapeBack);
                register("mod-launcher.status", () => _expanded, EscapeStatusBack);
                _escapeJoined = true;
                _log("OK mods menu: Escape goes back one level in the menu dialogs and the status widget (Settings Keeper's Escape stack).");
            }
        }

        // The status widget (the line at the lower left): the open mod's details first, then the list itself.
        static void EscapeStatusBack()
        {
            if (_selectedId != null) _selectedId = null;
            else _expanded = false;
            _shownRevision = -1;
        }

        // One level up: a list goes back to the launcher dialog, a group's dialog to the Mods dialog, the Mods dialog to the Game Menu.
        static void EscapeBack()
        {
            try
            {
                if (_m.AboutIsUp)
                {
                    OnAboutClose(null, null);
                }
                else if (_dialog != null && _groupShown != null)
                {
                    OpenDialog(null, null, instant: true);
                }
                else
                {
                    CloseDialog();
                }
            }
            catch (Exception ex)
            {
                _log("ERROR mods menu: Escape could not go back: " + ex);
            }
        }

        static void OnMenuClick(string name)
        {
            bool guarded = Environment.TickCount64 - _dialogOpenedAt < ClickGuardMs;
            _log("INFO mods menu: click " + name + " (group " + (_groupShown ?? "none") + (guarded ? ", ignored: the dialog just opened" : "") + ")");
            if (guarded) return;
            if (name == ModsButtonName)
            {
                OpenDialog();
            }
            else if (name == SeedButtonName)
            {
                CopySeed();
            }
            else if (name == ModsCloseAllName)
            {
                // Close on the launcher's own dialog ends the whole stack: back to the game
                CloseDialog();
                ReturnToGame();
            }
            else if (name == ModsBackName)
            {
                // Back is one step up: from a group's dialog to the Mods dialog
                OpenDialog();
            }
            else if (name == ModsCloseName || name.EndsWith("_Close", StringComparison.Ordinal))
            {
                if (_groupShown != null)
                {
                    // a group's dialog goes back to the Mods dialog
                    OpenDialog();
                    return;
                }
                // closing the launcher's menu is the end of the stack: back to the game
                CloseDialog();
                ReturnToGame();
            }
            else if (name.StartsWith(ModsItemPrefix, StringComparison.Ordinal))
            {
                if (!int.TryParse(name.Substring(ModsItemPrefix.Length), out int index) || index < 0 || index >= _menuShown.Count) return;
                MenuEntrySnapshot entry = _menuShown[index];
                if (!entry.Enabled) return;
                if (entry.IsGroup)
                {
                    OpenDialog(entry.Id, entry.Label);
                    return;
                }
                CloseDialog();
                entry.OnClick();
            }
        }

        static void CopySeed()
        {
            // "Random Seed: 2141791" -> 2141791
            string text = _seedText ?? "";
            int colon = text.LastIndexOf(':');
            string seed = (colon >= 0 ? text.Substring(colon + 1) : text).Trim();
            if (seed.Length == 0) return;
            if (Clipboard.SetText(seed))
            {
                _copiedAt = Environment.TickCount64;
            }
            else
            {
                _log("WARN mods menu: could not copy the seed to the clipboard.");
            }
        }

        // Clicking the text of the launcher dialog puts the whole list (not just the lines that fit) on the clipboard; the dialog shows a note that fades.
        static void CopyAboutText()
        {
            if (string.IsNullOrEmpty(_aboutCopyText)) return;
            if (Clipboard.SetText(_aboutCopyText))
            {
                _aboutCopiedAt = Environment.TickCount64;
            }
            else
            {
                _log("WARN mods menu: could not copy the dialog text to the clipboard.");
            }
        }

        // The yellow "Copied to clipboard" note: bare text in the middle of the screen, whoever copied. Fully shown for NoteHoldMs after
        // copiedAt, then fading out; removed when done. The control is made on first use. Called every frame by whatever has something copyable up.
        static void UpdateCopiedNote(ref object note, string name, long copiedAt, float layer)
        {
            long age = copiedAt == 0 ? long.MaxValue : Environment.TickCount64 - copiedAt;
            float alpha = age >= NoteHoldMs + NoteFadeMs ? 0f : age <= NoteHoldMs ? 1f : 1f - (age - NoteHoldMs) / (float)NoteFadeMs;
            ShowNote(ref note, name, StatusStrings.Get("WidgetMenuCopied"), alpha, layer, false);
        }

        // The red error note, in the same place and font: names the mods that reported an error, with a count for a mod that reported more than one.
        // Called every frame (the fade is per frame, not per refresh).
        static void UpdateErrorNote(long now)
        {
            if (_m == null) return; // the menu code binds on the first frame; the note holds long enough to show a frame later
            float alpha = _errorNote.Alpha(now);
            string text = null;
            if (alpha > 0f)
            {
                var names = new List<string>();
                foreach (KeyValuePair<string, int> mod in _errorNote.Mods)
                    names.Add(mod.Value > 1 ? StatusStrings.Get("WidgetErrorNoteMod", ("Mod", mod.Key), ("Count", mod.Value)) : mod.Key);
                text = StatusStrings.Get("WidgetErrorNote", ("Mods", string.Join(StatusStrings.Get("WidgetListSeparator"), names)));
            }
            if (alpha <= 0f && _errorNoteControl == null) return;
            ShowNote(ref _errorNoteControl, ErrorNoteName, text, alpha, 23004f, true);
        }

        // One brief note: bare text of the game's own message font, yellow or red, fully shown at alpha 1 and gone (control removed) at 0.
        static void ShowNote(ref object note, string name, string text, float alpha, float layer, bool red)
        {
            Game g = _g;
            if (note == null)
            {
                note = _m.NewButton(name, "");
                _m.UseHeaderFont(note);
                g.Layer.Set(note, layer);
                g.ShowTexture.Set(note, false);
                g.ShowTextureHovered.Set(note, false);
                g.ForeColor.Set(note, red ? g.Bad : g.Yellow);
            }
            if (alpha <= 0f)
            {
                g.Visible.Set(note, false);
                EnsureAbsent(note);
                return;
            }
            // The game's own brief-message place and font (the "Distance ruler active" hint): Header, bold, yellow, centered, a tenth of the way
            // down. The control is the whole screen wide so the phrase never wraps.
            if (!string.Equals((string)g.Text.Get(note), text, StringComparison.Ordinal)) g.Text.Set(note, text);
            int screenWidth = _m.ScreenWidth(), screenHeight = _m.ScreenHeight();
            float h = screenHeight * 0.08f;
            g.SetSizeAndPosition.Invoke(note, new object[] { g.Vec2(screenWidth, h), g.Vec2(0f, screenHeight * 0.09f) });
            // set both so the game's own opacity easing leaves it where it is
            _m.SetOpacity(note, alpha);
            g.Visible.Set(note, true);
            EnsurePresent(note);
        }

        // the group whose dialog is up (null: the top-level Mods dialog)
        static string _groupShown;

        static void OpenDialog() => OpenDialog(null, null);

        static void OpenDialog(string group, string groupLabel, bool instant = false)
        {
            CloseDialog();
            _groupShown = group;
            _menuShown = ModMenu.Registry.Snapshot(group);
            _dialog = _m.BuildDialog(_menuShown, group == null ? StatusStrings.Get("WidgetMenuHeader") : groupLabel.ToUpperInvariant(),
                StatusStrings.Get(group == null ? "WidgetMenuClose" : "WidgetMenuBack"), group != null,
                group == MenuRegistry.LauncherId ? StatusStrings.Get("WidgetMenuClose") : null);
            _g.AddCustomControl.Invoke(null, new[] { _dialog });
            _dialogOpenedAt = Environment.TickCount64;
            _m.ShowCentered(_dialog, _m.ScreenWidth(), _m.ScreenHeight(), instant);
        }

        static void CloseDialog()
        {
            if (_dialog == null) return;
            object dialog = _dialog;
            _dialog = null;
            _m.Hide(dialog);
            _g.RemoveCustomControl.Invoke(null, new[] { dialog });
        }

        // The launcher's own entry: the game's own message dialog with the version, shown above the Game Menu. Its Ok button closes it
        // and leaves the Game Menu as it was. The status widget is still opened from the status line.
        static void OpenStatusFromMenu()
        {
            try
            {
                Assembly loader = typeof(StatusWidget).Assembly;
                string version = loader.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? loader.GetName().Version?.ToString() ?? "unknown";
                int plus = version.IndexOf('+');
                if (plus > 0) version = version.Substring(0, plus);
                // the same list, in the same order, that GameState.ModManifest stamps into saved games
                List<ModStatusSnapshot> mods = ModStatus.Registry.Snapshot();
                int shown = _m.AboutModLines(mods.Count, _m.ScreenHeight());
                var allLines = new System.Text.StringBuilder();
                var lines = new System.Text.StringBuilder();
                for (int i = 0; i < mods.Count; i++)
                {
                    ModStatusSnapshot mod = mods[i];
                    var line = new System.Text.StringBuilder();
                    line.Append(i + 1).Append(". ").Append(mod.Name).Append("  ").Append(mod.Version ?? "?");
                    if (mod.LoadError != null) line.Append("  ").Append(StatusStrings.Get("WidgetFailedToLoad", ("Problem", mod.LoadError)));
                    if (i > 0) allLines.Append('\n');
                    allLines.Append(line);
                    if (i >= shown) continue;
                    if (i > 0) lines.Append('\n');
                    lines.Append(line);
                }
                _aboutCopyText = StatusStrings.Get("WidgetAbout", ("Version", version), ("Loaded", mods.Count), ("Mods", allLines.ToString()));
                if (shown < mods.Count) lines.Append('\n').Append(StatusStrings.Get("WidgetMoreMods", ("Count", mods.Count - shown)).Trim());
                string text = StatusStrings.Get("WidgetAbout", ("Version", version), ("Loaded", mods.Count), ("Mods", lines.ToString()));
                _m.ShowAbout(StatusStrings.Get("WidgetMenuCurrentMods").ToUpperInvariant(), text, _m.ScreenWidth(), _m.ScreenHeight(), Math.Min(shown, mods.Count), nameof(OnAboutClose),
                    _aboutCopyText == null ? null : StatusStrings.Get("WidgetMenuCopy"), nameof(OnAboutCopy));
            }
            catch (Exception ex)
            {
                _log("ERROR mods menu: could not show the launcher dialog: " + ex);
            }
        }

        // The Game data dialog: every mod (XML-only ones included) that built the running game's data, with the version each had when the game was
        // created, from the list Positronic Matrix stored in the galaxy. Ok goes back to the launcher dialog.
        static void OpenGameData()
        {
            try
            {
                string stored = GameState.CreatedWith(out bool gameReady);
                string text;
                int shownLines = 1;
                _aboutCopyText = null;
                if (!gameReady)
                {
                    text = StatusStrings.Get("WidgetCreatedWithNoGame");
                }
                else if (string.IsNullOrEmpty(stored))
                {
                    text = StatusStrings.Get("WidgetCreatedWithNone");
                }
                else
                {
                    List<string> rows = new List<string>();
                    foreach (string line in stored.Split('\n'))
                    {
                        // installed|folder|name|version|code-or-data
                        string[] part = line.Split('|');
                        if (part.Length != 5 || part[0] != "installed")
                        {
                            _log("ERROR mods menu: the game's created-with list has a line that is not 'installed|folder|name|version|kind': " + line);
                            continue;
                        }
                        rows.Add(rows.Count + 1 + ". " + part[2] + "  " + part[3]);
                    }
                    shownLines = _m.AboutModLines(rows.Count, _m.ScreenHeight());
                    var lines = new System.Text.StringBuilder();
                    for (int i = 0; i < Math.Min(shownLines, rows.Count); i++)
                    {
                        if (i > 0) lines.Append('\n');
                        lines.Append(rows[i]);
                    }
                    if (shownLines < rows.Count) lines.Append('\n').Append(StatusStrings.Get("WidgetMoreMods", ("Count", rows.Count - shownLines)).Trim());
                    text = StatusStrings.Get("WidgetCreatedWith", ("Count", rows.Count), ("Mods", lines.ToString()));
                    _aboutCopyText = StatusStrings.Get("WidgetCreatedWith", ("Count", rows.Count), ("Mods", string.Join("\n", rows)));
                    shownLines = Math.Min(shownLines, rows.Count);
                }
                _m.ShowAbout(StatusStrings.Get("WidgetMenuStartingMods").ToUpperInvariant(), text, _m.ScreenWidth(), _m.ScreenHeight(), shownLines, nameof(OnAboutClose),
                    _aboutCopyText == null ? null : StatusStrings.Get("WidgetMenuCopy"), nameof(OnAboutCopy));
            }
            catch (Exception ex)
            {
                _log("ERROR mods menu: could not show the game data dialog: " + ex);
            }
        }

        // Back closes the list and shows the launcher's own dialog (Starting Mods / Current Mods) again, at once and without the fade-in, so
        // the screen does not flash; the click guard stops the same click from pressing a button of the dialog that appears.
        static void OnAboutClose(object sender, object args)
        {
            try
            {
                _m?.HideAbout();
                OpenDialog(MenuRegistry.LauncherId, LauncherLabel, instant: true);
            }
            catch (Exception ex)
            {
                _log("ERROR mods menu: could not close the launcher dialog: " + ex);
            }
        }

        // The Copy button: the list goes on the clipboard and the dialog stays up (the dialog's own buttons are the ones it accepts clicks on).
        static void OnAboutCopy(object sender, object args)
        {
            try
            {
                CopyAboutText();
            }
            catch (Exception ex)
            {
                _log("ERROR mods menu: could not copy the dialog text: " + ex);
            }
        }

        // Presses the Game Menu's own Return to Game button, which hides the menu and resumes the game.
        static void ReturnToGame()
        {
            try
            {
                _m.ReturnToGame(_g.GameMenuPanel.GetStatic());
            }
            catch (Exception ex)
            {
                _log("ERROR mods menu: could not close the Game Menu: " + ex);
            }
        }

        // The extra game members the menu needs, resolved once.
        sealed class MenuGame
        {
            const BindingFlags Inst = BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy;
            const BindingFlags Stat = BindingFlags.Public | BindingFlags.Static;

            public Slot SeedLabel;
            public MethodInfo AddControl;
            public float SmallGap;

            // room under the last row, which the game's own layout has no spare of once a row is added
            public float BottomPadding => Scaled(10f);

            Game _game;
            Type _dialogType;
            MethodInfo _setupButton, _showCentered, _setFeatureDefaults, _scaled, _dialogInitialize;
            Slot _headerText, _closeInHeader, _renderedBorder, _overlay, _modal, _backColor, _headerHeight, _padLeft, _padRight, _padTop;
            Slot _margin, _screenWidth, _screenHeight, _opacity, _targetOpacity, _opacitySpeed, _visible, _closeHandler;
            object _backColorValue;
            Type _clickType;
            MethodInfo _showMessage, _hideMessage;
            ConstructorInfo _buttonData;
            Slot _messageDialog, _controls;
            Slot _btnOpacity, _btnTargetOpacity;
            object _copiedLabel;
            bool _copyOverlayUp;

            public static MenuGame Bind(Game g)
            {
                var m = new MenuGame { _game = g };
                Assembly ui = Assembly.Load("DistantWorlds.UI");
                Assembly types = Assembly.Load("DistantWorlds.Types");
                Type helper = types.GetType("DistantWorlds.Types.UserInterfaceHelper", throwOnError: true);
                Type colors = types.GetType("DistantWorlds.Types.ColorHelper", throwOnError: true);
                Type control = g.Button.BaseType;
                while (control != null && control.Name != "DWControl") control = control.BaseType;
                if (control == null) throw new MissingMemberException("DWControl");

                m._dialogType = ui.GetType("DistantWorlds.UI.Dialog", throwOnError: true);
                Type panelType = g.GameMenuPanel.Type;
                m.SeedLabel = Slot.Find(panelType, "GalaxyRandomSeedLabel", Inst);
                m.AddControl = control.GetMethod("AddControl", Inst) ?? throw new MissingMethodException("DWControl.AddControl");
                m.SmallGap = Slot.Find(helper, "SmallGap", Stat).Get<float>(null);
                m._scaled = helper.GetMethod("CalculateScaledValue", new[] { typeof(float) }) ?? throw new MissingMethodException("CalculateScaledValue(float)");
                m._backColorValue = Slot.Find(colors, "BackColorLightTransparent", Stat).GetStatic();

                // SetupButton(DWButton, name, size, position, text, image, gameTask, click, hoverStart, hoverEnd, addToUiController) -> DWButton
                foreach (MethodInfo mi in control.GetMethods(Stat))
                {
                    ParameterInfo[] ps = mi.GetParameters();
                    if (mi.Name == "SetupButton" && ps.Length == 11 && ps[0].ParameterType == g.Button && ps[10].ParameterType == typeof(bool))
                    {
                        m._setupButton = mi;
                        break;
                    }
                }
                if (m._setupButton == null) throw new MissingMethodException("DWControl.SetupButton(DWButton, ... 11 parameters)");
                m._clickType = g.ClickEvent.Type;

                Type d = m._dialogType;
                m._headerText = Slot.Find(d, "HeaderText", Inst);
                m._closeInHeader = Slot.Find(d, "AddCloseButtonToHeader", Inst);
                m._renderedBorder = Slot.Find(d, "UseRenderedBorder", Inst);
                m._overlay = Slot.Find(d, "UseOverlay", Inst);
                m._modal = Slot.Find(d, "IsModal", Inst);
                m._backColor = Slot.Find(d, "BackColor", Inst);
                m._headerHeight = Slot.Find(d, "HeaderHeight", Inst);
                m._padLeft = Slot.Find(d, "ContentPaddingLeft", Inst);
                m._padRight = Slot.Find(d, "ContentPaddingRight", Inst);
                m._padTop = Slot.Find(d, "ContentPaddingTop", Inst);
                m._margin = Slot.Find(d, "Margin", Inst);
                m._opacity = Slot.Find(d, "Opacity", Inst);
                m._targetOpacity = Slot.Find(d, "TargetOpacity", Inst);
                m._opacitySpeed = Slot.Find(d, "OpacityTransitionSpeed", Inst);
                // Dialog hides DWControl.Visible with its own, which adds and removes the modal layer (the dimmed, click-blocking state);
                // setting the base one on close would leave the screen grayed out
                m._visible = Slot.Find(d, "Visible", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                m._closeHandler = Slot.Find(d, "_CloseButtonClickHandler", BindingFlags.NonPublic | BindingFlags.Instance);
                m._setFeatureDefaults = d.GetMethod("SetFeatureDefaults", Inst) ?? throw new MissingMethodException("SetFeatureDefaults");
                m._showCentered = d.GetMethod("ShowCentered", Inst) ?? throw new MissingMethodException("Dialog.ShowCentered");
                m._dialogInitialize = RequireMethod(d, "Initialize", 3);

                Type controller = g.Controller;
                m._messageDialog = Slot.Find(controller, "MessageDialog", Stat);
                m._controls = Slot.Find(g.Button, "Controls", Inst);
                m._btnOpacity = Slot.Find(g.Button, "Opacity", Inst);
                m._btnTargetOpacity = Slot.Find(g.Button, "TargetOpacity", Inst);
                m._hideMessage = controller.GetMethod("HideMessageDialog", Stat, null, Type.EmptyTypes, null) ?? throw new MissingMethodException("HideMessageDialog");
                foreach (MethodInfo mi in controller.GetMethods(Stat))
                {
                    ParameterInfo[] ps = mi.GetParameters();
                    if (mi.Name == "ShowMessageDialogCentered" && ps.Length == 9 && ps[1].ParameterType == typeof(string) && ps[3].ParameterType == typeof(bool))
                    {
                        m._showMessage = mi;
                        break;
                    }
                }
                if (m._showMessage == null) throw new MissingMethodException("UserInterfaceController.ShowMessageDialogCentered(image, title, text, isModal, yes, no, w, h, size)");
                Type buttonData = ui.GetType("DistantWorlds.UI.DWButtonData", throwOnError: true);
                m._buttonData = buttonData.GetConstructor(new[] { typeof(string), typeof(string), m._clickType, typeof(object) }) ?? throw new MissingMethodException("DWButtonData(name, label, click, extra)");

                m._screenWidth = Slot.Find(g.Controller, "ScreenWidth", Stat);
                m._screenHeight = Slot.Find(g.Controller, "ScreenHeight", Stat);
                return m;
            }

            // the seed label is a DWLabel, not a DWButton, so its Text is looked up on its own type
            Slot _labelText;

            public Slot LabelText(object label) => _labelText ?? (_labelText = Slot.Find(label.GetType(), "Text", Inst));

            public int ScreenWidth() => _screenWidth.Get<int>(null);

            public int ScreenHeight() => _screenHeight.Get<int>(null);

            public float Scaled(float v) => (float)_scaled.Invoke(null, new object[] { v });

            Delegate Click() => Delegate.CreateDelegate(_clickType, typeof(StatusWidget).GetMethod(nameof(OnClick), BindingFlags.NonPublic | BindingFlags.Static));

            // a button in the game's own style (SetupButton), not yet added to anything
            public object NewButton(string name, string text)
            {
                Game g = _game;
                object b = Activator.CreateInstance(g.Button);
                object zero = g.Vec2(0f, 0f);
                b = _setupButton.Invoke(null, new object[] { b, name, zero, zero, text, null, null, Click(), null, null, false });
                g.Visible.Set(b, true);
                g.PostScene.Set(b, true);
                return b;
            }

            // A Settings-style dialog: header, one full-width button per entry (greyed out when disabled), then Close.
            public object BuildDialog(List<MenuEntrySnapshot> entries, string header, string closeText, bool isBack, string closeAllText = null)
            {
                Game g = _game;
                object d = Activator.CreateInstance(_dialogType);
                g.Name.Set(d, "DW2ML_ModsDialog");
                _renderedBorder.Set(d, true);
                _overlay.Set(d, true);
                _closeInHeader.Set(d, true);
                _headerText.Set(d, header);
                _modal.Set(d, true);
                _setFeatureDefaults.Invoke(d, null);
                _backColor.Set(d, _backColorValue);
                _dialogInitialize.Invoke(d, new object[] { g.FontNormalSize, g.FontLargeSize, null });
                // Initialize puts a dialog at layer 20000; this goes above the Game Menu (22000) and below the status dialog (23000)
                g.Layer.Set(d, 22500f);
                _closeHandler.Set(d, Click());

                float rowHeight = Scaled(40f);
                float gap = SmallGap;
                float margin = _margin.Get<float>(d);
                float padLeft = _padLeft.Get<float>(d);
                float width = Scaled(375f);
                float inner = width - (padLeft + _padRight.Get<float>(d) + margin * 2f);
                float x = padLeft + margin;
                float y = _headerHeight.Get<float>(d) + _padTop.Get<float>(d) + margin;

                object innerSize = g.Vec2(inner, rowHeight);
                for (int i = 0; i < entries.Count; i++)
                {
                    object b = NewButton(ModsItemPrefix + i, entries[i].Label);
                    g.SetSizeAndPosition.Invoke(b, new object[] { innerSize, g.Vec2(x, y) });
                    g.Enabled.Set(b, entries[i].Enabled);
                    AddControl.Invoke(d, new[] { b });
                    y += rowHeight + gap;
                }
                y += gap * 4f;
                object close = NewButton(isBack ? ModsBackName : ModsCloseName, closeText);
                g.SetSizeAndPosition.Invoke(close, new object[] { innerSize, g.Vec2(x, y) });
                AddControl.Invoke(d, new[] { close });
                y += rowHeight + gap;
                if (closeAllText != null)
                {
                    object closeAll = NewButton(ModsCloseAllName, closeAllText);
                    g.SetSizeAndPosition.Invoke(closeAll, new object[] { innerSize, g.Vec2(x, y) });
                    AddControl.Invoke(d, new[] { closeAll });
                    y += rowHeight + gap;
                }

                float height = y + _padTop.Get<float>(d) + margin * 2f + Scaled(10f);
                g.SetSizeAndPosition.Invoke(d, new object[] { g.Vec2(width, height), g.Vec2(0f, 0f) });
                return d;
            }

            public void ShowCentered(object dialog, int screenWidth, int screenHeight, bool instant = false)
            {
                object size = _game.Size.Get(dialog);
                _opacitySpeed.Set(dialog, 8f);
                _opacity.Set(dialog, instant ? 1f : 0f);
                _targetOpacity.Set(dialog, 1f);
                _showCentered.Invoke(dialog, new object[] { screenWidth, screenHeight, size });
            }

            // the About dialog is the base height plus a line per mod (a line of the game's normal text is about 24 units at 1080p)
            const float AboutBaseHeight = 250f;
            const float AboutLineHeight = 24f;

            // How many mod lines fit in the About dialog on this screen (the whole list when it fits, with a line spare for "+N more" when not).
            public int AboutModLines(int count, int screenHeight)
            {
                int fit = (int)((screenHeight * 0.9f / Scaled(1f) - AboutBaseHeight) / AboutLineHeight) - 1;
                return fit >= count ? count : Math.Max(fit, 1);
            }

            // A message dialog with an Ok button. The game draws it at layer 20000, under the Game Menu (22000), so it and its children
            // are raised for as long as it is up (HideMessageDialog puts the dialog itself back).
            // okHandler names the static method Ok runs; secondLabel/secondHandler add a second button (the message dialog's "no" button) when given.
            public void ShowAbout(string title, string text, int screenWidth, int screenHeight, int modLines, string okHandler, string secondLabel = null, string secondHandler = null)
            {
                Game g = _game;
                Delegate close = Delegate.CreateDelegate(_clickType, typeof(StatusWidget).GetMethod(okHandler, BindingFlags.NonPublic | BindingFlags.Static));
                object ok = _buttonData.Invoke(new object[] { "", StatusStrings.Get("WidgetMenuBack"), close, null });
                object second = null;
                if (secondLabel != null)
                {
                    Delegate click = Delegate.CreateDelegate(_clickType, typeof(StatusWidget).GetMethod(secondHandler, BindingFlags.NonPublic | BindingFlags.Static));
                    second = _buttonData.Invoke(new object[] { "", secondLabel, click, null });
                }
                object size = g.Vec2(Scaled(400f), Scaled(AboutBaseHeight + AboutLineHeight * modLines));
                _showMessage.Invoke(null, new object[] { null, title, text, true, ok, second, screenWidth, screenHeight, size });
                object dialog = _messageDialog.GetStatic();
                g.Layer.Set(dialog, 22600f);
                RaiseChildren(dialog, 22600f);
                _aboutCopiedAt = 0;
                _aboutShown = true;
                _copyOverlayUp = !string.IsNullOrEmpty(_aboutCopyText);
            }

            // Every frame while the launcher dialog is up: its yellow "Copied to clipboard" note (the Copy button is the dialog's own
            // second button). The note is taken away when the dialog closes.
            public void TickCopyOverlay()
            {
                if (!_copyOverlayUp) return;
                object dialog = _messageDialog.GetStatic();
                if (dialog == null || !_visible.Get<bool>(dialog))
                {
                    HideCopyOverlay();
                    return;
                }
                UpdateCopiedNote(ref _copiedLabel, CopiedLabelName, _aboutCopiedAt, 23003f);
            }

            // the game's brief-message look: Header font, bold, centered (UseBoldFont is a field of DWButton, the font size is set by Initialize)
            public void UseHeaderFont(object button)
            {
                Game g = _game;
                object header = Enum.Parse(g.Initialize.GetParameters()[0].ParameterType, "Header");
                g.Initialize.Invoke(button, new object[] { header, header, null });
                Slot.Find(g.Button, "UseBoldFont", Inst).Set(button, true);
                g.TextAlignment.Set(button, Enum.Parse(g.TextAlignment.Type, "Center"));
            }

            public void SetOpacity(object control, float alpha)
            {
                _btnOpacity.Set(control, alpha);
                _btnTargetOpacity.Set(control, alpha);
            }

            void HideCopyOverlay()
            {
                _copyOverlayUp = false;
                if (_copiedLabel != null) EnsureAbsent(_copiedLabel);
            }

            // Presses the Game Menu's own Return to Game button, which hides the menu and resumes the game the way the game does.
            public void ReturnToGame(object panel)
            {
                if (panel == null) return;
                object button = Slot.Find(panel.GetType(), "ReturnToGameButton", Inst).Get(panel);
                if (button != null && _game.ClickEvent.Get(button) is Delegate click) click.DynamicInvoke(button, null);
            }

            // whether the launcher's list dialog (the game's message dialog) is the one showing
            public bool AboutIsUp => _aboutShown && _messageDialog.GetStatic() is object d && _visible.Get<bool>(d);

            bool _aboutShown;

            public void HideAbout()
            {
                _aboutShown = false;
                HideCopyOverlay();
                _hideMessage.Invoke(null, null);
            }

            void RaiseChildren(object parent, float layer)
            {
                if (!(_controls.Get(parent) is System.Collections.IEnumerable children)) return;
                foreach (object c in new List<object>(Cast(children)))
                {
                    if (c == null) continue;
                    _game.Layer.Set(c, layer + 0.1f);
                    RaiseChildren(c, layer + 0.1f);
                }
            }

            static IEnumerable<object> Cast(System.Collections.IEnumerable e)
            {
                foreach (object o in e) yield return o;
            }

            public void Hide(object dialog) => _visible.Set(dialog, false);

            static MethodInfo RequireMethod(Type owner, string name, int parameterCount)
            {
                foreach (MethodInfo m in owner.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (m.Name == name && m.GetParameters().Length == parameterCount) return m;
                }
                throw new MissingMethodException(owner.Name + "." + name + "(" + parameterCount + " parameters) not found");
            }
        }
    }
}
