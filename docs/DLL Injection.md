# DLL-injection launch mechanism

DW2 loads third-party code mods via a native command-line flag:

```
--low-level-inject <dllPath>!<Namespace.Type.Method>
```

The game's `DWCommandLineArgs.LowLevelInjections`
is typed `IEnumerable<string>`, a `CommandLineParser` "sequence" option: **one** occurrence of
`--low-level-inject` carries several space-separated `dll!entryPoint` targets. A second
*occurrence* of the flag does not merge with the first, it replaces it. The game also invokes
each declared entry point with **zero arguments** - there is no way to hand a mod its settings
at injection time through this flag alone.

## A single fixed loader, not per-mod composition

Rather than composing every enabled mod's own `dll!entryPoint` into that one flag, the launcher
injects a single, fixed target: its own `DW2ModLauncher.Loader.dll` (shipped in a `Loader\`
subfolder next to the launcher's executable, never inside `GameRoot` or a Workshop folder).
`GameLauncher.BuildArguments` always emits exactly:

```
--low-level-inject "<path>\Loader\DW2ModLauncher.Loader.dll"!DW2ModLauncher.Loader.Entry.Init
```

`DW2ModLauncher.Loader.Entry.Init()` is the only thing the game ever calls directly. It then
loads every enabled mod **itself**, via reflection, from a manifest the launcher writes right
before launch (`GameLauncher.WriteLoaderManifest`, via `DW2ModLauncher.Core.Services.
LoaderManifestBuilder`) into `manifest.json`, next to the loader DLL. This sidesteps the "only one
`--low-level-inject` occurrence takes effect" limitation entirely - only one target is ever
declared - and, because the loader runs in-process before invoking anything, it can pass each mod
richer information than the game's fixed no-argument contract allows.

The loader project (`src/DW2ModLauncher.Loader`) intentionally has **no project reference to
Core or App**: it runs injected into the game process, so it stays minimal (BCL +
`System.Text.Json` only), matching how mods like `NoStarField`/`BetterMusicTransitions` keep
their own dependencies self-contained.

## Declaring and discovering injection DLLs

Nothing needs declaring: injection DLLs are **inferred**. `InjectionScanner` looks at every `*.dll`
below the mod's content folder (`ModInfo.ContentRoot`, falling back to `ModInfo.Folder`) and treats a
DLL as an injection DLL if it contains a **public static class named `Entry`** with a public static
`InitWithOptions(string)` or `Init()` method (see the convention below). The DLLs are read through
their metadata only - never loaded - so dependencies (Harmony, etc.) and native DLLs are skipped
automatically. The entry point becomes `<namespace>.Entry.Init`.

- Several DLLs in one mod are loaded in ordinal path order; across mods, in load order. Don't rely
  on ordering beyond that - ship one injection DLL per mod.
- This works identically for a local "managed" mod and a Steam Workshop mod, since the DLL is
  resolved in place.
- **`mod.json` is DW2's own file and is not read for injection.** Don't put a `launcher` block in it; any stale one
  is removed automatically whenever the launcher rewrites a `mod.json` (`ModJsonFile.Save`).

Manual override (rare): a `dw2modlauncher.json` next to the mod's `mod.json` replaces inference for that mod
(`LauncherMetaReader`):

```json
{
  "injection": {
    "dll": "MyMod.dll",
    "entryPoint": "MyMod.Bootstrap.Init"
  }
}
```

`dw2modlauncher.json` also takes `"versionBump": "none" | "minor" | "major"`: how far the publish dialog raises the version of an update (absent means patch; the dialog writes it, so the choice travels with the mod), and `"hooksCoordinatedWith": ["Other Mod"]` (mods whose patches of the same game code this one's author has already coordinated with; see [Code Hooks.md](<Code Hooks.md>)) and `"minLauncherVersion": "1.0.6"`: the oldest launcher the mod works with. A
launcher that is older marks the mod Caution in the list and details pane and lists it in the pre-launch
diagnostics (launching anyway is allowed). Only the numeric `major.minor.patch` is compared, so a `-dev` build counts
as its base version, and an unreadable value is ignored. Launchers from before this key existed ignore it silently, so
a mod that depends on it should also say so in its description.

## Dependencies (`dependencies` in `dw2modlauncher.json`)

A mod says what it needs from other mods in its `dw2modlauncher.json` (never in `mod.json`, which is the game's file). One entry per mod; name the other mod with `mod`, `workshopId` or both (an entry with neither is an error); the rest is optional (names are matched ignoring case):

```json
{
  "dependencies": [
    {
      "mod": "XL",
      "required": false,
      "minVersion": "1.36.0",
      "loadAfter": true
    }
  ]
}
```

- `mod`: the other mod, matched against its id, display name, folder name or token. Optional when `workshopId` is given.
- `workshopId`: the other mod's Workshop id (the `workshopId` in its `mod.json`, or the folder of a subscribed Workshop mod), as a number. Optional when `mod` is given. When both are present the id wins and the name is ignored (it is then only a label for people); an id no installed mod has is a missing mod, never matched by name. The launcher fills it in for you: when it scans a local mod whose entry names a mod that has a Workshop id, it writes `workshopId` into that local mod's `dw2modlauncher.json` beside the name (Workshop mods' files are never edited). The id survives renaming the other mod; use the name alone for a mod that has no Workshop id yet.
- `uid`: the other mod's identity (the `uid` in its `dw2modlauncher.json`). Optional; it wins over `workshopId` and `mod`, and is the only way to name a mod with no Workshop item. Keep both ids: the launcher writes the missing one beside the name when it scans a local mod (`DependencyIds`), never replaces an id that is there and never removes one, so a release on GitHub (which carries the dependencies as written) names the mod by uid and a Steam page by Workshop id. A player's own mods get their `uid` the first time the launcher sees them without one, not at their first publish (`OwnModUids`: a local mod whose `author` is the Author setting), so a dependency on another of the player's mods can carry its uid at once. A mod with no author, or by someone else, is never stamped.
- `required`: true lists a pre-launch warning when the mod is not installed or not enabled. False (default) means the entry applies only when the other mod is enabled.
- `minVersion`: the oldest version of the other mod that works, compared with the `version` in its `mod.json`. A mod that states no usable version cannot meet it, and that is reported (never guessed). A mod that is too old is warned about.
- `loadAfter` / `loadBefore`: order against the other mod, applied only when it is enabled. The launcher enforces them when you press Play: the enabled mods are put in an order that meets every rule (disturbing your order as little as it can), `mods.json` is rewritten to match, and the status line says so. Rules that contradict each other are reported and the order is left alone.
There is deliberately no "incompatible" field: no mod author can know for all time which other mods (or versions) clash with theirs. Code: `ModDependencies`, `ModLibrary.ApplyDependencyOrder`. Design notes: [plans/mod-dependencies.md](plans/mod-dependencies.md).

## Channels (`provides` / `receives` in `dw2modlauncher.json`)

A mod's DLL can be handed data by other mods, without naming them or being named by them. The DLL declares the channels it receives; any mod, at its own choice, provides files to a channel:

```json
{ "receives": ["coherent-research.profiles"] }
```
```json
{ "provides": [ { "channel": "coherent-research.profiles",
                  "files": { "extended component profiles.json": "profiles/extended component profiles.json" } } ] }
```

- A channel is a contract owned by the mod that receives on it: its name, its slot names (the keys of `files`) and each slot's format are that mod's to document. A provider maps a slot to wherever the file sits in its own folder.
- The launcher reads the provided files itself (never a folder path) and passes them to the receiving DLL in a separate argument of its entry point, not in the settings JSON:

```csharp
public static void InitWithOptions(string json, IReadOnlyDictionary<string, string> files)
// files["coherent-research.profiles/extended component profiles.json"] == "<the merged text>"
```

  The loader prefers this two-argument overload when the Entry class has it; the one-argument and `Init()` forms still work (a mod with only those that is handed files is reported before launch).
- **Merging, in load order.** Each enabled provider's file for a slot is merged into the result of the providers before it, so the first provider supplies the full set and a later mod adds to it or overrides parts of it (a new race, say) without replacing it. A slot whose name ends in `.json` is merged as a JSON merge patch (RFC 7396): objects merge key by key, a later value replaces an earlier one (arrays included), and `null` removes a key. Comments and trailing commas are allowed in provided JSON; the merged text has none. Any other slot's file is replaced as a whole by the later provider. If providers give different top-level `version` values for a slot it is reported before launch (the merged data takes the later one), so a format change is never merged silently. The launcher's log names, per slot, the mods that supplied it.
- A path that is absolute, leaves the mod's folder (`..`), is a link, is missing, is larger than 1 MB or is not UTF-8 text is reported before launch and left out; so is a `.json` slot that does not parse. With no provider enabled the DLL simply receives no keys and decides for itself what to do.
- This narrows what the DLL is told; it is not a sandbox, since a code mod runs with the user's rights.

### Live channels (data that changes while the game runs)

File channels are read once, at launch. Data that changes in play (which colonies are an empire's hubs, say) travels on a *live channel*: a name and a delegate, held by the loader in `DW2ModLauncher.Loader.LiveChannels`.

- The mod that has the data **provides** a delegate under the channel's name, at start-up: `LiveChannels.Provide(providerName, channel, version, handler)`. The mod that wants it **gets** the delegate by name when it needs it, `LiveChannels.Get(consumerName, channel, version, expectedType)`, and calls it. The consumer never names the provider and the provider never names the consumer.
- As with file channels, the channel is a contract owned by the mod that consumes it: it documents the channel's name and the delegate's type. Build the type from BCL types only (`Func<short, IReadOnlyCollection<int>>`): every mod compiles its own copy of its own types, which are different types to the other mods.
- **Versions.** Provider and consumer each state the contract version (an integer the consumer's owner bumps when the delegate's meaning changes) and the consumer states the delegate type it expects. If the provider's version or delegate type differs, `Get` gives `null` and the loader reports the mismatch once, naming both mods, in the log and as a warning on the status line; so "the provider is the wrong version" is never mistaken for "nobody provides it". Delegate types built from BCL types compare equal across mods, which is why they are required above.
- **Ask when you need it, never once at start-up.** Mods load one after another in load order, so a provider may not have registered yet when a consumer starts. `Get` gives `null` when nobody provides the channel, and that is what the consumer reports (its status line) if it still has none when it needs one.
- One provider per channel, and the last one wins, as everywhere in the mod order: a mod that provides a channel after another takes it over, so a mod placed later can replace what an earlier one offers. The loader log says each time: `live channel 'x' v1: provided by B, superseding A v1 (the later mod wins)`. The same mod providing again just replaces its own handler, and is handed nothing back (`null`), so the handler it replaced is gone. A mod that has several answers for one channel (a requester that answers "what is this?" for ships and, in another file, for facilities) must therefore provide once and keep its own list of answers behind that one handler; `TreasuryBudget.ProvideTask` in DW2-XL does so.
- **Who provides it.** `LiveChannels.ProviderOf(channel)` gives the name the channel's provider registered under, or `null` when nobody provides it. It lets a consumer tell "not installed" (`null`: fall back, and say so) from "installed, but a different contract version" (a provider exists and `Get` gives `null`: answer no, never fall back to the game's rule). Mods reach it by reflection too (`LiveChannel.ProviderOf` in `dll/Shared/LiveChannel.cs`).
- **Both directions.** A channel may be asked of a service (a budget: "may I spend this?") and the service may ask the same mods back on channels of its own ("what is this suggestion?"). The second kind is a channel several mods provide, each wrapping the handler it replaced (see below), so the answer comes from the last mod loaded that knows the thing and falls through to the earlier ones. A mod that supplies such answers and one that serves them should declare `loadAfter` on each other as needed in `dw2modlauncher.json` (an optional dependency: `required: false` applies only when the other mod is enabled), because the later mod is the one that wins.
- **Build on what you replace.** `Provide` hands back the handler it superseded (`null` if there was none), so a later mod can call the earlier mod's handler from its own, change the answer, and publish the result as the official one: `Func<short, IReadOnlyCollection<int>> previous = null; previous = Provide(channel, new Func<short, IReadOnlyCollection<int>>(id => Adjust(previous(id))));`. It is the mod that registers last that answers every consumer; the earlier mod's data is still there through `previous`. A mod that only wants to replace simply ignores the return value.
- Mods reach `LiveChannels` by reflection (it is a static class with BCL-only signatures), as they reach `ModStatus`; the DW2-XL code mods do it in `dll/Shared/LiveChannel.cs`. Nothing is declared in `dw2modlauncher.json`; the channels a mod provides and consumes (with their versions) can be declared in its `dw2modlauncher.hooks.json` so the launcher can compare them before launch, and the channels actually seen are in `hooks-observed.json` ([plans/hook-manifest.md](plans/hook-manifest.md)).

### Game state (is there a real game yet?)

The game loads its data and builds galaxies for more than the game itself: the menu's background, the new-game wizard's preview. A mod that checks the game's data against its own expectations, and says so when they differ, would be judging data that is about to be replaced. `DW2ModLauncher.Loader.GameState` says when a real game exists.

- `GameState.Generation` is 0 until a real game starts, then goes up by one at each start: `DWGame.StartGameNewGenerate` (a new game, after the game has loaded its data for it, before its galaxy is generated) and `DWGame.LoadGame` (a saved game, before the save is read and its post-load fixes run). The menu's and the wizard's galaxies go through neither. `GameState.Ready` is `Generation > 0`.
- Warn about the game's data only when `Ready`. Keep the `Generation` with anything cached from the game's data and build it again when it changes (the game builds its definition lists anew at every data load).
- Mods reach it by reflection, as they reach `LiveChannels` (a static class with BCL-only signatures); the DW2-XL code mods do it in `dll/Shared/RealGame.cs`, with `ModHost.DataWarn` on top. A loader without `GameState` is an old launcher: the mod says so once and, having no information, does not warn about data.
- `GameState.GameReady` (`event Action<object>`) is raised once per real game, when its galaxy is complete, with the game's `Galaxy` as the argument. It comes from a postfix on `DWGame.StartGameExisting`, where a new game (after generation) and a saved game (after the save is read and its post-load fixes) both end, and which nothing else calls. A mod that keeps data in the galaxy (Positronic Matrix's `GlobalVariables`) reads or writes it here, so it needs no hook of its own and no ordering guess: it is handed the galaxy at the moment the galaxy holds the save's data. `Generation` already has the new game's value when the event is raised. Subscribe while the mod loads (a handler added later is not told about a game already running); handlers run on the thread that started the game, inside its start-up, so keep them short. Each handler is called on its own: one that throws is reported on the status line and in the log, and the others still run. Mods subscribe by reflection (`EventInfo.AddEventHandler` with an `Action<object>`); the DW2-XL code mods do it in `dll/Shared/RealGame.cs` (`RealGame.GameReady`).
- `GameState.ModManifest` is the code mods this session loaded as plain text, in load order: first `loader|<version>`, then one `n|id|version|built|ok` line per mod (`failed` when the loader could not run it). Positronic Matrix stamps it into each real game's galaxy from `GameReady`, so a save says which mods, versions and order were running. The text ends with `GameState.InstalledManifest`: one `installed|folder|name|version|code` (or `data`) line per enabled mod, code or not, built from the manifest's `InstalledMods` (the launcher fills it from each mod's `mod.json` version; `unknown` when none). `GameState.StartedNew` (true for a new game, false for a loaded save; valid from `GameReady` on) lets a mod tell the two apart: Positronic Matrix stamps `InstalledManifest` once, at creation, as the game's "created with" list, because a game's XML is baked in then and never reloaded.
- `GameState.GameSaving` (`event Action<object>`) is raised just before the game saves, a manual save and an autosave alike, with the game's `Galaxy` as the argument. It comes from a prefix on `DWGame.BeginSaveGame` (one overload, `string filePath`), which runs on the game's thread before the game pauses, waits for its own tasks and starts writing the file on a background task, so whatever a handler stores in the galaxy (Positronic Matrix's `saved-data.set`, say) is in the file. The game's tasks may still be running, so a handler reads its own state under its own lock; the save waits for the handlers, so each should take milliseconds and write only what changed. Handlers are called one after another, each on its own (one that throws is reported on the status line and in the log, and the others still run), and only a real game raises it (the menu and the wizard's preview never save). It is an event, not a live channel, because a channel has one handler (the last mod wins) and every mod that keeps something in the save needs its own call. A mod keeps the state itself and writes it here; after a load it reads it back in its `GameReady` handler. The DW2-XL code mods reach it as `RealGame.SubscribeSaving` in `dll/Shared/RealGame.cs`; a loader without it (older than launcher 1.0.54) is an old launcher: the mod says so and its memory is not kept in the save. If `BeginSaveGame` cannot be found (a game update) the loader says so on the status line and in its log.
- The loader holds the running game's galaxy weakly, for the Game data dialog, and forgets it when the game goes back to the menu (a postfix on `ClearGalaxy`, once per return), so a finished game is not kept in memory by the loader.
- If the game's `StartGameNewGenerate`, `LoadGame`, `StartGameExisting` or `ClearGalaxy` cannot be found (a game update) the loader says so on the status line and in its log.

### Is a mod loaded? (`LoadedMods`)

`DW2ModLauncher.Loader.LoadedMods` answers whether a given mod is in this game session, for any mod, whether or not it provides a channel.

- `IsLoaded(name)`: an enabled mod has this display name (the launcher's name for it, case ignored).
- `IsLoadedByUid(uid)`: an enabled mod has this `uid` (`dw2modlauncher.json`); any usual UUID spelling is accepted.
- `IsLoadedByWorkshopId(id)`: an enabled mod has this Steam Workshop id (digits only; from `mod.json`'s `workshopId`, or the Workshop folder).
- `Names()` and `Uids()` list the enabled mods, in load order.
- **Loaded means enabled for this launch**, code or data only, taken from the manifest's `InstalledMods`. The list is complete before the first mod's entry point runs, so the answer does not depend on load order. Whether a code mod then started cleanly is its own status line's business.
- A blank name, a uid that is not a UUID or a Workshop id that is not digits throws `ArgumentException`, never answers "no": a typo must not read as "not installed".
- Static class, BCL-only signatures, reached by reflection like `LiveChannels`.

`dll` is relative to the mod's content folder; `entryPoint` is the `Namespace.Type.Method` the loader
invokes. `LoaderManifestBuilder.Build` gathers every enabled mod's targets, in load order,
de-duplicated by `dll!entryPoint`, into a `DW2ModLauncher.Core.Models.LoaderManifest`.

## Preparing a launch without a window (`--prepare-launch`)

A tool that starts the game itself (the dev-only test MCP server's `game_launch`) must still get the launcher's loading: the game takes one `--low-level-inject`, and a second imitation of the loader would miss the file channels, settings, translations and patches. So the launcher exe has a helper mode that does the pre-launch work and starts nothing:

```
DW2ModLauncher.exe --prepare-launch --game-root <game folder> --out <empty folder> [--extra-mod <mod folder>]...
```

It reads the launcher's settings (Workshop folder, language, per-mod settings) and that game folder's `mods.json`, applies the dependency order to this launch only (`mods.json` is never written), builds the manifest the way Play does, and writes `launch.json` into `--out`: the game's `Arguments`, the `Mods` in load order, the merged `Channels`, `Problems` (what Play would ask about) and an `Error` when nothing could be prepared (exit code 1). The Loader DLL is copied into `--out\Loader` beside `manifest.json`, so the launcher's own Loader folder and `hooks-observed.json` are untouched and a game started from the copy never locks the launcher's build. Each `--extra-mod` folder (it needs a `mod.json`) loads first whether or not `mods.json` lists it, for a dev-only mod that must never be enabled for play. Code: `LaunchPreparation`.

## `InitWithOptions(string)` / `Init()` convention

For each manifest entry, in order, `DW2ModLauncher.Loader.Entry` resolves the declared type and:

1. Looks for `public static void InitWithOptions(string json, IReadOnlyDictionary<string, string> files)` first (the settings plus the data other mods supply on the channels it receives, see "Channels" above). Otherwise looks for `public static void InitWithOptions(string json)`. If present, calls it with
   the mod's settings as a raw JSON string (see "Settings schema" below), or `"{}"` if the mod
   has no stored settings. The JSON also always carries a reserved `"Language"` key, whether or not the mod has a schema (below).
2. Otherwise falls back to calling the declared method (typically `Init()`) with no arguments -
   this is why existing mods that only implement `Init()` (e.g. `NoStarField`) keep working
   unmodified.

One mod failing to load (missing DLL, exception during `Init`, etc.) is logged to `dw2modlauncher.log` (in the game's `data/Logs/`, next to `SessionLog.txt`)
next to the manifest and does not stop the rest from loading - see `Entry.LoadOne`. The same outcome is
recorded in the loader's status registry and shown by the in-game status line (red when a mod failed
to load), which mods can add to; see [Mod Status Line.md](Mod%20Status%20Line.md).

### The `Language` option

At launch the launcher adds `"Language": "<code>"` (`en`, `ja`, `ru`, the code of a launcher language pack) to the options JSON of every code mod. It is the **in-game language**, the same value the in-game widget uses (`WidgetLanguage.Choose`): the language the enabled translation mod declares, or the launcher's own language when Settings > *In-game widget language* is set to that; English when neither applies. It is not the language of the settings dialog, which always follows the launcher.

A mod that wants to speak it reads the key and translates the text it shows in the game (its status-widget lines, for instance); a mod that does not care ignores it. The key is reserved: a schema field of the same name is overridden. The mod's settings values on disk never contain it.

### The `ModOutputDirectory` option

When the launcher's Log Folder setting (Settings, "Log Folder": where the game and its code mods write their logs) is set, the launcher adds `"ModOutputDirectory": "<path>"` to the options JSON of every code mod: the folder as the game sees it (`Z:\...` under Proton). It is the one place all code mods write their output, so moving it means changing one setting, not one per mod. A mod's own output-folder setting, when the player has set one, still overrides it, and a blank Log Folder sends nothing (the mod uses its own default, normally the game's `data/Logs`). The key is reserved like `Language` and never stored. The DW2-XL code mods read it in `ModHost.Start` (`dll/Shared/ModHost.cs`) and keep a folder per game under it, `Games/<Empire> - <Race> - <id>/` (DW2-XL `docs/plans/game-logs.md`). A test launch through `--prepare-launch` sends none, so a test copy keeps its own output settings.

### The `TranslationFiles` option

Beside `Language` the launcher adds `"TranslationFiles": ["<path>", ...]` when enabled [translation packs](Localization.md#translation-packs) supply `translations/<language code>/<this mod>/status.json` for the in-game language: the full paths, as the game sees them (`Z:\...` under Proton), in the order they apply. A mod that translates its own in-game text reads each file after its own `status.<code>.json`, so a later file wins key by key, and the format is the mod's own (the launcher never reads the text). The key is absent when no pack supplies a file. It is reserved like `Language`, never stored, and a mod that does not know it ignores it.

## Settings schema

A mod may optionally ship `settings.schema.json` next to its `mod.json`, describing the shape of
its own settings (read by `DW2ModLauncher.Core.Services.ModSettingsSchemaReader`):

```json
{
  "fields": [
    {"key": "SpeedPenaltyPercent", "type": "int", "label": "Nebula speed penalty (%)", "description": "Speed lost inside a nebula.", "min": 0, "max": 80, "default": 22},
    {"key": "Mode", "type": "enum", "label": "Mode", "options": ["a", "b"], "default": "a"},
    {"key": "LogSamples", "type": "bool", "label": "Log samples", "description": "Developer logging.", "default": false, "hidden": true},
    {"key": "OutputDirectory", "type": "folder", "label": "Output folder", "description": "Blank: the game's current working folder.", "default": "", "hidden": true}
  ]
}
```

Every root key whose value is an array of fields is a **group**, shown in the editor as its own block (the key is the
heading, and each group has its own two-column grid, so groups never share a row). Groups appear in file order. `fields`
is just the conventional name for the first group and is shown without a heading; other root keys such as `$schema` are
ignored, and a field `key` that already appeared in an earlier group is skipped:

```json
{
  "fields": [ {"key": "Enabled", "type": "bool", "default": true} ],
  "Speed penalties": [ {"key": "NebulaPercent", "type": "int", "min": 0, "max": 80, "default": 22} ],
  "Developer": [ {"key": "LogSamples", "type": "bool", "default": false, "hidden": true} ]
}
```

A group can carry a **description**: a root `_groups` object (underscore, so it sorts first and never clashes with a group of your own named "groups") maps a group's name to text shown under its heading while the group is
expanded. Use it to explain what a feature is when its fields are only switches like "Enable for Player" (the field `description`
then only has to say what that one switch changes). The names are matched ignoring case; a value that is not a string is an error.

```json
{
  "Staging": [ {"key": "StagingPlayer", "type": "bool", "label": "Enable for Player", "default": true} ],
  "_groups": { "Staging": "Each invasion fleet has troops waiting near its home base, so it can fill up the moment it is ordered out." }
}
```

A bool setting can be a **master switch** for other settings, in any groups: a root `_enables` object maps the switch's key to the keys it enables. While the switch is off, those rows are drawn disabled (dark) and keep their values, so no tooltip has to say "only applies when X is on". Switches layer: list a sub-switch under the master and its own settings under it, and a setting is available only when every switch above it is on. A key that is not a setting of the schema, an enabler that is not a `bool`, a switch listing itself and a loop of switches are errors when the dialog opens. The launcher only draws the dependency; the mod still decides what an off switch means for the values it reads.

An `enum` can be a switch too, one block of settings per option: its entry is an object of option to keys, and a setting is available only while the enum is set to an option it is listed under (under several options, any of them counts). A setting listed under no option of that enum is not affected by it, and an enum and a bool can both gate the same setting (all must be satisfied). An option the enum does not have, an array where an enum needs an object (or the reverse) and the same errors as for a bool switch are reported when the dialog opens.

```json
{
  "_enables": { "RefreshMode": { "Galaxy": ["GalaxyInterval"], "Overlays": ["OverlayInterval", "OverlayFade"], "Both": ["GalaxyInterval", "OverlayInterval", "OverlayFade"] } }
}
```

```json
{
  "Staging": [ {"key": "Staging", "type": "bool", "default": true}, {"key": "StagingPlayer", "type": "bool", "default": true}, {"key": "StagingRatio", "type": "float", "default": 1.5} ],
  "_enables": { "Staging": ["StagingPlayer", "StagingRatio"], "StagingPlayer": ["StagingRatio"] }
}
```

A setting can have a **preview image** shown in its tooltip while the pointer is over its row, so a player sees what a value does before choosing it. A root `_previews` object maps a setting's key to an image file name; the launcher looks only in the mod's `_previews` folder for it (no paths), PNG, JPG or WebP, about 3 MB or less (not enforced); they show at most 960x640 with the aspect kept and are never scaled up, so draw them at that size, in 16:9 or 3:2. One image is the normal case: draw the comparison into it (a diagonal split, off on the left and on on the right, say), and it serves a checkbox, a number or a drop-down alike; the launcher adds no overlay. For an `enum` the value can instead be an object of option to image, shown for the selected option and, in the open drop-down, for the entry under the pointer; an option with no entry shows no image. An `enum` with previews, at most 4 options and none longer than 24 characters is drawn as a row of **radio buttons** (a full-width block of its own, each button showing its option's image on hover) instead of a drop-down. The setting's description sits under the image. A key that is not a setting, an option the setting does not have, a map on a setting that is not an enum, a name that is a path, and an extension that is not an image are errors when the dialog opens. An image that is missing or unreadable is logged and the tooltip says so in place of the picture.

```json
{
  "Fuel": [ {"key": "FuelFirst", "type": "bool", "default": true}, {"key": "Density", "type": "enum", "options": ["Sparse", "Dense"], "default": "Sparse"} ],
  "_previews": { "FuelFirst": "fuel-first.png", "Density": { "Sparse": "sparse.png", "Dense": "dense.png" } }
}
```

A group can be drawn as a **ladder matrix** instead of the two-column list: a root `_layouts` object maps a group's name to `{ "kind": "ladder", "none": "<option>", "short": { "<option>": "<heading>" } }`. By default every field of the group is a row. `"rows": ["<key>", ...]` names the rows instead, and the group's other fields (a switch, a threshold) are drawn as ordinary fields above or below the matrix, by their place in the file (a launcher older than 1.1.23 rejects a ladder group holding anything but rows). Every row must be an `enum`; the columns are the longest option list, and a field may offer fewer of them (same order, none reordered or added): its missing cells are blocked out and cannot be clicked (non-aggression has no "Never", say), and `none` names the option that selects nothing. Each field becomes a row and each option a column, drawn in the order the options are listed, left to right. `none` must be the first or the last option; it is a column of its own (filled only while the row holds it), and the bar grows from its end: with `none` first the bar grows from the left, with `none` last from the right. Any other cell is filled from the column next to `none` out to the field's value (the gold tip). The order in the file is the order on screen, so there is nothing to reverse. Clicking a cell selects that column (nothing happens if it already is), and choosing nothing means clicking the `none` column. The selected column, the tip of the bar, is gold, and each row has its own reset button (live while the value differs from the default). The stored values stay the ordinary enum keys, so the mod reads them exactly as it would from the list. `short` gives narrow column headings (the full option text becomes the tooltip); options without an entry show in full (the `none` column can have one too). A layout the launcher cannot draw (unknown group, different options, a `none` that is not the first or last option) is reported when the dialog opens. A sidecar translates the headings with `"layouts": { "Group": { "short": { "Option": "…" } } }`, and column text otherwise comes from the first field's option translations.

```json
{
  "Treaties": [
    {"key": "AllowedFrom_Research", "type": "enum", "options": ["Never", "CloseAlly", "Ally", "Befriend", "Neutral"], "default": "Ally"},
    {"key": "AllowedFrom_Defense",  "type": "enum", "options": ["Never", "CloseAlly", "Ally", "Befriend", "Neutral"], "default": "CloseAlly"}
  ],
  "_layouts": { "Treaties": { "kind": "ladder", "none": "Never", "short": { "CloseAlly": "CA", "Ally": "A", "Befriend": "B", "Neutral": "N" } } }
}
```

Per field:

| Attribute | Required | Meaning |
| --- | --- | --- |
| `key` | yes | The name the value is stored and handed to the mod under |
| `type` | yes | `bool`, `enum` (needs `options`), `int`, `float`, `string`, `folder` (folder picker), or `file` (file picker; `filename` also works). Folder and file values must exist, or be blank |
| `default` | recommended | Used until the user changes it; written into the values the mod receives |
| `label` | no | Text shown beside the control (falls back to `key`) |
| `description` | no | Help text under the label |
| `min` / `max` | no | Bounds for `int` and `float` |
| `options` | for `enum` | The allowed values |
| `hidden` | no | `true` hides the field for Steam Workshop copies of the mod, so developer controls (logging, output folders) show only for the author's local copy, in place within their group. Hidden fields still get their defaults. `localOnly` is the older name and still works |

A mod's declared schema and `ModSettingsStore` values feed the launcher's settings editor (`ModSettingsEditorViewModel`).

### Folder names in `folder` and `file` values

A `folder` or `file` value (and its `default`) may start with a Windows-style folder name, so a default can be a real place instead of blank:

| Name | Meaning |
| --- | --- |
| `%DW2%` | The game's install folder (the launcher's game folder setting). `%DW2%\data\Logs` is where the game keeps its own logs, the conventional place for a mod's log |
| `%APPDATA%`, `%LOCALAPPDATA%` | The user's roaming and local app data |
| `%DOCUMENTS%` | The real Documents folder, wherever it is redirected (Windows has no `%...%` variable for it) |
| `%USERPROFILE%` | The user's profile folder |

There is deliberately no name for a mod's own folder: a mod must not keep its data there.

The launcher keeps the text exactly as typed (the box, the stored values and the reset default all show `%DW2%\data\Logs`) and expands it only
when it needs a real path (`PathTokens`). Browse starts in the expanded folder and writes a picked folder back with the most specific name
that contains it (`%DW2%` before `%APPDATA%` before `%USERPROFILE%`). A path that starts with a name is valid as long as the name is one of
these: the folders under it need not exist yet (a plain path must still exist). An unknown name is a red box with a tooltip saying so.
A name that cannot be resolved yet (`%DW2%` before the game folder is set) is never an error in the dialog, so it can always be left;
the launch button is where it stops: the launcher expands the names itself, as the game sees the path (`Z:\...` for `%DW2%` under Proton),
and if one cannot be resolved it refuses to start the game with a message naming the mod and setting. A mod receives a plain path and
needs no code of its own.

**What the launcher does not do.** It expands the name, and that is all: the name must resolve to a real base folder (`%DW2%` needs the game
folder set, and the launch stops if it cannot be resolved). It does not create the folder, check that anything under the base exists,
migrate files, or otherwise touch the path. Everything beyond the expanded string is the mod's own responsibility: a mod that is handed
`C:\Users\me\Documents\DW2\Settings Keeper` must create that folder itself (`Directory.CreateDirectory` is harmless when it exists), decide what
a blank value means, and move or report files left in an old place. The dialog's exists check applies only to plain paths for the same
reason: a path written with a name is accepted as long as the name is known.

Under Proton the game's profile is the Wine prefix's, so the other names resolve to `C:\users\steamuser\...` for the game and to the same
folders inside `compatdata/<app id>/pfx/drive_c` (found from the game folder) for the launcher.

### Translating the settings dialog

The schema is written in whatever language its author uses; that text is the base. Another language is a **sidecar file** next to
`settings.schema.json`, named `settings.schema.<language code>.json` (`settings.schema.ja.json`, the code of a launcher language
pack). The settings dialog is the launcher's own window, so it uses the launcher's language. The sidecar only supplies display text,
looked up by the schema's own keys; anything it leaves out is shown as the schema has it, so a translator can do just the labels.
Limits, defaults and types never go in it.

```json
{
  "groups": {
    "Speed penalties": "速度ペナルティ",
    "Staging": { "heading": "集結", "description": "各侵攻艦隊は、母港の近くで兵が待機しています。" }
  },
  "fields": {
    "Enabled": "有効",
    "NebulaPercent": { "label": "星雲での速度低下 (%)", "description": "星雲の中で失う速度です。" },
    "Mode": { "label": "モード", "options": { "a": "標準", "b": "高速" } }
  }
}
```

- `groups` maps a group's name (its root key) to the heading to show, or to an object with `heading` and/or `description` (the
  translation of the group description from the schema's `_groups` object). All the launcher's translation paths, this one included,
  are collected in [Localization.md](Localization.md#a-mods-settings-dialog).
- `fields` maps a field `key` to its translation: an object with any of `label`, `description` and `options` (the schema's option text to the
  text shown; the stored value stays the schema's option), or just a string, which translates only the label.
- Keys are matched ignoring case. A sidecar for the base language is used like any other, so a mod written in Japanese can ship
  `settings.schema.en.json`.
- A sidecar that exists but is not valid is reported when the dialog is opened, rather than silently ignored.
- Another mod can supply the same file for this mod as a [translation pack](Localization.md#translation-packs) (`translations/<code>/<this mod>/settings.schema.json`, same format); enabled packs' files are merged over the sidecar, key by key, the later pack in load order winning. A broken pack file is reported by name.

The actual **values** for these fields are stored under the current user's AppData folder
(`%AppData%\DW2ModLauncher\ModSettings\<mod token>.json`, via `DW2ModLauncher.Core.Services.
ModSettingsStore`/`UserDataRoot`) - never inside the mod's own folder. This is deliberate: Steam
Workshop can re-sync a mod's folder at any time, and writing user settings there would risk
losing them. On first read, `ModSettingsStore.GetOrCreateValues` synthesizes and persists a
default value for every schema field so both the editor and the manifest always have real values
to work with.

When a mod update changes a field's default, a stored value that still equals the **old** default
moves to the new one; a value the user changed is kept. The old defaults are remembered in
`%AppData%\DW2ModLauncher\ModSettingsDefaults\<mod token>.json` (rewritten on every read). A mod
with no remembered defaults yet just records its current ones as the baseline, so nothing moves
the first time. A user who deliberately picked a value equal to the old default is
indistinguishable from one who never touched it, and follows the new default too.

A setting that a mod gave to another mod keeps the player's value: see [Settings Migration](Settings%20Migration.md) (`_moved` in the giver's schema, `movedFrom` in the receiver's).

`LoaderManifestBuilder` inlines each mod's resolved settings JSON directly into its manifest
entry when a schema is present, so nothing needs to be written into Workshop content at launch
time either.
