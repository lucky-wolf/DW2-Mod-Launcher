# DW2 Mod Launcher

**English** | [日本語](README.ja.md)

A community-oriented mod launcher for **Distant Worlds 2**.

Steam Workshop Mods and Mods installed in the game folder can be managed from one launcher.
The project is developed as a hobby project, and contributions, improvements, forks, and continued development by the community are welcome.

> This is an unofficial community project and is not affiliated with or endorsed by CodeForce, Slitherine, or Matrix Games.

- [DW2 Mod Launcher](#dw2-mod-launcher)
  - [About](#about)
  - [Main Features](#main-features)
  - [Requirements](#requirements)
  - [Building](#building)
  - [Initial Setup](#initial-setup)
  - [Linux](#linux)
  - [Localization](#localization)
  - [Contributing](#contributing)
  - [License](#license)
  - [Disclaimer](#disclaimer)

---

## About

**DW2 Mod Launcher** is an unofficial Mod launcher for **Distant Worlds 2**.

It provides a single interface for managing Mods installed through Steam Workshop and Mods installed in the game's local Mod folders.

This is a hobby project. Community contributions, improvements, bug fixes, forks, alternate versions, and continued development are all welcome.

## Main Features

- Japanese, English, Russian, Simplified Chinese, German & French
  - Translations for more languages are welcome!
- Windows & Linux native support
- Drag & drop your active mods
  - Full control over load order
  - Automatic conflict detection
  - Provides a configuration UI (for mods that support it)
- Run mods that use DLL injection automatically
  - Allows multiple mods to include DLLs seamlessly
  - Asks whether you trust a code mod's author before it is downloaded or enabled
- Manage any mods for DW2 of your own
  - Create new mods
  - Upload or update your mods to steam directly
  - See at a glance which published mods have changed since their last publish
  - Test your mods that use DLL injection
  - Create a specification that users can easily configure your mod to their tastes

Making a mod? Start with the [Mod author README](Mod%20Author%20README.md).

## Requirements

- Windows, or Linux (the game runs under Proton; see [Linux](#linux))
- Distant Worlds 2
- Steam is optional: the launcher also works with the GOG version or a copy bought directly (see [Initial Setup](#initial-setup)); on Linux, playing from the launcher needs Steam
- [.NET 10 SDK](https://dotnet.microsoft.com/download) for building (the only SDK you need)

The launcher itself targets .NET 10 and is released self-contained, so players need no .NET install. The
injected loader DLL (`DW2ModLauncher.Loader`) targets .NET 8, because it runs inside Distant Worlds 2, which
currently requires .NET 8. The .NET 10 SDK fully supports targeting 8, so you don't need the .NET 8 SDK as well.

## Building

On any OS (needs Python 3 and the .NET 10 SDK), `scripts/build.py` builds the launcher for the OS you are on —
the Avalonia launcher — after fixing formatting and running the unit
tests; `scripts/run.py` does the same and then starts it:

```text
python3 scripts/run.py                # build + run (python scripts\run.py on Windows)
python3 scripts/run.py --no-validate  # skip the format fix and tests for a faster loop
python3 scripts/build.py              # build only
```

On Windows you can also use the batch files. Download or clone the repository, then run:

```text
build.cmd
```

To build and immediately launch the application, run:

```text
run.cmd
```

Both scripts call `dotnet build` on [`DW2ModLauncher.sln`](DW2ModLauncher.sln). The project is split into
`DW2ModLauncher.Core` (mod scanning, Steam/Workshop lookups, JSON helpers — no UI dependency),
`DW2ModLauncher.Avalonia` (the launcher UI), and `DW2ModLauncher.Tests` (unit tests for the Core logic);
see [AGENTS.md](AGENTS.md) for details. The built executable is
`src\DW2ModLauncher.Avalonia\bin\Release\net10.0\DW2ModLauncher.exe`.

By default, `build.cmd` (and `run.cmd`, which calls it) also fixes code formatting and runs the unit test suite —
the same checks that run in CI — before building. Pass `--no-validate` to skip both and just build, for a faster
local edit/build loop:

```text
build.cmd --no-validate
run.cmd --no-validate
```

**Before opening a pull request, run `build.cmd` without `--no-validate`.** CI (GitHub Actions) runs the same
formatting check, build, and unit tests on every PR, including from forks — if it doesn't pass locally, it won't
pass there either, and you'll wait on a red build for nothing.

## Initial Setup

On first launch, configure the paths as needed:

- Distant Worlds 2 game folder
- Steam Workshop folder for DW2
- Local/managed Mod folder

Typical Steam Workshop path:

```text
Steam\steamapps\workshop\content\1531540
```

Typical game path:

```text
Steam\steamapps\common\Distant Worlds 2
```

The actual drive and Steam Library location may be different on your system.

The launcher looks for the game in your Steam libraries, then the GOG install, then the entry a direct purchase leaves in Windows' list of installed programs. If it finds none, it says so and asks you to choose the folder containing `DistantWorlds2.exe`.

Without Steam, untick **Use Steam** in Settings (it is unticked for you when no Steam install is found). The launcher then never contacts Steam and ignores Workshop mods and the Workshop folder; the mod catalog and publishing to GitHub work as usual.

## Trusted mods

A code mod (one with a DLL) is a program. Once it is enabled it runs on your computer just like any game you play, with the same access you have. The launcher cannot tell whether a mod's author is trustworthy or whether the mod is safe, so it asks you, once per mod, and remembers your answer. The risk is exactly the same as with any mod from Steam: a mod is a mod, and a DLL is a DLL.

- **Downloading from the catalog.** Before a code mod is downloaded, a window shows its cover art, name, version and author, says plainly that it will run on your computer, and asks whether you trust the author and want to proceed. If it brings required code mods along, each one asks. **No** cancels the whole download. Mods with no code (data, art, fonts, translations) are never asked about.
- **Steam Workshop mods.** Steam downloads those for you, so the launcher asks when you tick a Workshop code mod to enable it. If a Workshop code mod is already enabled and you have not approved it (it was listed in a profile, or something else switched it on), you are asked about it when the launcher starts and when you press Refresh; **No** switches it off. The first time the launcher sees code mods that are already enabled, now or in any saved profile, from any source, it asks once, in one window that says plainly what trusting a code mod means: **Trust all of them**, since you have been running them, or **No, I will choose**, which opens the list with nothing ticked so you tick the ones you trust. Mods you leave unticked are asked about when they are enabled. Mods that were installed but enabled nowhere ask the first time you enable them.
- **Mods you put in your mods folder yourself.** Where a mod came from does not matter: a folder copied from GitHub, GitLab, Nexus or anywhere else is a program like any other. When you tick a code mod in your mods folder that you have not trusted, or one is enabled without your approval (you copied it in, a profile switched it on), you are asked, the same way as for a Workshop mod; **No** leaves it off. Mods you make with the launcher's Create Mod are yours, so they are trusted from the start, and mods you downloaded from the catalog before trust existed are asked about once.
- **When you are asked again.** Trust belongs to the mod's ID at one source and from one author. A new version from the same place is not asked about again. The same ID turning up at another repository, or under another author, only claims to be the mod you trusted, so you are asked again and the window says what changed. Deleting a mod in the launcher, or unsubscribing from it, forgets your trust in it.
- **Automatic updates.** Updating by itself never installs a code mod you have not trusted. It stays marked as having an update, and Browse asks.

To review or withdraw your answers, press the shield button next to the settings button. It lists every mod you trust, with its picture and author; click **Name** or **Author** to sort. Untick a mod and press OK to stop trusting it. Nothing is deleted or uninstalled: the mod is simply asked about again the next time it is downloaded or updated, or, for an enabled Steam Workshop mod, at the next startup or Refresh.

This is a safeguard for ordinary use, not a security boundary: anyone who edits the launcher's settings file can change what it trusts.

## Signing your mods

Optional, and for mod authors. In Settings, **Signing your mods**, **Create key** makes an author key on your computer (ES256: ECDSA on curve P-256 with SHA-256, the one algorithm the launcher uses). With **Sign my mods when I publish** ticked, every publish, to Steam and to GitHub, adds a signature file, `dw2modlauncher.sig.json`, that covers the mod's uid, author, version and the checksum of every file. Nothing changes for a mod that is not signed, and an unsigned mod is never warned about.

- **Your key is yours.** On Windows the saved key is encrypted for your Windows account (a copied file is useless elsewhere; a program running as you can still use it); on Linux it is a file only you can read. **Export key...** saves it to a `.dw2key` file, protected by a passphrase you choose (or with no passphrase, if the file goes straight into a password manager and you delete it afterwards), to back it up or move it to another computer; **Import key...** loads it there. A lost key cannot be recovered: players who trusted it are asked again for the new one. Whoever holds the key and its passphrase can sign as you.
- **What players see.** The trust question for a code mod says *Signed by Mordachai, key 3f2a 91bc ...* when the mod is signed. A signature shows that the files are exactly what the holder of that key published. It cannot show who holds the key, so the launcher remembers the key it first saw under each author name you trusted, and warns when another key claims the same name.
- **Your Steam account.** With Steam on, **Create key** links the key to the Steam account logged in on your computer, and every signature names it; a key made without Steam can be linked later with **Link to Steam**, with no new key. For a Workshop mod, the launcher compares that account with the account Steam says published the mod, and a difference is a red warning. A Steam account you know under one key that another key now claims is a red warning too. A signed mod outside the Workshop that names an account is shown as a claim only.
- **Replacing your key.** When you create or import a key while you already have one, you are asked whether the old key should hand over to the new one: the old key signs a statement that the new key replaces it, and every mod you sign afterwards carries it. A player who trusted the old key then trusts the new one without being asked again, and is told that it happened. If you say No, or the old key is lost, players are asked about the new key, and the catalog's owner can approve the move (the launcher then mentions it in the question).
- **Trust follows the key.** If you trusted a signed mod, a later release that is unsigned, or signed with another key, is asked about again, and the window says so. A mod you trusted before it was signed stays trusted.
- **Catalog downloads** are checked before anything is installed: a release the catalog lists as signed must carry a valid signature by that key, and one whose files were changed after signing is refused.

## Linux

Distant Worlds 2 has no native Linux build, so on Linux the game runs under Steam's Proton as usual; the
launcher itself is a native Linux app. Download the `linux-x64` `.tar.gz` from the releases page, extract it
anywhere, and run `./DW2ModLauncher`. No .NET install is needed.

- Steam must be installed and running. **Play** starts the game through Steam (`steam -applaunch 1531540`),
  so Proton, the right prefix and your Steam launch settings all apply.
- Steam, the game and the Workshop folder are found automatically in the usual places (`~/.steam/steam`,
  `~/.local/share/Steam`, Flatpak and Snap installs, and your other Steam library folders). Use the Settings
  tab if yours are elsewhere.
- Publishing to the Steam Workshop talks to your running, logged-in Linux Steam client directly.
- The launcher keeps its settings (`launcher_settings.json`), profiles and log in `~/.config/DW2ModLauncher` (on Windows, `%AppData%\DW2ModLauncher`).

To build and run from source on Linux (needs only the .NET 10 SDK):

```text
dotnet run --project src/DW2ModLauncher.Avalonia
```

## Localization

The launcher comes in English, Japanese, Russian, Simplified Chinese, German, French, Brazilian Portuguese, Polish and Spanish. On first run it speaks your system's language if a language pack exists for it; you can change it any time in the main window.
A language pack is a single JSON file, so adding a language needs no code. The mod status line and Mods menu shown inside the game follow your translation mod, or the launcher's language if you choose that in Settings.
To translate the game itself, **Create Mod... > Localization Mod** generates a translation mod for the base game and any mods you choose, holding only their translatable text. It is applied key by key in load order, so it keeps working as the game and the mods change.
See [Localization](docs/Localization.md) for how it all works and how to add a language.

## Contributing

Community development is welcome.

You are free to contribute:

- Bug fixes
- UI improvements
- New features
- Code cleanup
- Documentation
- Translations
- Forks
- Alternate versions

Pull Requests / Merge Requests, Issues, and suggestions are welcome.

Before opening a PR, run `build.cmd` (without `--no-validate`) — see [Building](#building) — so formatting, build,
and tests are checked locally first, the same way CI checks them.

There is no guarantee that the original developer will maintain this project indefinitely.
If maintenance stops, the community is welcome to continue development under the terms of the MIT License.

## License

This project is released under the **MIT License**.

See [`LICENSE`](LICENSE) for details.

**Steamworks native libraries.** Workshop publishing needs Valve's Steam API native library
(`steam_api64.dll` on Windows, `libsteam_api.so` on Linux). These are not covered by the MIT License.
They are Valve's redistributable binaries, taken unmodified from the official Steamworks SDK and
bundled so the launcher can talk to the user's own Steam client. They remain subject to the
Steamworks SDK terms.

---

## Disclaimer

Distant Worlds 2 and related names and assets belong to their respective owners.
This launcher is an unofficial fan/community project.
