# Mod status widget (in-game)

When the game is started through the launcher, the loader draws one line of text in the lower left of the screen. It says how many injected code mods loaded and, in red, any problem it knows of. Click it and a dialog opens: the screen dims, and a short list above the line has one row per code mod, and clicking a row opens that mod's details in a flyout beside it.

```
[+] DW2 mods: 4 loaded
[+] /!\ 1 mod with a problem: DW2FreighterLogistics: FuelFirst failed to install
```

The loader claims only what it knows: the mods loaded (or one failed to: a missing DLL, or an exception from `Init`, shows in red on its own). It does not claim a mod is running or healthy. Anything more in a mod's block is what that mod chose to report (below); a block with nothing extra means the mod is not wired to the widget, which is fine.

The first time a mod reports an error (or fails to load), a red note also appears at the top of the screen, where the game shows its brief messages such as the distance ruler hint: `ERROR in DW2FreighterLogistics`, with `x3` after a mod that reported three new errors, and the mods separated by commas when several did. It holds for four seconds, fades, and a further new error while it is up adds to it and holds it again. The same error repeated does not raise it again; the line and the panel keep the details (`ErrorNoteTracker`).

Clicking a mod's details to copy them also acknowledges its problems: that mod is drawn as ok (its row reads "problem copied") until it reports a different error or warning, which brings the colour back (`Acknowledgements`).

Mods can also add entries to the Game Menu: [Mod Menu.md](<Mod Menu.md>).

## What the loader reports by itself

