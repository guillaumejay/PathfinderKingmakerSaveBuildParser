using System.Globalization;
using System.IO.Compression;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using PathfinderSaveParser.Models;

namespace PathfinderSaveParser.Services;

public sealed class AiExport
{
    private readonly JObject _player;
    private readonly JObject _party;
    private readonly BlueprintLookupService _names;
    private readonly RefResolver _playerRefs;
    private readonly RefResolver _partyRefs;

    private AiExport(JObject player, JObject party, BlueprintLookupService names)
    {
        _player = player;
        _party = party;
        _names = names;
        _playerRefs = new RefResolver(player);
        _partyRefs = new RefResolver(party);
    }

    public static async Task<string> WriteAsync(string savePath, string outputDirectory, string? language = null)
    {
        var modified = new DateTimeOffset(File.GetLastWriteTime(savePath));
        // Read from a copy, without locking the save, so the game can overwrite it at any time.
        using var copy = new MemoryStream();
        using (var file = new FileStream(savePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            copy.Capacity = (int)file.Length;
            await file.CopyToAsync(copy);
        }
        using var archive = new ZipArchive(copy, ZipArchiveMode.Read);
        var export = new AiExport(Read(archive, "player.json"), Read(archive, "party.json"), new BlueprintLookupService());
        var header = archive.GetEntry("header.json") == null ? null : Read(archive, "header.json");
        var report = export.Build(Path.GetFileName(savePath), modified, header, archive, new SpellNames(language));
        var json = JsonConvert.SerializeObject(report, Formatting.None, new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore,
            ContractResolver = new CamelCasePropertyNamesContractResolver()
        });

        Directory.CreateDirectory(outputDirectory);
        var destination = Path.Combine(outputDirectory, "Kingmaker-AI.json");
        var temporary = Path.Combine(outputDirectory, $".{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(temporary, json);
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
        return destination;
    }

    private static JObject Read(ZipArchive archive, string name)
    {
        var entry = archive.GetEntry(name) ?? throw new InvalidDataException($"Missing {name} in the save.");
        return Read(entry);
    }

    private static JObject Read(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        using var json = new JsonTextReader(reader) { DateParseHandling = DateParseHandling.None };
        return JObject.Load(json);
    }

    private object Build(string file, DateTimeOffset modified, JObject? header, ZipArchive archive, SpellNames spells)
    {
        var save = _player.ToObject<PlayerSaveFile>() ?? throw new InvalidDataException("Invalid player.json.");
        // Only skips the formatted spell text; the structured spellbooks are always parsed.
        var options = new ReportOptions { IncludeSpellcasting = false };
        var builder = new JsonOutputBuilder(_names, _partyRefs, options);
        // Without a main character ID, the parser reports everyone's current alignment instead of the starting one.
        var characterParser = new EnhancedCharacterParser(_names, _partyRefs, options);
        var kingdom = Object(_player["Kingdom"], _playerRefs);
        var map = Object(_player["m_GlobalMap"], _playerRefs);
        var position = Object(map?["PartyPosition"], _playerRefs);
        var difficulty = Object(_player["Difficulty"], _playerRefs);
        var settings = Items(Object(_player["UISettings"], _playerRefs)?["SettingsList"], _playerRefs);
        var active = MemberIds("PartyCharacters");
        var remote = MemberIds("RemoteCompanions");
        var detached = MemberIds("DetachedPartyCharacters");
        var former = MemberIds("ExCompanions");
        var units = Items(_party["m_EntityData"], _partyRefs)
            .Where(unit => Text(unit["UniqueId"]) != null)
            .ToLookup(unit => Text(unit["UniqueId"])!);

        var characters = units.Select(group =>
        {
            var id = group.Key;
            var roster = active.Contains(id) ? "active" : detached.Contains(id) ? "detached" :
                remote.Contains(id) ? "reserve" : former.Contains(id) ? "former" : null;
            return Character(group.First(), characterParser, roster);
        }).OfType<object>().ToArray();

        return new
        {
            version = 1,
            save = new
            {
                file,
                fileModifiedAt = modified.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
                label = Text(header?["Name"]),
                area = Text(header?["AreaNameOverride"]) ?? Name(_player["CurrentArea"]),
                elapsedGameTime = Text(_player["GameTime"]),
                chapter = Text(_player["Chapter"]),
                difficulty = new
                {
                    preset = Name(difficulty?["Blueprint"]),
                    settings = settings
                        .Where(entry => DifficultySettings.Contains(Text(entry["Key"])) && Text(entry["Value"]) != null)
                        .Select(entry => new { key = Text(entry["Key"]), value = Text(entry["Value"]) })
                }
            },
            quests = Items(Object(_player["m_QuestBook"], _playerRefs)?["PersistentQuests"], _playerRefs).Select(quest => new
            {
                name = Name(quest["Blueprint"]),
                status = Text(quest["m_State"]),
                objectives = Items(quest["PersistentObjectives"], _playerRefs)
                    // The game also flags objectives that have not been given yet as visible.
                    .Where(objective => Flag(objective["m_IsVisible"]) == true && Text(objective["m_State"]) != "None")
                    .OrderBy(objective => Number(objective["Order"]))
                    .Select(objective => new
                    {
                        name = Name(objective["Blueprint"]),
                        status = Text(objective["m_State"]),
                        startedAtGameTime = Text(objective["m_ObjectiveStartTime"])
                    })
            }),
            kingdom = kingdom == null ? null : BuildKingdom(kingdom, save, builder),
            activeParty = active,
            unresolvedPartyMembers = active.Concat(remote).Concat(detached).Distinct().Where(id => !units.Contains(id)),
            characters,
            spellNames = new { language = spells.Language, names = LocalizedSpells(spells) },
            inventory = builder.BuildInventoryJson(save.SharedStash, _party),
            areaLoot = BuildAreaLoot(archive, Text(_player["CurrentArea"]) ?? Text(header?["Area"])),
            map = new
            {
                lastLocation = MapLocation(map, map?["LastLocation"]),
                location = MapLocation(map, position?["Location"]),
                edge = Text(position?["Edge"]),
                edgePosition = Text(position?["Edge"]) == null ? null : position?["EdgePosition"]?.Value<double?>(),
                explored = builder.BuildExploredLocationsJson(save.GlobalMap)
            },
            // The export stays complete; the reader decides what to reveal to the player.
            possibleSpoilers = kingdom == null
                ? new[] { "areaLoot" }
                : new[] { "kingdom.unclaimedRegions", "kingdom.events", "areaLoot" },
            unknowns = (kingdom == null ? [] : KingdomUnknowns).Concat(CommonUnknowns)
        };
    }

    // Maps the names used in this export to the displayed ones. A JObject keeps its keys out of the camelCase conversion.
    private JObject LocalizedSpells(SpellNames spells)
    {
        var names = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in _party.Descendants().OfType<JProperty>().Where(property => property.Name == "Blueprint"))
        {
            if (Text(property.Value) is { } id && spells.Find(id) is { } displayed)
                names[Name(property.Value)!] = displayed;
        }
        return JObject.FromObject(names);
    }

