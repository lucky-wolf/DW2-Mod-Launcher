# XML patching for mod authors

Change a few values in the game's data **without copying whole entities**. Several mods can patch the same entity and
all of their changes apply.

Requires the DW2 Mod Launcher (the game must be started through it).

## Quick start

1. In your mod folder, create a `patches` folder.
2. Add an XML file there (any name), for example `patches/races.xml`:

```xml
<ArrayOfRace>
  <Race id="0">                                  <!-- the Race whose RaceId is 0 (Human) -->
    <Aggression>1.5</Aggression>                 <!-- set this field -->
    <MainColor><R>255</R><G>40</G></MainColor>   <!-- only R and G change; B and A stay -->
  </Race>
</ArrayOfRace>
```

3. Enable the mod in the launcher and start the game.

The file is a trimmed copy of the game's data: copy an entity out of the game's `data` folder, delete everything you
are not changing, and replace its key element (`<RaceId>0</RaceId>`) with `id="0"` on the entity tag.

Two rules to remember:
- The **root element** says which data you are patching (`ArrayOfRace`, `ArrayOfComponentDefinition`, ...), the same as in the game's files.
- Put patches in **`patches/`**, never in the mod root: root XML files are loaded by the game as full data.

## What you write

Whatever you write **overrides**; whatever you leave out stays as it is. Three attributes pick the target and the action:

