# Changelog

All notable changes to the Pathfinder: Kingmaker Save File Parser. Versions follow the `<Version>` element in `PathfinderSaveParser/PathfinderSaveParser.csproj`. Only 1.2.0 and 1.17.1 were published as GitHub releases; the versions in between were tagged in commit messages only.

## [1.17.1] - 2026-09-17 (final release)

- All projects retargeted from .NET 8 to .NET 10 (LTS). Release archives remain self-contained, so nothing changes for users of the prebuilt binaries.
- `CleanSavedGameFolder` no longer deletes `.zks` archives placed in `SavedGame/`; it now removes only previously extracted files, so a manually supplied archive is re-extracted on every run instead of being wiped.
- Usage message corrected: the optional command-line argument is a folder, not a `.zks` file.
- `scripts/build-releases.ps1` reads the version from the project file, omits `.pdb` files from archives, and lists the archives it produced.
- Removed a stale project reference to `SavedGame/README.txt` (the file was deleted in 1.11.1).
- `appsettings.json` now lists `IncludeSkills` explicitly.
- Documentation overhaul: README rewritten to match the current output and options, end-user `README.txt` and test README updated, this changelog added.

## [1.17.0] - 2026-03-07

- Spellbooks show domain spell slots (`2 slots + 1 domain slot`) and a separate `Domain Spells` list.
- 2026-03-31: spell slot counting simplified; unused specialist-wizard checks removed.

## [1.16.8] - 2026-02-24

- New `CleanSavedGameFolder` setting to re-extract the newest save on every run.
- Improved character name handling.

## [1.16.7] - 2026-02-22

- Fixed feature parameter handling in the level-by-level history.
- Domain spells are distinguished from regular known spells; duplicate spells removed.
- Inventory and spellbook parsers restructured.

## [1.16.5] – [1.16.6] - 2026-01-31

- Equipment shows only the active weapon set by default; `IncludeAllWeaponSets` prints all four.
- `ShowItemDescriptions` now also applies to equipped items.

## [1.16.3] – [1.16.4] - 2026-01-31

- Character alignment added to text and JSON output.
- Domain slot handling in spellbooks.
- Character parsing and text generation refactored (`FormatCharacter` is the single formatting path).

## [1.16.1] - 2026-01-14

- `CharacterDisplayOrder` matching prefers `StartsWith`, then `Contains`.

## [1.16.0] - 2026-01-13

- In-game display names extracted from blueprint JSON: 2,362 item names, 3,720 spell/ability names, 212 enchantment names, 244 location names.
- 771 item descriptions, shown with the new `ShowItemDescriptions` option.

## [1.14.7] – [1.15.0] - 2026-01-13

- `ItemCategorizationService` centralises Weapons / Armor / Accessories / Usables / Other detection.
- Accessory slot types shown in brackets (`[Ring]`, `[Wrist]`, `[Head]`, `[Neck]`, `[Belt]`, `[Shoulders]`, `[Gloves]`, `[Feet]`); notes shown as `[Note]`.

## [1.14.0] – [1.14.6] - 2026-01-04 to 2026-01-10

- xUnit test project added.
- All four weapon sets parsed with the active set marked.
- Enchantments parsed for shared party inventory (`m_Enchantments.m_Facts[]`).
- Spell slots per day, special spells, kingdom days since founding.
- Better inventory and armor type parsing; level-progression parameters.

## [1.13.0] – [1.13.3] - 2026-01-03 to 2026-01-04

- Game time and artisan details (unlocks, tiers, production, history) in settlements.
- Advisor status (`Assigned` / `Vacant` / `Locked`).
- `BPPerTurn` override for Build Points per turn.
- Error logging for shared inventory items that fail to parse.

## [1.12.0] - 2026-01-03

- Enchantments on inventory items.
- `TextFileGenerator` and `JsonFileGenerator` services; combined `CurrentState.txt`.

## [1.11.0] – [1.11.2] - 2026-01-02

- Quick slots (potions, scrolls, wands, rods).
- Skill detection improvements.

## [1.10.0] – [1.10.2] - 2026-01-01 to 2026-01-02

- Explored locations and settlements in text and JSON output.
- Equipment parsing improvements; code restructuring.

## [1.9.0] - 2026-01-01

- Character skills with `IncludeSkills` option.

## [1.8.0] - 2025-12-31

- Inventory report: personal chest and shared party inventory.

## [1.7.0] - 2025-12-31

- Single `all_characters` report, party gold, `CharacterDisplayOrder` and `ExcludeCharacters`.

## [1.3.0] – [1.6.0] - 2025-12-26

- `ReportOptions` configuration section.
- Spellcasting (spell slots and known spells).
- Equipment type display and database details.
- Kingdom advisors.

## [1.2.1] - 2025-12-26

- Feat parameters in the level history.

## [1.2.0] - 2025-12-26 (GitHub release)

- Automatic `.zks` extraction with three-tier save discovery (`SavedGame/` JSON, `SavedGame/` archive, game save directory).
- `appsettings.json` with `PathfinderSaveLocation` and `DefaultSaveFile`.
- Self-contained builds for Windows, Linux and macOS (`scripts/build-releases.ps1`).

## [1.1.0] - 2025-12-25

- Equipment parsing with empty-slot handling.

## [1.0.0] - 2025-12-25

- Initial version: character builds (race, classes, level history) and kingdom statistics from extracted `player.json` / `party.json`.
