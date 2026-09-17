# PathfinderSaveParser.Tests

Unit and integration tests for the Pathfinder: Kingmaker Save File Parser.

**102 tests** in 7 files (xUnit 2.5.3, Moq 4.20.72, Newtonsoft.Json). All pass on the final release (1.17.1).

## Running Tests

```bash
# Run all tests
dotnet test

# Run with detailed output
dotnet test --logger "console;verbosity=normal"

# Run one test class
dotnet test --filter "FullyQualifiedName~JsonOutputBuilderEnchantmentTests"

# Run with code coverage
dotnet test --collect:"XPlat Code Coverage"
```

## Test Structure

### Models (`Models/JsonOutputModelsTests.cs`)
Initialization and property validation of the JSON output models:
`InventoryItemJson`, `WeaponSetJson`, `EquipmentJson`, `CharacterJson`, `KingdomStatsJson` (including kingdom days), `InventoryCollectionJson`, `CurrentStateJson`.

### Services

#### `Services/BlueprintLookupTests.cs`
Blueprint GUID to name resolution:
- Unknown blueprints return a generic `Blueprint_<guid>` name
- Null/empty input returns `Unknown`
- Unknown equipment types return null
- Constructor loads the database
- Uses an xUnit class fixture so the 3.7 MB database is loaded once for the whole class

#### `Services/CharacterParserTests.cs`
`EnhancedCharacterParser.FormatCharacter`:
- Includes the SPELLCASTING section when formatted spellcasting text is present
- Omits the section when spellcasting is null or empty
- `CharacterJson` exposes `FormattedSpellcasting`

#### `Services/ItemCategorizationTests.cs`
`ItemCategorizationService` (theory-driven):
- Category from blueprint type (`BlueprintItemWeapon` → Weapons, …)
- Category from save-file `$type`, case-insensitive, with null/empty/unknown handling
- Name-based fallbacks for weapons, armor, accessories (word-boundary matching) and usables
- Equipment-type checks for weapons and armor

#### `Services/JsonOutputBuilderEnchantmentTests.cs`
Enchantment parsing edge cases that once made items disappear from the inventory:
- `null` enchantments, empty `JArray`, populated `JArray`, nested `m_Enchantments`
- `JValue` enchantments (the original bug) are skipped without exceptions
- Negative slot indices are skipped; item counts default correctly
- Shared party inventory: `m_Enchantments.m_Facts[]` parsing, null and empty facts, `JValue` entries, `Blueprint` (not `m_Blueprint`) field

#### `Services/TextFileGeneratorTests.cs`
Text formatting:
- Equipment slots with null, name, type and enchantments
- Weapon sets: all four sets, active-set indicator, both hands, empty off-hand
- Inventory items with enchantments and stack counts

### Integration (`Integration/CompleteWorkflowTests.cs`)
End-to-end scenarios built from real save data:
- `CharacterWithMultipleWeaponSets_ShouldTrackActiveSet` (Ekun's weapon sets)
- `InventoryWithMixedItems_ShouldCategorizeProperly` (Acid Flask x17, Alchemist's Fire x15 …)
- `CompleteCharacterData_ShouldHaveAllRequiredFields`
- `KingdomState_ShouldTrackAllStats`
- `CurrentStateJson_ShouldContainCompleteGameState`
- `WeaponSetSwitching_ShouldUpdateActiveIndex`
- `SharedInventory_WithEnchantedWeapon_ShouldParseEnchantments` (Gift of Death: Enhancement 2, Unholy, Against Helpless +2)
- `PersonalChest_AndSharedInventory_BothSupportEnchantments`

## Notes

- `BlueprintLookupTests` use the real `blueprint_database.json` (47,022 names), copied to the test output by the project reference.
- The enchantment tests document the three shapes enchantments take in save files: `null`, a `JValue` string, or a `JArray` of objects (shared inventory wraps them in `m_Enchantments.m_Facts[]`).
- Moq is referenced but the current tests do not need mocks; parsers are exercised with hand-built `JObject` inputs.
