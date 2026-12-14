"""Builds the launcher for the current OS. Shared by scripts/build.py and scripts/run.py.
usage: from lib import launcher_build; exe = launcher_build.build(repo_root, ui, config, validate)

Which launcher is "the current OS's target" lives here in one place: the Avalonia launcher on every
OS (the WinForms app it replaced has been removed).
"""

import json
import os
import shutil
import subprocess
import sys
import time
import uuid
from dataclasses import dataclass
from pathlib import Path

from . import dotnet_checks, freshness, mod_sync, output, proc

TEST_PROJECT = dotnet_checks.TEST_PROJECT


@dataclass(frozen=True)
class Ui:
    name: str
    project: str
    apphost_suffix: str  # appended to the assembly name for the executable ("" or ".exe")


AVALONIA = Ui("avalonia", "src/DW2ModLauncher.Avalonia/DW2ModLauncher.Avalonia.csproj", ".exe" if sys.platform == "win32" else "")
UIS = {ui.name: ui for ui in (AVALONIA,)}


def _process_is_running(windows_image: str, unix_pattern: str) -> bool:
    """True while a process with that name is alive (tasklist on Windows; pgrep elsewhere, where Wine/Proton cut names to 15 characters)."""
    try:
        if sys.platform == "win32":
            result = subprocess.run(
                ["tasklist", "/FI", f"IMAGENAME eq {windows_image}", "/FO", "CSV", "/NH"], capture_output=True, text=True
            )
            return windows_image in result.stdout
        return subprocess.run(["pgrep", "-f", unix_pattern], capture_output=True).returncode == 0
    except OSError:
        return False  # no tasklist/pgrep to ask: don't block the PR on a check we can't make


def _launcher_paths() -> list[Path | None]:
    """The executable path of every running DW2ModLauncher process (None where the OS would not tell us)."""
    if sys.platform == "win32":
        result = subprocess.run(
            ["powershell", "-NoProfile", "-Command", "Get-Process -Name DW2ModLauncher -ErrorAction SilentlyContinue | ForEach-Object { if ($_.Path) { $_.Path } else { '?' } }"],
            capture_output=True, text=True,
        )
        return [None if line.strip() == "?" else Path(line.strip()) for line in result.stdout.splitlines() if line.strip()]
    result = subprocess.run(["pgrep", "-f", "^(.*/)?DW2ModLauncher$"], capture_output=True, text=True)
    paths: list[Path | None] = []
    for pid in result.stdout.split():
        try:
            paths.append(Path(os.readlink(f"/proc/{pid}/exe")))
        except OSError:
            paths.append(None)
    return paths


def launcher_is_running(repo_root: Path | None = None) -> bool:
    """True while a launcher that this build would overwrite is alive. A running launcher locks its own exe, which breaks the
    build, but only the copy in this repo's output folders: a release edition installed elsewhere has its own files and does
    not matter. A process whose path cannot be read counts as running, since it might be the one in the way."""
    root = (repo_root or Path(__file__).resolve().parents[2]).resolve()
    try:
        paths = _launcher_paths()
    except OSError:
        return False  # no powershell/pgrep to ask: don't block the build on a check we can't make
    return any(path is None or path.resolve().is_relative_to(root) for path in paths)


def _game_loader_paths() -> list[Path | None]:
    """Where every running Distant Worlds 2 process has the launcher's Loader DLL loaded from (None where Windows would not say)."""
    command = (
        "Get-Process -Name DistantWorlds2 -ErrorAction SilentlyContinue | ForEach-Object { try { "
        "$_.Modules | Where-Object { $_.ModuleName -eq 'DW2ModLauncher.Loader.dll' } | ForEach-Object { $_.FileName } "
        "} catch { '?' } }"
    )
    result = subprocess.run(["powershell", "-NoProfile", "-Command", command], capture_output=True, text=True)
    return [None if line.strip() == "?" else Path(line.strip()) for line in result.stdout.splitlines() if line.strip()]


def game_holds_loader(repo_root: Path | None = None) -> bool:
    """True while a running Distant Worlds 2 has this repo's Loader DLL loaded, which locks it so the build cannot replace it. A game
    that loaded no Loader, or one from another folder (a test copy of the game launched by an installed launcher), is not in the way,
    and neither are the tests: they do not look at any game. A game whose modules cannot be read counts, since it might be the one.
    Where there is no PowerShell to ask (Linux/Proton) any game process counts."""
    root = (repo_root or Path(__file__).resolve().parents[2]).resolve()
    if sys.platform != "win32":
        return _process_is_running("DistantWorlds2.exe", "DistantWorlds2")
    try:
        paths = _game_loader_paths()
    except OSError:
        return False  # no powershell to ask: don't block the build on a check we can't make
    return any(path is None or path.resolve().is_relative_to(root) for path in paths)