    private object? BuildAreaLoot(ZipArchive archive, string? area)
    {
        if (!Guid.TryParseExact(area, "N", out _)) return null;

        var scenes = new List<object>();
        var unreadableScenes = 0;
        foreach (var entry in archive.Entries.Where(entry =>
            entry.FullName.StartsWith(area!, StringComparison.OrdinalIgnoreCase) &&
            entry.FullName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                var scene = Read(entry);
                var resolver = new RefResolver(scene);
                var state = Object(scene["m_MainState"], resolver) ?? scene;
                if (resolver.Resolve(state["m_EntityData"]) is not JArray)
                {
                    unreadableScenes++;
                    continue;
                }

                var sources = Items(state["m_EntityData"], resolver)
                    .SelectMany(entity => Items(entity["m_ComponentsData"], resolver)
                        .Where(component => Text(component["ComponentTypeName"]) == "LootComponent")
                        .Select(component => LootSource(entity, component, resolver))
                        .Concat(UnitCorpse(entity, resolver) is { } corpse ? [corpse] : []))
                    .ToArray();
                scenes.Add(new { name = Text(state["SceneName"]), sources });
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                unreadableScenes++;
                Console.Error.WriteLine($"Warning: Could not read area loot from {entry.FullName}: {ex.Message}");
            }
        }

