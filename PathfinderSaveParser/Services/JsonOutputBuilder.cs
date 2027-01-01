using PathfinderSaveParser.Models;
using Newtonsoft.Json.Linq;

namespace PathfinderSaveParser.Services;

/// <summary>
/// Converts parsed data to JSON format for structured output.
/// Delegates parsing to specialized services to avoid duplication.
/// </summary>
public class JsonOutputBuilder
{
    private readonly BlueprintLookupService _blueprintLookup;
    private readonly RefResolver _resolver;
    private readonly ReportOptions _options;
    private readonly ItemCategorizationService _categorization;
    private readonly EnhancedCharacterParser _characterParser;
    private readonly InventoryParser _inventoryParser;
    private readonly string? _mainCharacterUniqueId;

    public JsonOutputBuilder(BlueprintLookupService blueprintLookup, RefResolver? resolver = null, ReportOptions? options = null, string? mainCharacterUniqueId = null)
    {
        _blueprintLookup = blueprintLookup;
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _options = options ?? new ReportOptions();
        _categorization = new ItemCategorizationService();
        _characterParser = new EnhancedCharacterParser(blueprintLookup, _resolver, _options, mainCharacterUniqueId);
        _inventoryParser = new InventoryParser(blueprintLookup, _categorization, _resolver, _options);
        _mainCharacterUniqueId = mainCharacterUniqueId;
    }

    public KingdomStatsJson? BuildKingdomJson(Kingdom? kingdom, int money, string? gameTime, int? bpPerTurnOverride)
    {
        if (kingdom == null) return null;

        var json = new KingdomStatsJson
        {
            Name = kingdom.KingdomName,
            Alignment = kingdom.Alignment,
            KingdomDays = kingdom.CurrentDay,
            Gold = money,
            BuildPoints = kingdom.BuildPoints,
            BuildPointsPerTurn = bpPerTurnOverride,
            UnrestLevel = kingdom.Unrest,
            Stats = new List<KingdomStatJson>(),
            Advisors = new List<AdvisorJson>()
        };

        // Add kingdom stats
        if (kingdom.Stats?.Stats != null)
        {
            foreach (var stat in kingdom.Stats.Stats)
            {
                json.Stats.Add(new KingdomStatJson
                {
                    Type = stat.Type,
                    Value = stat.Value,
                    Rank = stat.Rank
                });
            }
        }

        // Add advisors
        if (kingdom.Leaders != null)
        {
            foreach (var leader in kingdom.Leaders)
            {
                var advisorName = leader.LeaderSelection?.Blueprint != null
                    ? _blueprintLookup.GetName(leader.LeaderSelection.Blueprint)
                    : null;

                var status = advisorName != null ? "Assigned" :
                    IsPositionAvailable(leader.Type, kingdom) ? "Vacant" : "Locked";

                json.Advisors.Add(new AdvisorJson
                {
                    Position = FormatPositionName(leader.Type),
                    Advisor = advisorName,
                    Status = status
                });
            }
        }

        return json;
    }

    public InventoryJson BuildInventoryJson(ItemCollection? personalChest, JToken? partyJson)
    {
        // Delegate to InventoryParser (single source of truth for inventory parsing)
        return _inventoryParser.ParseData(personalChest, partyJson);
    }

    private bool IsPositionAvailable(string? positionType, Kingdom kingdom)
    {
        if (string.IsNullOrEmpty(positionType) || kingdom.Stats?.Stats == null)
            return true;

        var requirements = new Dictionary<string, (string statType, int minRank, int minValue)>
        {
            { "GrandDiplomat", ("Community", 3, 60) },
            { "Warden", ("Military", 3, 60) },
            { "Magister", ("Arcane", 3, 60) },
            { "Curator", ("Loyalty", 3, 60) },
            { "Spymaster", ("Relations", 3, 60) }
        };

        if (!requirements.TryGetValue(positionType, out var req))
            return true;

        var stat = kingdom.Stats.Stats.FirstOrDefault(s => s.Type == req.statType);
        return stat != null && stat.Rank >= req.minRank && stat.Value >= req.minValue;
    }

    internal static string? FormatPositionName(string? position)
    {
        if (string.IsNullOrEmpty(position)) return position;
        if (position == "Spymaster") return "Minister";
        return System.Text.RegularExpressions.Regex.Replace(position, "([a-z])([A-Z])", "$1 $2");
    }

    public List<string> BuildExploredLocationsJson(GlobalMap? globalMap)
    {
        var exploredLocations = new List<string>();
        
        if (globalMap?.Locations == null) return exploredLocations;

        foreach (var locationEntry in globalMap.Locations)
        {
            if (locationEntry.Value?.IsExplored == true && !string.IsNullOrEmpty(locationEntry.Value.Blueprint))
            {
                var locationName = _blueprintLookup.GetName(locationEntry.Value.Blueprint);
                if (!string.IsNullOrEmpty(locationName) && locationName != "None")
                {
                    exploredLocations.Add(locationName);
                }
            }
        }

        return exploredLocations.OrderBy(l => l).ToList();
    }