WAIT_POLL_SECONDS = 2
WAIT_GIVE_UP_SECONDS = 12 * 3600


def require_launcher_closed(repo_root: Path | None = None, wait: bool = False) -> None:
    """Fail immediately if the launcher is running: it locks its own exe, and MSBuild would otherwise retry the copy
    for many seconds before failing with a less obvious error. With wait the build is kept instead: it says it is PENDING
    the launcher being closed, polls until it is, then goes on. A ticket file (temp/build-wait/launcher.ticket) names the newest
    waiting run; an older waiter sees a different ticket and ends, because the newer run builds the newer sources. Gives up after 12 hours."""
    output.step("launcher not running")
    if launcher_is_running() and wait:
        root = (repo_root or Path(__file__).resolve().parents[2]).resolve()
        ticket_path = root / "temp" / "build-wait" / "launcher.ticket"
        ticket_path.parent.mkdir(parents=True, exist_ok=True)
        ticket = f"{os.getpid()}-{uuid.uuid4().hex}"
        ticket_path.write_text(ticket, encoding="utf-8")
        started = time.monotonic()
        output.warn("PENDING: the build is waiting for you to close the DW2 Mod Launcher (started from this repo); it continues by itself the moment it is closed")
        while launcher_is_running():
            if ticket_path.is_file() and ticket_path.read_text(encoding="utf-8") != ticket:
                output.warn("a newer run is waiting for the launcher to close; this one ends and leaves the build to it")
                raise SystemExit(0)
            if time.monotonic() - started > WAIT_GIVE_UP_SECONDS:
                output.fail(f"the launcher was still running after {WAIT_GIVE_UP_SECONDS // 3600} hours; not built")
            time.sleep(WAIT_POLL_SECONDS)
        output.ok(f"launcher closed after waiting {int(time.monotonic() - started)} s; building")
    if launcher_is_running():
        output.fail("A DW2 Mod Launcher started from this repo is running - close it first (it locks its own exe and breaks the build), then re-run. A launcher installed elsewhere does not matter.")
    output.ok("launcher is closed")


def require_game_closed() -> None:
    """Fail immediately if a running Distant Worlds 2 has this repo's Loader DLL loaded: the build cannot replace it."""
    output.step("game not holding this build's Loader")
    if game_holds_loader():
        output.fail("A running Distant Worlds 2 has this repo's Loader DLL loaded (it locks the file) - exit that game first, then re-run")
    output.ok("no game holds the Loader")


def build_due_reason(repo_root: Path, config: str = "Release") -> str | None:
    """Why the launcher, the Loader DLL or the tests need building, or None when build.py's stamps say they are all up to date
    (nothing they are built from changed since the last successful build and test run). Only a due build overwrites the launcher's
    exe or the Loader DLL, so only then do the launcher and the game have to be closed."""
    inputs = freshness.build_inputs(repo_root)
    loader_dir = repo_root / "src" / "DW2ModLauncher.Loader"
    exe = executable_path(repo_root, AVALONIA, config)
    loader_built = loader_dir / "bin" / config / "net8.0" / "DW2ModLauncher.Loader.dll"
    stamps = repo_root / "temp"
    launcher_inputs = [p for p in inputs if loader_dir not in p.parents]
    checks = (
        ("the launcher", freshness.stale_reason([exe], []) or freshness.stale_reason([stamps / f"built-{config}.stamp"], launcher_inputs)),
        ("the Loader DLL", freshness.stale_reason([stamps / f"built-{config}-loader.stamp"], inputs) or freshness.stale_reason([loader_built], [])),
        ("the tests", freshness.stale_reason([stamps / f"validated-{config}.stamp"], inputs)),
    )
    for what, reason in checks:
        if reason is not None:
            return f"{what}: {reason}"
    return None


def default_ui() -> Ui:
    return AVALONIA


def resolve_ui(name: str) -> Ui:
    """"auto" and "avalonia" both give the Avalonia launcher (the flag is kept so existing invocations work)."""
    return default_ui() if name == "auto" else UIS[name]