        // shortcut: the save only contains initialized loot sources, use game definitions to audit unrecorded caches.
        return new { area, scenes, unreadableScenes };
    }

    private object LootSource(JObject entity, JObject component, RefResolver resolver)
    {
        var data = Object(component["Data"], resolver);
        var inventory = resolver.Resolve(Object(data?["Loot"], resolver)?["m_Items"]) as JArray;
        var items = LootItems(Items(inventory, resolver));
        var viewed = Flag(data?["IsViewed"]);
        var unit = Name(data?["Unit"]);
        var dropped = Text(entity["$type"])?.Contains("DroppedLoot+", StringComparison.Ordinal) == true;
        return new
        {
            id = Text(entity["UniqueId"]),
            kind = dropped ? (unit == null ? "droppedLoot" : "corpse") : "container",
            unit,
            state = items.Length > 0 ? "itemsRecorded" :
                inventory?.Count == 0 && viewed == true ? "emptyAfterViewing" : "unknown",
            viewed,
            revealed = Flag(entity["m_IsRevealed"]),
            inGame = Flag(entity["m_IsInGame"]),
            enabled = Flag(data?["Enabled"]),
            alreadyUnlocked = Flag(data?["AlreadyUnlocked"]),
            position = Position(entity, resolver),
            items,
            unresolvedItems = inventory?.Count > items.Length ? inventory.Count - items.Length : (int?)null
        };
    }

    // Dead units keep their loot in their own inventory until it is taken.
    private object? UnitCorpse(JObject entity, RefResolver resolver)
    {
        var descriptor = Object(entity["Descriptor"], resolver);
        if (Text(Object(descriptor?["State"], resolver)?["LifeState"]) != "Dead") return null;

        // Natural weapons such as claws and bites have no inventory slot.
        var items = LootItems(Items(Object(descriptor?["m_Inventory"], resolver)?["m_Items"], resolver)
            .Where(item => Number(item["m_InventorySlotIndex"]) >= 0));
        return items.Length == 0 ? null : new
        {
            id = Text(entity["UniqueId"]),
            kind = "corpse",
            unit = Name(descriptor?["Blueprint"]),
            state = "itemsRecorded",
            revealed = Flag(entity["m_IsRevealed"]),
            inGame = Flag(entity["m_IsInGame"]),
            position = Position(entity, resolver),
            items
        };
    }

    private object[] LootItems(IEnumerable<JObject> items) => items
        .Where(item => Text(item["m_Blueprint"]) != null)
        .Select(item => new
        {
            name = Name(item["m_Blueprint"]),
            count = Number(item["m_Count"]),
            identified = Flag(item["IsIdentified"])
        }).ToArray();

    private static object? Position(JObject entity, RefResolver resolver) =>
        Object(entity["m_SavedPosition"], resolver) is { } position
            ? new { x = position["x"], y = position["y"], z = position["z"] } : null;

    private object BuildKingdom(JObject kingdom, PlayerSaveFile save, JsonOutputBuilder builder)
    {
        var leaders = Items(kingdom["Leaders"], _playerRefs).ToArray();
        var assigned = leaders.Select(leader => (Leader: leader, Task: Object(leader["AssignedTask"], _playerRefs)))
            .Where(entry => entry.Task != null).ToArray();
        var tasks = Items(kingdom["ActiveTasks"], _playerRefs).Concat(assigned.Select(entry => entry.Task!))
            .DistinctBy(task => Text(task["$id"]) ?? task.ToString(Formatting.None)).ToArray();
        var eventTasks = tasks.ToLookup(task => Object(task["Event"], _playerRefs));
        var regions = (save.Kingdom?.Regions ?? []).ToLookup(region => region.Blueprint);

