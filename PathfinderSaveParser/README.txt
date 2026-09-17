================================================================================
  Pathfinder: Kingmaker Save File Parser  (version 1.17.1, final release)
================================================================================

A tool to extract and analyze character builds, equipment, spellbooks,
inventory, kingdom statistics and settlements from Pathfinder: Kingmaker
save files.

Source and documentation:
  https://github.com/aivanov306/PathfinderKingmakerSaveBuildParser


================================================================================
  HOW TO RUN
================================================================================

WINDOWS
-------
Double-click PathfinderSaveParser.exe, or from a command prompt:
    PathfinderSaveParser.exe

LINUX / macOS
-------------
Make the application executable (first time only):
    chmod +x PathfinderSaveParser

Then run:
    ./PathfinderSaveParser

No .NET installation is required; the release is self-contained.

Optionally pass a folder that contains player.json/party.json or a .zks file:
    PathfinderSaveParser "C:\Path\To\Folder"


================================================================================
  AUTOMATIC SAVE FILE DETECTION
================================================================================

The parser looks for a save in this order:

1. player.json and party.json in the SavedGame/ folder
2. A .zks archive in the SavedGame/ folder (extracted automatically)
3. The game's own save directory (PathfinderSaveLocation in appsettings.json):

   Windows:  %USERPROFILE%\AppData\LocalLow\Owlcat Games\Pathfinder Kingmaker\Saved Games
   Linux:    ~/.config/unity3d/Owlcat Games/Pathfinder Kingmaker/Saved Games
   macOS:    ~/Library/Application Support/unity3d/Owlcat Games/Pathfinder Kingmaker/Saved Games

   The most recently modified save is used unless DefaultSaveFile names one.

No manual extraction needed - just run the parser!


================================================================================
  CONFIGURATION (OPTIONAL)
================================================================================

Edit appsettings.json (next to the executable) to customize behavior.

FILE LOCATION SETTINGS
----------------------
{
  "PathfinderSaveLocation": "path/to/your/saves",
  "DefaultSaveFile": "Auto_1.zks",
  "BPPerTurn": null,
  "CleanSavedGameFolder": true
}

- PathfinderSaveLocation: Game save directory (environment variables allowed)
- DefaultSaveFile: Specific save to use (e.g., "Auto_1.zks", "Manual_3.zks")
  * If specified and exists  -> uses that exact save
  * If specified but missing -> falls back to most recent save
  * If empty                 -> always uses most recent save
- BPPerTurn: Build Points per turn override
  * Save files only store base BP income (excludes buildings/trade bonuses)
  * null (default) -> shows "Unknown" in output
  * a number       -> shows that value
- CleanSavedGameFolder:
  * true  -> previously extracted files in SavedGame/ are deleted on every
             run so the newest save is always re-extracted. Any .zks archive
             you placed in SavedGame/ is kept.
  * false -> whatever is already in SavedGame/ is reused. Use this if you
             copy player.json and party.json into SavedGame/ by hand.


REPORT OPTIONS
--------------
Control what information appears in generated reports:

"ReportOptions": {
  "IncludeStats": true,              // Character ability scores
  "IncludeSkills": true,             // Character skill ranks
  "IncludeRace": true,               // Character race
  "IncludeClass": true,              // Classes, archetypes and levels
  "IncludeEquipment": true,          // All equipment sections
  "IncludeSpellcasting": true,       // Spell slots, known spells, domain spells
  "IncludeLevelHistory": true,       // Level-by-level progression
  "IncludeKingdomStats": true,       // Kingdom statistics
  "IncludeKingdomAdvisors": true,    // Kingdom advisor assignments
  "IncludeInventory": true,          // Personal chest + shared inventory
  "IncludeUnclaimedSettlements": false, // Include unclaimed regions in settlements
  "IncludeActiveWeaponSet": true,    // Show the active weapon set
  "IncludeAllWeaponSets": false,     // Show all 4 weapon sets (active one marked)
  "IncludeArmor": true,              // Equipped armor
  "IncludeAccessories": true,        // Rings, belts, cloaks, etc.
  "ShowEmptySlots": true,            // Display empty equipment slots
  "ShowEnchantments": true,          // Show item enchantments
  "ShowFeatParameters": true,        // Show weapon types / spell schools in feats
  "ShowItemDescriptions": true       // Show item descriptions (inventory + equipment)
}