def _msbuild_properties(repo_root: Path, ui: Ui, config: str, *names: str) -> dict[str, str]:
    args = ["dotnet", "msbuild", ui.project, f"-p:Configuration={config}"] + [f"-getProperty:{n}" for n in names]
    result = subprocess.run(args, cwd=repo_root, capture_output=True, text=True)
    if result.returncode != 0:
        output.fail(f"could not query {ui.project} (exit {result.returncode}):\n{result.stdout}{result.stderr}")
    data = json.loads(result.stdout)
    return data["Properties"] if "Properties" in data else {names[0]: result.stdout.strip()}


def executable_path(repo_root: Path, ui: Ui, config: str) -> Path:
    props = _msbuild_properties(repo_root, ui, config, "TargetDir", "AssemblyName")
    return Path(props["TargetDir"]) / (props["AssemblyName"] + ui.apphost_suffix)  # TargetDir is absolute


def build(repo_root: Path, ui: Ui, config: str, validate: bool, dry_run: bool = False, sync_mod: bool = True,
          game_path: Path | None = None, force: bool = False, assume_yes: bool = False, wait: bool = False) -> Path:
    """Restore, (unless validate is False) apply `dotnet format` and run the tests, build the launcher, and
    return the path of its executable. Each step is skipped when nothing it reads is newer than its output (see freshness)
    unless force is set. Then (unless sync_mod is False) brings the launcher's own Workshop item, the local mod folder
    under the game's mods folder, in step with the repo (see mod_sync). dry_run prints the steps and builds nothing.

    Two independent build stages, each skipped when nothing it reads changed: the launcher (everything but the Loader project; the only
    stage that needs the launcher closed) and the Loader DLL (built and copied into the launcher's Loader/ folder next to the exe; a
    game holding the old copy blocks only the copy, which is reported)."""
    plan = ["dotnet restore"]
    if validate:
        plan.append("dotnet format (applied)")
    plan.append(f"dotnet build {ui.project} -c {config}")
    if validate:
        plan.append(f"dotnet test {TEST_PROJECT}")
    if dry_run:
        output.notice(f"dry run - would build the {ui.name} launcher: " + " -> ".join(plan))
        return repo_root / Path(ui.project).parent / "bin" / config

    inputs = freshness.build_inputs(repo_root)
    stamp = repo_root / "temp" / f"validated-{config}.stamp"
    exe = executable_path(repo_root, ui, config)
    loader_dir = repo_root / "src" / "DW2ModLauncher.Loader"
    loader_built = loader_dir / "bin" / config / "net8.0" / "DW2ModLauncher.Loader.dll"
    loader_deployed = exe.parent / "Loader" / "DW2ModLauncher.Loader.dll"
    # MSBuild is incremental: it leaves its outputs untouched when their own inputs did not change, so their times say nothing about
    # whether a build is due. A stamp written after each successful build does.
    launcher_stamp = repo_root / "temp" / f"built-{config}.stamp"
    loader_stamp = repo_root / "temp" / f"built-{config}-loader.stamp"

    # Format and tests only matter when a source changed since they last passed (the stamp is written when both succeeded).
    validate_reason = freshness.stale_reason([stamp], inputs) if validate else None
    run_validate = validate and (force or validate_reason is not None)
    if validate and not run_validate:
        output.info("format and tests are up to date (nothing is newer than the last passing run); skipping them")

    if run_validate:
        output.step("restore")
        dotnet_checks.run_dotnet_restore(repo_root)
        output.step("format")
        dotnet_checks.apply_dotnet_format(repo_root)
        output.ok("dotnet format")
        inputs = freshness.build_inputs(repo_root)  # format may have rewritten sources
    restored = run_validate

    # Stage 1, the launcher: everything except the Loader project's own sources (a Loader-only edit never rebuilds, or needs closed, the launcher).
    launcher_inputs = [p for p in inputs if loader_dir not in p.parents]
    launcher_reason = freshness.stale_reason([exe], []) or freshness.stale_reason([launcher_stamp], launcher_inputs)
    if force or launcher_reason is not None:
        require_launcher_closed(repo_root, wait)  # only a build overwrites the launcher's exe
        if not restored:
            output.step("restore")
            dotnet_checks.run_dotnet_restore(repo_root)
            restored = True
        output.step(f"build ({ui.name}, {config})" + (f" ({launcher_reason})" if launcher_reason else " (forced)"))
        # the Loader DLL is stage 2's business
        proc.run(repo_root, f"dotnet build {ui.project}", ["dotnet", "build", ui.project, "-c", config, "--no-restore", "-p:SkipLoaderCopy=true"])
        output.ok("dotnet build")
        freshness.touch(launcher_stamp)
    else:
        output.info(f"{exe.name} is up to date (nothing it is built from is newer than the last build); not building")

    # Stage 2, the Loader DLL: built when its sources changed or its output is missing, deployed unless a running game holds the old copy.
    loader_reason = freshness.stale_reason([loader_stamp], inputs) or freshness.stale_reason([loader_built], [])
    if force or loader_reason is not None:
        if not restored:
            output.step("restore")
            dotnet_checks.run_dotnet_restore(repo_root)
        output.step(f"build (Loader DLL, {config})" + (f" ({loader_reason})" if loader_reason else " (forced)"))
        project = "src/DW2ModLauncher.Loader/DW2ModLauncher.Loader.csproj"
        proc.run(repo_root, f"dotnet build {project}", ["dotnet", "build", project, "-c", config, "--no-restore"])
        output.ok("dotnet build (Loader)")
        freshness.touch(loader_stamp)
    else:
        output.info("Loader DLL is up to date (nothing it is built from is newer than the last build); not building")
    deploy_loader(loader_built, loader_deployed)

    if run_validate:
        output.step("test")
        # builds the tests too (the launcher project doesn't reference them), unlike validate.py's --no-build
        proc.run(repo_root, f"dotnet test {TEST_PROJECT}", ["dotnet", "test", TEST_PROJECT, "-c", config, "--no-restore"])
        output.ok("dotnet test")
        freshness.touch(stamp)

    if not exe.exists():
        output.fail(f"build succeeded but the executable is missing: {exe}")
    if sync_mod:
        mod_sync.sync(repo_root, game_path, assume_yes=assume_yes)
    output.done(f"built {exe.relative_to(repo_root) if exe.is_relative_to(repo_root) else exe}")
    return exe


