# Mod dependencies and data channels in dw2modlauncher.json

Status: built (launcher side) on 2026-10-10. User-facing description: [../DLL Injection.md](../DLL%20Injection.md). The first consumer is the Coherent Research mod, which receives its profile tables on the `coherent-research.profiles` channel; a data mod supplies them (a worked example is under Channels).

## Two features

1. **Dependencies** (`dependencies`): a mod says which other mods it needs (`required`), the oldest version of them that works (`minVersion`) and its load order against them (`loadAfter` / `loadBefore`), which the launcher enforces. General, built and tested, currently used by no mod.
2. **Channels** (`provides` / `receives`): data handed from mods that have it to a DLL that can use it, with neither side naming the other. This is what Coherent Research uses; see below.

## Dependencies

A `dependencies` section in `dw2modlauncher.json`, one entry per mod depended on. Every field except `mod` is optional:

```json
"dependencies": [ { "mod": "XL", "required": false, "minVersion": "1.36.0", "loadAfter": true } ]
```

| Field | Meaning |
|---|---|
| `mod` | The other mod, matched by id, display name, folder or token, case-insensitively. |
| `required` | `true`: the mod does not work without it. `false` (default): the entry only applies when the other mod is present and enabled. |
| `steamLink` | `true`/`false`: link the other mod on this mod's Steam page as a Workshop dependency, or never. Absent: a required mod is linked, an optional one by the Settings choice "Link optional mods too" (on by default). "Remove links it no longer lists" (off by default) also deletes page links the list lacks. Done by `SteamLinks` + `SteamworksNetModPublisher.SyncDependencies` after a successful publish. |
| `minVersion` | The oldest version of the other mod that works, compared with its `mod.json` `version`. |
| `loadAfter` / `loadBefore` | Order against the other mod, applied only when it is present. |

`dw2modlauncher.json` is the only home for these fields; the launcher reads nothing about dependencies from `mod.json`, which is the game's file and the launcher adds nothing to it. The warnings the removed code gave (missing required mod, load order) come from this section.