        object Task(JObject task)
        {
            var leader = Object(task["AssignedLeader"], _playerRefs);
            var position = Text(leader?["Type"]) ?? Text(assigned.FirstOrDefault(entry => entry.Task == task).Leader?["Type"]);
            return new
            {
                type = Text(task["$type"])?.Split(',')[0].Split('.').Last(),
                advisorPosition = JsonOutputBuilder.FormatPositionName(position),
                started = Flag(task["IsStarted"]),
                startedOnDay = Flag(task["IsStarted"]) == true ? Number(task["StartedOn"]) : null,
                region = Name(Object(task["Region"], _playerRefs)?["Blueprint"]),
                consumableBonus = Number(task["UseConsumableBonus"])
            };
        }

        return new
        {
            stats = builder.BuildKingdomJson(save.Kingdom, save.Money, save.GameTime, null),
            turn = Number(kingdom["CurrentTurn"]),
            events = Items(kingdom["ActiveEvents"], _playerRefs)
                .Concat(eventTasks.Select(group => group.Key).OfType<JObject>())
                .DistinctBy(entry => Text(entry["$id"]) ?? entry.ToString(Formatting.None))
                .Where(entry => Flag(entry["IsFinished"]) != true)
                .Select(entry =>
                {
                    var planned = Flag(entry["m_IsPlanned"]);
                    var day = Number(entry["m_StartedOn"]);
                    var matchingTasks = eventTasks[entry];
                    return new
                    {
                        name = Name(entry["EventBlueprint"]),
                        type = BlueprintType(entry["EventBlueprint"]),
                        status = planned == true ? "scheduled" :
                            matchingTasks.Any(task => Flag(task["IsStarted"]) == true) ? "inProgress" : "pending",
                        appearedOnDay = planned != true ? day : null,
                        scheduledForDay = planned == true ? day : null,
                        planned,
                        region = Name(Object(entry["Region"], _playerRefs)?["Blueprint"]),
                        difficultyModifier = Number(entry["DCModifier"]),
                        tasks = matchingTasks.Select(Task)
                    };
                }),
            otherTasks = eventTasks[null].Select(Task),
            // Neither list is complete: rolled events may only be in FinishedEvents. Shared entries are the same object.
            history = Items(kingdom["EventHistory"], _playerRefs)
                .Concat(Items(kingdom["FinishedEvents"], _playerRefs))
                .Distinct()
                .OrderBy(entry => Number(entry["TriggeredOn"]))
                .Select(entry => new
            {
                name = Name(entry["Event"]),
                type = Text(entry["Type"]),
                triggeredOnDay = Number(entry["TriggeredOn"]),
                daysToResolve = Number(entry["SolvedInDays"]),
                advisorPosition = JsonOutputBuilder.FormatPositionName(Text(entry["SolverLeader"])),
                ignored = Flag(entry["WasIgnored"]),
                difficulty = Number(entry["DC"]),
                roll = Number(entry["Roll"]),
                margin = Number(entry["Margin"]),
                changes = Object(entry["TotalChanges"], _playerRefs)?["m_Changes"],
                buildPointsChange = Number(Object(entry["TotalChanges"], _playerRefs)?["BPOneTime"])
            }),
            settlements = Items(kingdom["Regions"], _playerRefs)
                .Where(region => Flag(region["IsClaimed"]) == true)
                .Select(region =>
                {
                    var settlement = Object(region["Settlement"], _playerRefs);
                    return new
                    {
                        region = Name(region["Blueprint"]),
                        claimed = true,
                        name = Text(settlement?["Name"]),
                        capital = Text(region["Blueprint"]) == CapitalRegionId,
                        level = Text(settlement?["Level"]),
                        freeSlots = Number(settlement?["m_SlotsLeft"]),
                        buildings = Buildings(settlement),
                        artisans = builder.BuildArtisansJson(regions[Text(region["Blueprint"])].FirstOrDefault()?.Artisans)
                    };
                }),
            unclaimedRegions = Items(kingdom["Regions"], _playerRefs)
                .Where(region => Flag(region["IsClaimed"]) == false)
                .Select(region =>
                {
                    var settlement = Object(region["Settlement"], _playerRefs);
                    var artisans = Items(region["Artisans"], _playerRefs)
                        .Select(artisan => Name(artisan["Blueprint"])).OfType<string>().ToArray();
                    return new
                    {
                        region = Name(region["Blueprint"]),
                        artisans = artisans.Length > 0 ? artisans : null,
                        settlement = settlement == null ? null : new
                        {
                            name = Text(settlement["Name"]),
                            level = Text(settlement["Level"]),
                            freeSlots = Number(settlement["m_SlotsLeft"]),
                            buildings = Buildings(settlement)
                        }
                    };
                })
        };
    }