def deploy_loader(built: Path, deployed: Path) -> None:
    """Copy the built Loader DLL next to the launcher's exe when it differs from what is there. A running game that has the deployed
    copy loaded locks it: that is reported (the new DLL is built, only the copy waits), not an error."""
    if not built.is_file():
        output.fail(f"the Loader DLL was not built: {built} is missing")
    if deployed.is_file() and deployed.read_bytes() == built.read_bytes():
        output.ok("Loader DLL deployed and unchanged")
        return
    if game_holds_loader():
        output.warn("the Loader DLL changed and was NOT deployed (a running game has it loaded): close the game and run build.py again to update it")
        return
    deployed.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(built, deployed)
    output.ok(f"Loader DLL deployed to {deployed.parent}")


def add_arguments(parser) -> None:
    """The flags build.py and run.py share."""
    parser.add_argument(
        "--ui",
        choices=["auto", *UIS],
        default="auto",
        help=f"which launcher to build. Default: auto ({AVALONIA.name}).",
    )
    parser.add_argument("--config", default="Release", help="build configuration. Default: Release.")
    parser.add_argument(
        "--no-validate",
        action="store_true",
        help="skip the formatting fix and the unit tests; just build (faster edit/build loop).",
    )
    parser.add_argument(
        "--no-mod-sync",
        action="store_true",
        help="do not sync description.bbcode and changelog entries into the game's mods/DW2 Mod Launcher folder after building.",
    )
    parser.add_argument(
        "--game-path",
        type=Path,
        default=None,
        help="the Distant Worlds 2 install the mod folder sync uses. Default: DW2_PATH, then the usual Steam location.",
    )
    parser.add_argument(
        "--force",
        action="store_true",
        help="build, format and test even when nothing is newer than their output.",
    )
    parser.add_argument(
        "-y",
        "--yes",
        action="store_true",
        help="answer yes to every question (the mod folder sync's \"newer copy replaces the older\") instead of waiting for input. Agents always pass it.",
    )
    parser.add_argument(
        "--wait",
        action="store_true",
        help="when the launcher is running (it locks its own exe), keep the build, say it is pending the launcher being closed, and go on by itself the moment it is. Run it in the background. A newer --wait run takes over; gives up after 12 hours.",
    )
    parser.add_argument("--dry-run", action="store_true", help="print what would happen; build and run nothing.")
    output.add_color_argument(parser)