Decisions made: load order is **enforced** (on Play the launcher sorts the enabled mods to meet every rule, keeping the user's order wherever the rules allow, writes `mods.json`, and says so in the status line; contradicting rules are reported and leave the order alone). A required mod that is missing or too old **warns loudly** (the pre-launch diagnostics ask whether to launch anyway). A dependency with no usable `version` cannot meet a `minVersion` and is reported as such, never guessed.

## Channels

Why channels and not "dependency + needs": a mod like Coherent Research is not dependent on any one mod; it is a consumer that works with whatever data is offered, and the mods that have the data (XL, a total overhaul) are the ones that opt in. So the receiving DLL declares the channels it receives (`receives`), and any mod declares what it supplies (`provides`: channel, and slot name to file path). Neither names the other, so a renamed mod, a beta folder or a fork needs no special case.

- Slots, formats and their `version` are the receiver's contract, which the receiving mod documents (the worked example below shows what that looks like). The `version` inside a file, not the other mod's package version, is how a reader handles old versus new data.
- The launcher reads the files (text only, 1 MB each) and merges every enabled provider's file for a slot **in load order**: a `.json` slot as an RFC 7396 merge patch (first provider the full set, later ones augment or override, `null` removes), any other slot replaced by the later provider. The receiver gets the combined text in the second argument of `InitWithOptions(string json, IReadOnlyDictionary<string, string> files)`, keyed `channel/slot`. Settings JSON is untouched.
- Disagreeing top-level `version` values between providers are reported before launch. Bad paths (absolute, `..`, links, missing, oversize, not UTF-8) and unparseable `.json` are reported and left out. No provider means no keys.

### Worked example: `coherent-research.profiles`

Coherent Research chooses armor, shields, engines, hyperdrives, reactors and weapons for a race from a table of named profiles. It does not own the table's contents: any mod can supply them. It is the receiver, so it owns the contract.

The receiver (Coherent Research) declares in its `dw2modlauncher.json`:

```json
{ "minLauncherVersion": "1.0.9", "receives": ["coherent-research.profiles"] }
```

A mod that has profiles (a data mod that adds races, say) declares, in its own `dw2modlauncher.json`, which file fills the slot:

```json
{
  "minLauncherVersion": "1.0.9",
  "provides": [
    { "channel": "coherent-research.profiles",
      "files": { "extended component profiles.json": "profiles/extended component profiles.json" } }
  ]
}
```

The receiver's contract for the one slot, `extended component profiles.json`: a JSON object of `category` then `profile name` then properties, plus a top-level `version` that the receiver checks.

```json
{
  "version": 2,
  "Armor": { "ArmorHex": { "ArmorReactiveRating": 2, "IonDefense": 2, "ArmorBlastRating": 1 } },
  "WeaponCloseIn": { "HeavyIon": { "family": "Ion Cannons", "gamma": 1.0 } }
}
```

What happens at launch:

- The launcher reads each enabled provider's file and merges them in load order. A second provider that ships only `{ "version": 2, "Armor": { "NewRace": { ... } } }` adds that profile and leaves the first provider's profiles alone; `"ArmorHex": null` would remove one.
- Coherent Research receives the merged text as `files["coherent-research.profiles/extended component profiles.json"]` and layers it over a base table of its own, so with no provider enabled it still runs on its base table and says so in its log.
- If two providers disagree on `version`, the launcher reports it before launch and the merged data takes the later one. A receiver that does not understand a `version` refuses the file and says so in its log.

The same pattern fits any case where one mod owns a format and others contribute data to it.

## Not included

- **Folder paths.** A mod is never told where another mod lives. This is a narrowed contract, not a sandbox: a code mod is a DLL with the user's full rights and can read any file anyway.
- **The other mod's version in the handoff.** What a reader needs to know is the file's format, so the format carries its own `version`.
- **Binary files, and the patched or cooked XML.** Text files only.
- **Incompatibility.** The removed code warned when an "incompatible" mod was enabled; that does not come back. No author can know for all time which other mods (or versions) clash with theirs; that belongs in an external database people maintain, if the launcher ever needs one.

## Work (done)

- `LauncherMeta`/`ModScanner`: `dependencies`, `provides`, `receives`.
- `ModDependencies` (problems, enforced order), `ModLibrary.ApplyDependencyOrder`, `ModChannels` (read, merge, problems, provenance for the log), `LoaderManifestBuilder`/`Loader` (second argument), `InjectionScanner.AcceptsFiles`, `LaunchDiagnostics`, tests beside `ModOrderAndConflictTests`.

## Hand-off

Where this stands and what is left, for whoever picks it up next (the receiving mod's own documentation covers its data format).

- **Shipped in 1.0.9** (the current branch): `dependencies`, `provides` / `receives`, the second `InitWithOptions` argument, the "Works with other mods" lines in the details pane (`ModDetails.BuildLinks`, flat `label: value`, nothing shown for a mod that declares none). Mods that use it set `"minLauncherVersion": "1.0.9"` in their `dw2modlauncher.json` (Coherent Research and XL do).
- **mod.json is the game's file.** The launcher reads only keys the game itself reads (matched ignoring case) and writes nothing of its own there; everything launcher-specific lives in `dw2modlauncher.json`. The old `Required` / `Optional` / `Incompatible` / `LoadBefore` / `LoadAfter` readers and the alias key names were removed for that reason.
- **Strings.** The new diagnostics, the `ModDependencies` / `ModChannels` problems and the `BuildLinks` labels are English literals, like the older "files could not be scanned" messages. They need language keys in `Languages/en.json`, `ja.json` and `ru.json`.
- **`LauncherMetaReader.Read` returns null for a `dw2modlauncher.json` it cannot parse**, so a malformed file silently drops its dependencies, provisions and `receives`. The pre-launch check does report invalid JSON in that file (`ValidateJsonFile`); the reader itself should surface the error instead of returning null.
- **Merge limits worth knowing.** Arrays are replaced whole; objects merge field by field, so a later mod cannot replace an entry wholesale (it can change fields or `null` them). If that ever matters, a per-slot "replace" marker is the extension.
- **Idea for another day: a code-to-code interface.** Channels are for data from mods that may have no code. Code mods that want to offer behaviour or live values to each other could use a small shared registry in the loader modelled on `ModStatus` (publish a named object, look it up), formally defined and exposed to the launcher (details pane, diagnostics) the way channels are. Nothing is designed yet.