    private IEnumerable<object> Buildings(JObject? settlement) =>
        Items(Object(settlement?["m_Buildings"], _playerRefs)?["m_Facts"], _playerRefs)
            .Select(building => new
            {
                name = Name(building["Blueprint"]),
                finished = Flag(building["IsFinished"]),
                finishOnDay = Number(building["FinishedOn"]),
                disabled = Flag(building["IsDisabled"])
            });

    private object? Character(JObject unit, EnhancedCharacterParser parser, string? roster)
    {
        var descriptor = Object(unit["Descriptor"], _partyRefs);
        var progression = Object(descriptor?["Progression"], _partyRefs);
        var id = Text(unit["UniqueId"])!;
        if (progression == null && roster == null)
            return null;

        CharacterJson? build = null;
        bool? buildIncomplete = null;
        try
        {
            build = parser.ParseData(unit);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or OverflowException
            or InvalidOperationException or InvalidCastException or ArgumentException)
        {
            buildIncomplete = true;
            Console.Error.WriteLine($"Warning: Incomplete character build for {id}: {ex.Message}");
        }

        if (build?.Equipment?.WeaponSets?.Count > 0)
        {
            build.Equipment.MainHand = null;
            build.Equipment.OffHand = null;
        }

        return new
        {
            id,
            name = build == null ? Text(descriptor?["CustomName"]) ?? Name(descriptor?["Blueprint"]) : null,
            roster,
            build,
            buildIncomplete,
            experience = Number(progression?["Experience"]),
            damage = Number(descriptor?["m_Damage"]),
            lifeState = Text(Object(descriptor?["State"], _partyRefs)?["LifeState"]),
            savedCombatStats = SavedCombatStats(Object(descriptor?["Stats"], _partyRefs)),
            buffs = Items(Object(descriptor?["Buffs"], _partyRefs)?["m_Facts"], _partyRefs)
                .Select(buff => new { name = Name(buff["Blueprint"]), endsAtGameTime = Text(buff["m_EndTime"]) }),
            resources = Items(Object(descriptor?["Resources"], _partyRefs)?["PersistantResources"], _partyRefs)
                .Select(resource => new
                {
                    name = Name(resource["Blueprint"] ?? resource["m_Blueprint"] ?? resource["Resource"]),
                    remaining = Number(resource["Amount"] ?? resource["m_Amount"])
                }),
            spellAvailability = Items(descriptor?["m_Spellbooks"], _partyRefs)
                .Select(book => Object(book["Value"], _partyRefs)).OfType<JObject>()
                .Select(book => new
                {
                    spellbook = Name(book["Blueprint"]),
                    prepared = (book["m_MemorizedSpells"] as JArray ?? new JArray())
                        .SelectMany(level => Items(level, _partyRefs))
                        .Where(slot => Object(slot["Spell"], _partyRefs) != null)
                        .Select(slot =>
                        {
                            var spell = Object(slot["Spell"], _partyRefs)!;
                            return new
                            {
                                name = Name(spell["Blueprint"]),
                                level = Number(slot["SpellLevel"]),
                                slot = Number(slot["Index"]),
                                type = Text(slot["Type"]),
                                available = Flag(slot["Available"])
                            };
                        }),
                    savedSpontaneousSlots = SpontaneousSlots(book)
                })
        };
    }