| Attribute | Meaning |
|---|---|
| `id="…"` | which entity or list item (matched by its key, see [Keys](#keys)) |
| `index="N"` | which list item, by position. **Starts at 1** (V1, V2, V3 ... as the game shows levels) |
| `op="…"` | `add`, `remove` or `replace`. Without `op` the element just overrides |

Elements always mean "this field". Attributes are removed before the game sees the data.

### Set or change a field
```xml
<Race id="0"><Caution>1.3</Caution></Race>
```
A field that is missing in the data (the data leaves out default values) is created.

### Edit one item of a list
Items with a key are chosen with `id`; items without one (such as component levels) with `index`.
```xml
<ComponentDefinition id="20">
  <ResourcesRequired>
    <ResourceQuantity id="8"><Amount>6</Amount></ResourceQuantity>      <!-- resource 8: amount becomes 6 -->
  </ResourcesRequired>
  <Values>
    <ComponentStats index="2"><WeaponRawDamage>14</WeaponRawDamage></ComponentStats>   <!-- level V2 -->
  </Values>
</ComponentDefinition>
```

### Add a list item
`op="add"` appends the item **exactly as you write it** (fields you leave out get their defaults, so write the stats you
need). If the item has a key, write the key as a normal element. `index="N"` inserts it at position N instead.
```xml
<ComponentStats op="add"><CrewRequirement>5</CrewRequirement><WeaponRawDamage>40</WeaponRawDamage></ComponentStats>
```

### Remove
```xml
<Race id="0">
  <Aggression op="remove"/>                                  <!-- field goes back to its default -->
  <Bonuses><Bonus id="ResearchAll" op="remove"/></Bonuses>   <!-- list item -->
</Race>
<Race id="9" op="remove"/>                                   <!-- whole entity -->
```

### Replace
`op="replace"` rewrites a struct, one list item, or a whole list with exactly what you write (anything left out gets its
default). Inside it, write plain data: no `id`, `index` or `op`.
```xml
<DisplayTextureNames op="replace"><string>Effects/Weapons/GreenLaser1</string></DisplayTextureNames>
<Values op="replace"> ...all levels... </Values>
<ComponentStats index="2" op="replace"> ...a new V2... </ComponentStats>
```
(Entities themselves cannot be replaced by a patch; use a normal data file for that.)

### Lists of plain values (`short`, `string`, `float`)
These items have no key, so you say what to do:
```xml
<AllowableGovernmentIds><short op="add">9</short></AllowableGovernmentIds>               <!-- add -->
<AlternateFlagFilenames><string op="remove">UserInterface/Flags/Human_6</string></AlternateFlagFilenames>   <!-- remove by value -->
<IncomeFactors><float index="4">1.5</float></IncomeFactors>                               <!-- set the 4th -->
<PreferredGovernmentIds op="replace"><short>2</short><short>3</short></PreferredGovernmentIds>   <!-- whole list -->
```
Some fields are lists that must stay in step (for example `TreatyLevelModifierTypes` and `TreatyLevelModifierValues`):
change both together with `op="replace"`.

## Keys

`id` is matched against the entity's key field:

| Data | Key |
|---|---|
| Race | `RaceId` |
| ComponentDefinition | `ComponentId` |
| ResearchProjectDefinition | `ResearchProjectId` |
| ShipHull | `ShipHullId` |
| Government, Resource, OrbType, Artifact, TroopDefinition, ... | `GovernmentId`, `ResourceId`, `OrbTypeId`, `ArtifactId`, `TroopDefinitionId` (always `<Type>Id`) |
| GameEvent | `Name` (`id="Home Ruin Generation (Haakonish)"`) |
| TourItem | `Title` |

Common keyed list items: `ResourceQuantity` (`ResourceId`), `Component` (`ComponentId`), `ComponentBay` (`ComponentBayId`),
`Bonus` (`Type`), `RaceFactor` (`RaceId`), `OrbTypeFactor` (`OrbTypeId`). Not keyed, so use `index`:
`ComponentStats`, `GameEventAction`, `GameEventCondition`, `RunningLight`, `ResearchPath`, `ShipHullReference`.

## Good to know

- **Order.** Mods apply in launcher load order; inside a mod, patch files by name, top to bottom. A later patch sees the
  result of earlier ones (after you add a level, `index="5"` can address it).
- **Positions shift.** `index` counts the list as it is when your patch runs. Prefer `id` where an item has a key.
- **Load order decides what a patch touches.** A patch applies to the game's own data and to the data files of its own mod and
  of the mods loaded **before** it. If a mod loaded after yours defines the same entity in a normal data file, that definition
  replaces the result, so your patch leaves it alone (as it would have been overwritten anyway). To change such an entity,
  load the patch's mod after the one that defines it. If several data files define the same entity, the patch applies to all
  of those it may touch, so it works on entities added by other mods too.
- **New levels** of a component also need a research project that unlocks them (patch `ResearchProjectDefinition`).
- **File paths** (textures, sounds) are not checked; a wrong path fails when the game loads the asset. Ship your assets in the mod.
- Not supported: patching "every Rail Gun" at once, arithmetic like "+20%", creating whole new entities (use normal data files).

## When the entity may be absent

A patch whose entity no loaded data defines (`Race id=99 is not defined by any loaded ...`) is an **error** by default: it counts as
skipped and the in-game status line shows the amber patch warning. Often that is exactly wrong. A translation of the base game
patches entities another mod (XL, say) has dropped, and that is normal, not a mistake. Say what it means with `onMissing`, one of:

- `error`: skipped, counted, flagged in the game (the default).
- `warning`: logged as a warning, nothing counted as skipped.
- `info`: logged as info only; the patch simply had nothing to translate.

Three places, the most specific wins: on the entity (`<ShipHull id="1323" onMissing="info">`), on the file's root element
(`<ArrayOfShipHull onMissing="info">`), and for the whole mod in `dw2modlauncher.json` (`"patchMissing": "info"`). The launcher's
translation shortcut writes `"patchMissing": "info"` into every translation mod it creates. It covers an entity no data defines, and a
list item or plain value the patch addresses by `id` or by value that the entity does not have (`BonusRange id=ColonyDefense: no such
item`, after another mod dropped that item); the setting is the one of the entity it sits in. A wrong field name, a bad `id` syntax, an
ambiguous `id` or an `index` beyond the list is still an error: those are mistakes in the patch, not data that is absent. A value that is not one of the three is reported, never guessed.

## When something does not work

A problem never stops the game from loading: the faulty item is skipped, everything else still applies, and the cause is
written to **`dw2modlauncher-patches.log`** (in the launcher's log folder: Settings > Log Folder, blank = the game's `data/Logs`, beside `dw2modlauncher.log`). Each line has the file and line number:

```
patches/races.xml:5: error: <Race> has no field 'Agression' - did you mean 'Aggression'?
patches/races.xml:9: error: Race id=99 is not defined by any loaded ArrayOfRace file (a mod may have replaced it) (has: 0, 1, 2, ...) - did you mean '9'?
patches/races.xml:12: error: <Bonus> is a list item of <Bonuses>; say which one: id="Type value", index="N" or op="add"
patches/races.xml:14: error: Race id=3 > PreferredGovernmentIds > short index=9: list has 1 item(s) (valid: 1..1)
patches/races.xml: 9 applied, 0 unchanged, 5 skipped
```

An entity that is missing under `onMissing="warning"` or `"info"` is logged as `warning:` or `info:` instead of `error:` and is not counted in the `skipped` tally.

Every change that was applied is logged as `old -> new`, so you can confirm what happened. "unchanged" means the value was
already what you wrote. The usual causes of a patch that "does nothing": a typo in a field name, the wrong `id`, the file
sitting outside `patches/`, or the mod not enabled in the launcher.

## Translating the game: the Localization Mod shortcut

In the launcher, **Create Mod... > Localization Mod** asks for a language and creates a mod whose `patches` folder already
holds all player-visible text of the game (and of your enabled mods) as patch files that mirror the data files:
`Races.xml`, `Races_Atuuk.xml`, `GameEvents_Zenox.xml`, `ArmyTemplates.xml`, ... An entity appears only in the file whose
definition wins in the game, so you translate each text once. If two folders contribute a file of the same name, each goes
into a subfolder named after its folder (`patches/data/Races.xml`, `patches/SomeMod/Races.xml`):

```xml
<Race id="0">
  <Name>Human</Name>
  <Description>The Humans are ...</Description>
</Race>
```

Translate the text in place and keep every `id="..."` and `index="..."` exactly as it is: they say which entity or
list item the text belongs to. Delete anything you do not want to translate. Only display text is collected; identifiers
(a game event's `Name`, which is its key, and fields that refer to other entities by name) are never touched.

**Why a translation made this way keeps working.** The shortcut works for the base game and for any one mod or several
mods at once, and the result is an ordinary patch mod (see above), so it holds only the translatable strings, each addressed
by its key. At load time the patches are applied in load order to the XML as it is read, and each one overwrites only the
field it names. Everything else in the game's or the mods' files is left as it is. So when the game or a mod later changes,
adds or removes other data, or changes the English text of a line you did not translate, the translation neither breaks nor
needs regenerating; only a line whose entity was removed or whose English text you want to follow needs a look. The shortcut
sets `"patchMissing": "info"` in the new mod (see [When the entity may be absent](#when-the-entity-may-be-absent)), so a patch
for an entity that is not loaded (another mod replaced it, or an optional mod is not installed) is logged as information and does
not count as a skipped patch. Set it on any translation of a base game or of optional mods. Leave it off for a translation of a mod
that is always loaded with it, so that an entity that mod removed shows up as the stale translation it is. To pick up newly added
text, run the shortcut again and keep only the new entries.

The interface and other plain-text strings live in `.txt` files. The shortcut copies them into the mod folder, each line
`KEY ;text`: translate only the text after the semicolon and leave the key alone.

**The language suffix means merging.** The game loads every `GameText*.txt` and merges them, so the shortcut names the
translated `GameText.txt` `GameText_<code>.txt` (and a mod's `GameText_XL.txt` `GameText_XL_<code>.txt`). Keep the suffix on every
GameText file of a translation: a file with the same name as the game's or another mod's replaces that whole file instead of
adding to it, and every key you did not translate then disappears instead of showing in English. The files that replace on purpose
keep their plain names: `SystemNames.txt` (a list of names, not text to merge: yours replaces the game's), `dialog/*.txt` and
`Galactopedia/**/*.txt` (the game finds them by path or title). The game reads `Hints.txt`, `dialog/*.txt` and
`Galactopedia/**/*.txt` straight from its data folder, so the launcher's loader serves your copies instead (logged in
`dw2modlauncher-textfiles.log` in the log folder). The last mod in load order wins for each file. A mod that declares its
`"language"` (say `ja`) should name its hints `Hints_ja.txt`, like `GameText_ja.txt`; the loader serves that as `Hints.txt`, looking
for it first and falling back on the plain `Hints.txt`. A `Hints_` file of any other language is not read.

**File conflicts.** The launcher's conflict check compares the files of enabled mods. A text file that exactly one mod
declaring a `"language"` shares with mods that declare none (`SystemNames.txt`, say) is that mod translating it, so it is not
reported. Two language mods shipping the same file, or text files shared only by mods without a language, still are.

**Galactopedia articles.** Each article is a `.txt` file in `Galactopedia/GameConcepts` or `Galactopedia/GameScreens`, and the
file name (without `.txt`) is the article's title in the game. Any mod can add articles by putting files there; a file with the
same name as an earlier one (the game's or another mod's) replaces it. A translation mod can rename the files to translated
titles, and then it should drop the game's English articles by adding this to `dw2modlauncher.json` (the Localization Mod shortcut
does this for you):

```json
{ "galactopedia": "replace" }
```

The game also opens some articles by a title from `GameText.txt` (for example the one for the key `Getting Started`), so name
such a file exactly like the translation of that key, or the game will not find it (the loader logs `no Galactopedia article is
titled '...'` in `dw2modlauncher-textfiles.log`).

If a title has a translation in `GameText.txt` (the same key), the loader also finds the article, and the tutorial tour with that title,
when the game asks for the translated title and the data still has the English one. Tours and articles whose title has no
`GameText.txt` key are only found by their exact title.

Not translatable this way: the introduction text shown when a game starts ("Our faction is known as the ...") is built from
English fragments inside the game's code, so no text file reaches it.

### Declaring the language

Add `"language": "<code>"` to the mod's `dw2modlauncher.json` (the code of a launcher language pack, such as `ru` or `ja`) and the launcher's in-game widget and Mods menu speak that language while the mod is enabled. The Localization Mod shortcut writes it for you when the language you type matches a pack, together with
`"patchMissing": "info"`. Declaring a language also makes `Hints_<code>.txt` work and keeps the mod's translated text files out of the
file-conflict report (above). See [Mod Status Line.md](Mod%20Status%20Line.md).

### Fonts for non-Latin languages

The game's default font has no Cyrillic, CJK and similar glyphs, and the game only uses another font when it is started with
`--font <BundleName>`. A localization mod can bring its own font bundle and let the launcher do the rest:

1. Put the font bundle files in the mod folder (`RussianFont.bundle` and the hashed `RussianFont.<hash>.bundle` next to it).
   Listing the bundle in `mod.json` is not needed for the font.
2. Add a `dw2modlauncher.json` next to `mod.json`:
   ```json
   { "font": "RussianFont" }
   ```

When the mod is enabled, the launcher starts the game with `--font RussianFont` and the loader makes the game find the bundle in the
mod folder (the game itself only looks in `data/db/bundles`). The name may contain only letters, digits, `_` and `-`. If several
enabled mods declare a font, the last one in load order is used (the launcher warns before launch about the ones it replaces).
A font whose `Name.bundle` is not in the mod folder is ignored, with a warning, instead of starting the game with a `--font` it cannot find.

If one of the loader's features cannot install (for example after a game update), the in-game status line shows a red
"Mod Launcher (loader)" entry, and XML patch problems are summarized there as an amber warning (never red, since the game plays on without the skipped items); details are in the log files.