For every code mod in the manifest: its DLL name, the version and build time read from the DLL (the build time is the file's write time, so a stale build is visible), and whether the entry point ran. A DLL that is missing, a type or method that is not found, or an exception from `Init` is an error ("failed to load: ...").

## Reporting more from a mod

A mod has no compile-time reference to the loader (it must keep working when injected directly), so it reaches `DW2ModLauncher.Loader.ModStatus` by reflection. Copy this file into the mod, change the namespace, and call it. With no launcher every call is a no-op and `LauncherStatus.Present` is false, which is the cue to draw the mod's own line if it wants one.

```csharp
using System.Reflection;

namespace DW2FreighterLogistics;

// Reports to the mod launcher's shared in-game status widget (docs/Mod Status Line.md in DW2-Mod-Launcher), if it is there.
//
// A soft dependency: there is no compile-time reference to the loader. The loader's DW2ModLauncher.Loader.ModStatus is found by name
// among the loaded assemblies, and every call is a delegate created once. When the dll is injected directly (no launcher) Present is
// false, every call is a no-op, and the mod keeps drawing its own line (StatusLine.cs). When the launcher is there it draws one line
// and one panel for all code mods, so this mod draws nothing of its own.
//
// This file is the copy-paste snippet for other mods: change the namespace and nothing else.
static class LauncherStatus
{
    public static readonly bool Present;

    // the loader registers every mod under its dll's file name without the extension, which is the assembly name
    static readonly string id = typeof(LauncherStatus).Assembly.GetName().Name;
    static readonly Action<string, string, string, string> register;
    static readonly Action<string, int, string> setLevel;
    static readonly Action<string, string, string, int> detail;
    static readonly Action<string, string> error;
    static readonly Action<string, string> installed;
    static readonly Action<string, string> setLog;

    static LauncherStatus()
    {
        try
        {
            Type status = null;
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a.GetName().Name == "DW2ModLauncher.Loader")
                {
                    status = a.GetType("DW2ModLauncher.Loader.ModStatus");
                    break;
                }
            }
            if (status == null)
            {
                return;
            }
            register = Bind<Action<string, string, string, string>>(status, "Register");
            setLevel = Bind<Action<string, int, string>>(status, "SetLevel");
            detail = Bind<Action<string, string, string, int>>(status, "Detail");
            error = Bind<Action<string, string>>(status, "Error");
            installed = Bind<Action<string, string>>(status, "Installed");
            setLog = Bind<Action<string, string>>(status, "SetLog");
            Present = true;
        }
        catch (Exception)
        {
            // an older or odd loader: act as if it were not there
            Present = false;
        }
    }

    static T Bind<T>(Type type, string name) where T : Delegate
        => (T)Delegate.CreateDelegate(typeof(T), type.GetMethod(name, BindingFlags.Public | BindingFlags.Static) ?? throw new MissingMethodException(name));

    // name is shown in place of the assembly name; version and built are what the loader already read from the dll, so pass null to keep them
    public static void Register(string name, string version, string built) => register?.Invoke(id, name, version, built);

    // level: 0 ok, 1 info, 2 warn, 3 error
    public static void SetLevel(int level, string summary) => setLevel?.Invoke(id, level, summary);

    // a named line in the expanded panel; the same key again replaces it, empty text removes it
    public static void Detail(string key, string text, int level = 0) => detail?.Invoke(id, key, text, level);

    public static void Error(string text) => error?.Invoke(id, text);

    public static void Installed(string feature) => installed?.Invoke(id, feature);

    public static void SetLog(string path) => setLog?.Invoke(id, path);
}
```

| Call | Meaning |
| --- | --- |
| `Installed(feature)` | A feature that installed. Listed in the mod's block. |
| `Error(text)` | Something failed. First line only is kept (put the full text in the mod's own log); repeats are kept once. Turns the mod red. |
| `Detail(key, text, level)` | A named line in the panel. The same key again replaces it, empty text removes it. `level` 0 ok, 1 info, 2 warn, 3 error; warn and error also count toward the mod's colour. |
| `SetLevel(level, summary)` | The mod's own overall level, and one line shown under its name. |
| `SetLog(path)` | Where the mod's full log is; shown in the panel. |
| `Register(name, version, built)` | Optional. Overrides the name shown (the DLL name by default). |

A mod is identified by its assembly name, which is also what the loader registers it under (the DLL file name without `.dll`).

### Rules

- A status call never throws and never affects the mod or the game.
- The line is an index. `dw2modlauncher.log` and the mod's own log keep the full text.
- Do not draw a second line of your own when `LauncherStatus.Present`; the whole point is one line for all mods.
- Every log line that says "failed" or "fatal" becoming an `Error` (as DW2FreighterLogistics does) is a cheap way to make errors surface without each call site remembering to report them.
- There is deliberately no heartbeat: the loader does not ask mods to run extra code just to be counted.

## Using it

- Click the line to open the dialog. It lists one row per mod (name, version, build time, state), mods with problems first. Click a row to open that mod's details in a flyout to the right of the list, level with the row; click the row again to close the flyout, or another row to switch. Click anywhere else (the line, the header, the dimmed screen) to close the dialog. Nothing underneath can be clicked while it is open.
- The list height depends on the number of mods only. When they do not all fit above the line (small monitors), the list pages: `[More mods]` and `[Previous mods]` rows at the bottom turn pages and keep the dialog open.
- Click the flyout to copy to the clipboard (for a bug report): just the heading (name, version, file date) and the problems when the mod has any (load failure, `Error`, `Warn`, warning- and error-level `Detail`), otherwise all of the mod's details. Its first line reads `[Copied to clipboard]` for two seconds.
- The flyout is at most half the screen wide, wraps its text, and is pushed down if it would leave the top of the screen.
- The widget hides with the rest of the game's interface.
- `[+]` / `[-]` on the line shows whether the dialog is closed or open; `/!\` means at least one mod has an error.

## Language

The widget's and the Mods menu's own words (not what mods report) are translated. The game has no language setting of its own; a game is in French because a translation mod replaces its text. So by default the widget follows the enabled translation mod:

- A translation mod declares its language in its `dw2modlauncher.json`: `{ "language": "ru" }`, the name of a launcher language pack. The Localization Mod shortcut writes it when the language you type is the code or display name of a pack. The last enabled mod in load order that declares one wins; if none does, the widget is English.
- A declared language the launcher has no pack for leaves the widget English, and the launcher says so before launch.
- Settings has **In-game widget language**, two radio buttons: *Follow the translation mod* (the default) or *Use the launcher's language* (for a translation mod that declares nothing, or none at all).
- This covers the loader's own entries too (the red "Mod Launcher (loader)" row, mod load failures, font, text-file and XML-patch hook problems). Its log files stay English, and so does anything the game itself reports (exception messages); what a mod reports is in the mod's own language (next point).
- The words are the `Widget*` keys of `Languages/*.json`. Add them to a community pack like any other key; a missing key shows as its own name in the game. Keep the named placeholders (`{Mod}`, `{Count}`) of the English text; the order may change. The launcher writes the chosen language's keys into the loader manifest (`Strings`); the loader has English built in (`StatusStrings`) for use without the launcher, and a test keeps that equal to `en.json`.
- A mod's own status text (its `Detail`, `Installed` and `SetLevel` strings) is the mod's to translate. The language it should use arrives in its options JSON as `Language` (the language chosen here, see [DLL Injection.md](<DLL Injection.md>#the-language-option)); the loader does not translate what mods report.
- Non-Latin text needs a font the game can draw: the translation mod's `font` (see [xml-patching.md](xml-patching.md)), which the launcher passes as `--font`.

## How it is built

- `StatusRegistry` / `ModStatus` (loader, BCL only): the data. `StatusRegistry` is an ordinary class so it is unit tested with a fake clock; `ModStatus` is the shared instance with primitive-only methods that mods call by reflection.
- `StatusText` (loader): all the words, as pure functions, unit tested.
- `StatusWidget` (loader): the drawing. The loader is built on CI machines that do not have the game installed, so it cannot reference the game's assemblies. The widget therefore uses the game's own `DWButton` custom controls and `UserInterfaceController.Update` (hooked with Harmony) entirely by reflection. Every game member is resolved once in `Game.Bind`; anything missing throws there, is logged to `dw2modlauncher.log` as "status widget not installed", and leaves the mods and the game untouched. Colour is the only icon (there is no custom drawing), plus the `[+]` and `/!\` markers.
- The game clears its custom controls when the interface is rebuilt (scaling change, new game), so the per-frame hook adds the controls back whenever they are missing.

If a game update renames one of the members the widget uses, `dw2modlauncher.log` will say which, and the widget is the only thing lost.

## Design notes

- **Dialog, not a floating panel.** Opening it dims the screen with a full-screen layer, and both the layer and the controls take clicks, so nothing underneath is reachable.
- **Loader owns the line; mods only contribute data.** Mods never draw, so two mods never fight over a corner. The loader reports every mod it loads (loaded or not, and the exception text on a failed load) with no cooperation from the mod.
- **Soft dependency by reflection.** Mods must keep working when the launcher is not used, so the contract has no compile-time reference (see the snippet above).
- **One list, one flyout.** Details of every mod at once do not fit a screen, so the list is one row per mod and only the selected mod's details open, beside it. The list pages when the mods do not fit above the line.