    // Remaining casts per spell level. When all are spent, the book is recognized by its empty memorized slots.
    private JArray? SpontaneousSlots(JObject book)
    {
        if (book["m_SpontaneousSlots"] is not JArray slots) return null;
        if (slots.Any(slot => Number(slot) > 0)) return slots;

        var memorized = (book["m_MemorizedSpells"] as JArray ?? new JArray())
            .SelectMany(level => Items(level, _partyRefs)).ToArray();
        return memorized.Length > 0 && memorized.All(slot => Object(slot["Spell"], _partyRefs) == null) ? slots : null;
    }

    private Dictionary<string, object>? SavedCombatStats(JObject? stats)
    {
        if (stats == null) return null;

        var savedStats = new Dictionary<string, object>();
        foreach (var key in CombatStatKeys)
        {
            var stat = Object(stats[key], _partyRefs);
            if (stat == null) continue;

            var modifiers = Items(stat["PersistentModifierList"], _partyRefs)
                .Select(modifier => new
                {
                    type = Text(modifier["ModDescriptor"]),
                    value = Number(modifier["ModValue"]),
                    stacking = Text(modifier["StackMode"])
                }).ToArray();
            savedStats[key] = new
            {
                baseValue = Number(stat["m_BaseValue"]),
                permanentValue = Number(stat["PermanentValue"]),
                persistentModifiers = modifiers.Length > 0 ? modifiers : null
            };
        }

        return savedStats;
    }

    private string[] MemberIds(string key) =>
        Items(_player[key], _playerRefs).Select(member => Text(member["m_UniqueId"])).OfType<string>().ToArray();

    private string? MapLocation(JObject? map, JToken? id)
    {
        if (Text(id) is not { } key) return null;
        var entry = Items(map?["Locations"], _playerRefs).FirstOrDefault(location => Text(location["Key"]) == key);
        return Name(Object(entry?["Value"], _playerRefs)?["Blueprint"]) ?? key;
    }

    private string? Name(JToken? value) =>
        Text(value) is { } id ? _names.TryGetName(id) ?? id : null;

    private string? BlueprintType(JToken? value) =>
        Text(value) is { } id ? _names.GetBlueprintType(id) : null;

    private static JObject? Object(JToken? value, RefResolver? resolver = null) =>
        (resolver == null ? value : resolver.Resolve(value)) as JObject;

    private static IEnumerable<JObject> Items(JToken? value, RefResolver resolver) =>
        (resolver.Resolve(value) as JArray ?? new JArray()).Select(entry => Object(entry, resolver)).OfType<JObject>();

    private static string? Text(JToken? value) => value is JValue scalar && scalar.Type != JTokenType.Null &&
        !string.IsNullOrWhiteSpace(scalar.ToString()) ? scalar.ToString() : null;

    private static int? Number(JToken? value) => value?.Type == JTokenType.Integer ? value.Value<int>() : null;
    private static bool? Flag(JToken? value) => value?.Type == JTokenType.Boolean ? value.Value<bool>() : null;

    private const string CapitalRegionId = "caacbcf9f6d6561459f526e584ded703";

    private static readonly string[] KingdomUnknowns =
    [
        "eventDeadlines", "taskCompletionDates", "effectiveBuildPointsPerTurn", "claimCosts", "claimRequirements"
    ];
    private static readonly string[] CommonUnknowns = ["finalCombatStats", "localizedNamesExceptSpells", "unrecordedAreaLoot"];

    private static readonly string[] CombatStatKeys =
    [
        "Strength", "Dexterity", "Constitution", "Intelligence", "Wisdom", "Charisma",
        "HitPoints", "TemporaryHitPoints", "AC", "Speed", "Initiative",
        "SaveFortitude", "SaveReflex", "SaveWill", "BaseAttackBonus", "AdditionalAttackBonus",
        "AdditionalDamage", "AdditionalCMB", "AdditionalCMD"
    ];

    private static readonly HashSet<string?> DifficultySettings =
    [
        "GameDifficulty", "DeathDoor", "DeadCompanionsRiseAfterCombat", "RemoveNegativeEffectsOnRest", "DamageToParty",
        "CriticalHits", "AutoLevelup", "StatsAdjustments", "EnemyDifficulty", "EncumbranceSlowdown",
        "RespecAllowed", "KingdomDifficulty", "EternalKingdom"
    ];
}