EXAMPLE: Minimal output (just class info):
  Set IncludeStats, IncludeSkills, IncludeEquipment, IncludeSpellcasting,
  IncludeLevelHistory to false

EXAMPLE: Compact equipment view:
  Set ShowEmptySlots, ShowEnchantments and ShowItemDescriptions to false


CHARACTER OPTIONS
-----------------
Control character display order and visibility:

"CharacterDisplayOrder": ["Melaku", "Regongar", "Harrim", ...]
"ExcludeCharacters": ["Tartuccio"]

- CharacterDisplayOrder: Characters matching these patterns appear first
  * Case-insensitive; a name that starts with or contains the pattern matches
  * Remaining characters appear after, sorted alphabetically
  * Example: "Smilodon" matches "Animal Companion Unit Smilodon"

- ExcludeCharacters: Characters matching these patterns are hidden
  * Useful for hiding temporary companions or unwanted characters
  * Example: "Tartuccio" excludes characters with that name


================================================================================
  MANUAL OPTIONS
================================================================================

You can also place files in the SavedGame/ folder yourself:
- Copy a .zks save archive there (works with CleanSavedGameFolder true or false), or
- Extract a .zks and copy player.json and party.json there
  (set CleanSavedGameFolder to false, otherwise they are deleted on start)


================================================================================
  OUTPUT
================================================================================

Results are saved to the Output/ folder and shown in the console.

TEXT FILES (human-readable):
- kingdom_stats.txt      Kingdom name, alignment, days, gold, BP, unrest,
                         stats with ranks, advisors
- inventory.txt          Personal chest and shared party inventory
                         (equipped items excluded)
- all_characters.txt     Complete builds for the main character, companions
                         and animal companions
- explored_locations.txt All explored map locations
- settlements.txt        Settlements, buildings and artisans by region
- CurrentState.txt       All of the above in one file

JSON FILES (structured data):
- kingdom_stats.json, inventory.json, all_characters.json,
  explored_locations.json, settlements.json
- CurrentState.json      All of the above in one file


================================================================================
  FEATURES
================================================================================

- Character builds: race, alignment, classes/archetypes, abilities, skills
- Level-by-level feat and feature progression with parameters
- Equipment with enchantments: active weapon set (or all 4), armor, accessories
- Equipment slot types ([Fauchard], [Fullplate], [Ring], [Belt], [Note], ...)
- Quick slots (potions, scrolls, wands, rods)
- Item descriptions (771 available, ShowItemDescriptions)
- Spellcasting: caster level, spell slots per day incl. domain slots,
  known spells and domain spells by level
- Kingdom statistics: all 10 stats with ranks, days since founding, gold, BP
- Kingdom advisors: assignments, vacant and locked positions
- Inventory: personal chest + shared party inventory, categorized
- Explored locations and kingdom settlements with buildings and artisans
- Character ordering and exclusion
- Blueprint name resolution: 47,022 names, 2,406 equipment types,
  4,134 blueprint types, 771 descriptions (game version 2.1.4)
- Text and JSON export of everything

NOTE ON STATS AND SKILLS
Save files store base values only. Attributes are shown as base + level-up
points and skills as allocated ranks, without racial, size, class, item or
buff modifiers. The in-game character sheet will show higher numbers.


================================================================================
  TROUBLESHOOTING
================================================================================

Save files not found:
- Check PathfinderSaveLocation in appsettings.json matches your game location
- Or copy a .zks file into the SavedGame/ folder
- Check console output for detailed error messages

Unknown blueprint names (Blueprint_<guid>):
- Database includes blueprints from game version 2.1.4
- Regenerate the blueprint database if using a different game version
  (see the repository README)

Mercenaries (custom hired characters) have not been tested.


================================================================================
  LICENSE & CREDITS
================================================================================

MIT License - free for personal use.
Pathfinder: Kingmaker is owned by Owlcat Games and Paizo Inc.
Blueprint dumps courtesy of https://github.com/jaygumji/ArcemiPathfinderKingmakerTools

This is an unofficial fan tool, not affiliated with Owlcat Games or Paizo Inc.