    public List<SettlementJson> BuildSettlementsJson(Kingdom? kingdom)
    {
        var settlements = new List<SettlementJson>();
        
        if (kingdom?.Regions == null) return settlements;

        foreach (var region in kingdom.Regions)
        {
            if (region.Settlement != null)
            {
                // Skip unclaimed regions unless explicitly requested
                if (!region.IsClaimed && !_options.IncludeUnclaimedSettlements)
                    continue;

                var regionName = _blueprintLookup.GetName(region.Blueprint ?? "");
                if (string.IsNullOrEmpty(regionName) || regionName == "None")
                    continue;

                var buildings = new List<string>();
                if (region.Settlement.Buildings?.Facts != null)
                {
                    foreach (var building in region.Settlement.Buildings.Facts)
                    {
                        if (building.IsFinished && !string.IsNullOrEmpty(building.Blueprint))
                        {
                            var buildingName = _blueprintLookup.GetName(building.Blueprint);
                            if (!string.IsNullOrEmpty(buildingName) && buildingName != "None")
                            {
                                buildings.Add(buildingName);
                            }
                        }
                    }
                }

                settlements.Add(new SettlementJson
                {
                    RegionName = regionName,
                    SettlementName = region.Settlement.Name,
                    Level = region.Settlement.Level,
                    IsClaimed = region.IsClaimed,
                    Buildings = buildings.OrderBy(b => b).ToList(),
                    Artisans = region.IsClaimed ? BuildArtisansJson(region.Artisans) : null
                });
            }
        }

        return settlements.OrderBy(s => s.RegionName).ToList();
    }

    public List<CharacterJson> BuildCharactersJson(JToken? partyJson)
    {
        var characters = new List<CharacterJson>();
        
        if (partyJson == null || _resolver == null) return characters;

        var units = partyJson["m_EntityData"];
        if (units == null) return characters;

        foreach (var rawUnit in units)
        {
            try
            {
                var character = ParseSingleCharacterJson(rawUnit);
                if (character != null)
                {
                    // Apply ReportOptions filtering
                    if (!_options.IncludeStats) character.Attributes = null;
                    if (!_options.IncludeSkills) character.Skills = null;
                    if (!_options.IncludeRace) character.Race = null;
                    if (!_options.IncludeClass) character.Classes = null;
                    if (!_options.IncludeEquipment) character.Equipment = null;
                    if (!_options.IncludeSpellcasting) character.Spellbooks = null;
                    if (!_options.IncludeLevelHistory) character.LevelProgression = null;
                    
                    characters.Add(character);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Warning: Failed to parse character for JSON: {ex.Message}");
            }
        }

        return characters;
    }

    private CharacterJson? ParseSingleCharacterJson(JToken rawUnit)
    {
        // Delegate to CharacterParser which now has a ParseData method
        return _characterParser.ParseData(rawUnit);
    }

    internal List<ArtisanJson>? BuildArtisansJson(List<Artisan>? artisans)
    {
        if (artisans == null || artisans.Count == 0) return null;

        var result = new List<ArtisanJson>();
        foreach (var artisan in artisans)
        {
            if (string.IsNullOrEmpty(artisan.Blueprint)) continue;

            var artisanName = _blueprintLookup.GetName(artisan.Blueprint);
            if (string.IsNullOrEmpty(artisanName) || artisanName == artisan.Blueprint) continue;

            // Build previous items with type and enchantments
            var previousItems = new List<ArtisanItemJson>();
            if (artisan.PreviousItems != null)
            {
                foreach (var itemBlueprint in artisan.PreviousItems)
                {
                    var item = BuildArtisanItem(itemBlueprint);
                    if (item != null) previousItems.Add(item);
                }
            }

            // Build current production with type and enchantments
            var currentProduction = new List<ArtisanItemJson>();
            if (artisan.CurrentProduction != null)
            {
                foreach (var itemBlueprint in artisan.CurrentProduction)
                {
                    var item = BuildArtisanItem(itemBlueprint);
                    if (item != null) currentProduction.Add(item);
                }
            }

            // Count unlocked tiers
            int tiersUnlocked = artisan.TiersUnlocked?.Count(t => t) ?? 0;

            // Get help project event name if exists
            string? helpProjectEvent = null;
            if (!string.IsNullOrEmpty(artisan.HelpProjectEvent))
            {
                helpProjectEvent = _blueprintLookup.GetName(artisan.HelpProjectEvent);
                if (helpProjectEvent == artisan.HelpProjectEvent)
                    helpProjectEvent = null; // Don't show if name wasn't resolved
            }

            result.Add(new ArtisanJson
            {
                Name = artisanName,
                ProductionStartedOn = artisan.ProductionStartedOn,
                ProductionEndsOn = artisan.ProductionEndsOn,
                BuildingUnlocked = artisan.BuildingUnlocked,
                TiersUnlocked = tiersUnlocked,
                HelpProjectEvent = helpProjectEvent,
                PreviousItems = previousItems.Count > 0 ? previousItems : null,
                CurrentProduction = currentProduction.Count > 0 ? currentProduction : null
            });
        }

        return result.Count > 0 ? result : null;
    }

    private ArtisanItemJson? BuildArtisanItem(string itemBlueprint)
    {
        if (string.IsNullOrEmpty(itemBlueprint)) return null;

        var itemName = _blueprintLookup.GetName(itemBlueprint);
        if (string.IsNullOrEmpty(itemName) || itemName == itemBlueprint) return null;

        var itemType = _blueprintLookup.GetEquipmentType(itemBlueprint);

        return new ArtisanItemJson
        {
            Name = itemName,
            Type = itemType,
            Enchantments = null // Artisan items are blueprints, not instances, so no enchantment data
        };
    }
}
