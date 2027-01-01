using System.IO.Compression;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using PathfinderSaveParser.Models;

namespace PathfinderSaveParser.Services;

public sealed class AiExport
{
    private readonly JObject player;
    private readonly JObject party;
    private readonly BlueprintLookupService names;
    private readonly RefResolver _player;
    private readonly RefResolver _party;

    private AiExport(JObject player, JObject party, BlueprintLookupService names)
    {
        this.player = player;
        this.party = party;
        this.names = names;
        _player = new RefResolver(player);
        _party = new RefResolver(party);
    }

    public static async Task<string> WriteAsync(string savePath, string outputDirectory)
    {
        using var archive = ZipFile.OpenRead(savePath);
        var export = new AiExport(Read(archive, "player.json"), Read(archive, "party.json"), new BlueprintLookupService());
        var header = archive.GetEntry("header.json") == null ? null : Read(archive, "header.json");
        var report = export.Build(Path.GetFileName(savePath), header, archive);
        var json = JsonConvert.SerializeObject(report, Formatting.None, new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore,
            ContractResolver = new CamelCasePropertyNamesContractResolver()
        });

        Directory.CreateDirectory(outputDirectory);
        var destination = Path.Combine(outputDirectory, "Kingmaker-IA.json");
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

    private object Build(string file, JObject? header, ZipArchive archive)
    {
        var save = player.ToObject<PlayerSaveFile>() ?? throw new InvalidDataException("Invalid player.json.");
        var options = new ReportOptions { IncludeAllWeaponSets = true, ShowEmptySlots = false };
        var mainCharacter = Text(Object(player["m_MainCharacter"])?["m_UniqueId"]);
        var builder = new JsonOutputBuilder(names, _party, options, mainCharacter);
        var characterParser = new EnhancedCharacterParser(names, _party, options, mainCharacter);
        var kingdom = Object(player["Kingdom"], _player);
        var map = Object(player["m_GlobalMap"], _player);
        var position = Object(map?["PartyPosition"], _player);
        var difficulty = Object(player["Difficulty"], _player);
        var settings = Items(Object(player["UISettings"], _player)?["SettingsList"], _player);
        var active = MemberIds("PartyCharacters");
        var remote = MemberIds("RemoteCompanions");
        var detached = MemberIds("DetachedPartyCharacters");
        var former = MemberIds("ExCompanions");
        var units = Items(party["m_EntityData"], _party)
            .Where(unit => Text(unit["UniqueId"]) != null)
            .ToLookup(unit => Text(unit["UniqueId"])!);

        var characters = units.Select(group =>
        {
            var id = group.Key;
            var roster = active.Contains(id) ? "active" : detached.Contains(id) ? "detached" :
                remote.Contains(id) ? "reserve" : former.Contains(id) ? "former" : null;
            return Character(group.First(), characterParser, roster);
        }).OfType<object>().ToArray();
        var characterIds = units.Select(group => group.Key).ToHashSet();

        return new
        {
            version = 1,
            save = new
            {
                file,
                label = Text(header?["Name"]),
                area = Text(header?["AreaNameOverride"]) ?? Name(player["CurrentArea"]),
                elapsedGameTime = Text(player["GameTime"]),
                chapter = Text(player["Chapter"]),
                difficulty = new
                {
                    preset = Name(difficulty?["Blueprint"]),
                    settings = settings
                        .Where(entry => DifficultySettings.Contains(Text(entry["Key"])) && Text(entry["Value"]) != null)
                        .Select(entry => new { key = Text(entry["Key"]), value = Text(entry["Value"]) })
                }
            },
            quests = Items(Object(player["m_QuestBook"], _player)?["PersistentQuests"], _player).Select(quest => new
            {
                name = Name(quest["Blueprint"]),
                status = Text(quest["m_State"]),
                objectives = Items(quest["PersistentObjectives"], _player)
                    .Where(objective => Flag(objective["m_IsVisible"]) == true)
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
            unresolvedPartyMembers = active.Concat(remote).Concat(detached).Distinct().Where(id => !characterIds.Contains(id)),
            characters,
            inventory = builder.BuildInventoryJson(save.SharedStash, party),
            areaLoot = BuildAreaLoot(archive, Text(player["CurrentArea"]) ?? Text(header?["Area"])),
            map = new
            {
                lastLocation = MapLocation(map, map?["LastLocation"]),
                location = MapLocation(map, position?["Location"]),
                edge = Text(position?["Edge"]),
                edgePosition = Text(position?["Edge"]) == null ? null : position?["EdgePosition"]?.Value<double?>(),
                explored = builder.BuildExploredLocationsJson(save.GlobalMap)
            },
            unknowns = kingdom == null
                ? new[] { "finalCombatStats", "localizedNames", "unrecordedAreaLoot" }
                : new[] { "eventDeadlines", "taskCompletionDates", "effectiveBuildPointsPerTurn", "finalCombatStats", "localizedNames", "unrecordedAreaLoot" }
        };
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

                var sources = new List<object>();
                foreach (var entity in Items(state["m_EntityData"], resolver))
                {
                    foreach (var component in Items(entity["m_ComponentsData"], resolver))
                    {
                        if (Text(component["ComponentTypeName"]) != "LootComponent") continue;
                        var data = Object(component["Data"], resolver);
                        var loot = Object(data?["Loot"], resolver);
                        var inventory = resolver.Resolve(loot?["m_Items"]) as JArray;
                        var items = Items(inventory, resolver).Where(item => Text(item["m_Blueprint"]) != null)
                            .Select(item => new
                            {
                                name = Name(item["m_Blueprint"]),
                                count = Number(item["m_Count"]),
                                identified = Flag(item["IsIdentified"])
                            }).ToArray();
                        var viewed = Flag(data?["IsViewed"]);
                        var position = Object(entity["m_SavedPosition"], resolver);
                        var unit = Name(data?["Unit"]);
                        var dropped = Text(entity["$type"])?.Contains("DroppedLoot+", StringComparison.Ordinal) == true;
                        sources.Add(new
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
                            position = position == null ? null : new { x = position["x"], y = position["y"], z = position["z"] },
                            items,
                            unresolvedItems = inventory is { Count: var count } && count > items.Length
                                ? count - items.Length : (int?)null
                        });
                    }
                }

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

    private object BuildKingdom(JObject kingdom, PlayerSaveFile save, JsonOutputBuilder builder)
    {
        var leaders = Items(kingdom["Leaders"], _player).ToArray();
        var assigned = leaders.Select(leader => (Leader: leader, Task: Object(leader["AssignedTask"], _player)))
            .Where(entry => entry.Task != null).ToArray();
        var tasks = Items(kingdom["ActiveTasks"], _player).Concat(assigned.Select(entry => entry.Task!))
            .DistinctBy(task => Text(task["$id"]) ?? task.ToString(Formatting.None)).ToArray();
        var eventTasks = tasks.ToLookup(task => Object(task["Event"], _player));
        var summaries = builder.BuildSettlementsJson(save.Kingdom).ToLookup(settlement => settlement.RegionName);

        object Task(JObject task)
        {
            var leader = Object(task["AssignedLeader"], _player);
            var position = Text(leader?["Type"]) ?? Text(assigned.FirstOrDefault(entry => entry.Task == task).Leader?["Type"]);
            return new
            {
                type = Text(task["$type"])?.Split(',')[0].Split('.').Last(),
                advisorPosition = position,
                started = Flag(task["IsStarted"]),
                startedOnDay = Flag(task["IsStarted"]) == true ? Number(task["StartedOn"]) : null,
                region = Name(Object(task["Region"], _player)?["Blueprint"]),
                consumableBonus = Number(task["UseConsumableBonus"])
            };
        }

        return new
        {
            stats = builder.BuildKingdomJson(save.Kingdom, save.Money, save.GameTime, null),
            turn = Number(kingdom["CurrentTurn"]),
            events = Items(kingdom["ActiveEvents"], _player)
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
                        region = Name(Object(entry["Region"], _player)?["Blueprint"]),
                        difficultyModifier = Number(entry["DCModifier"]),
                        tasks = matchingTasks.Select(Task)
                    };
                }),
            otherTasks = eventTasks[null].Select(Task),
            history = Items(kingdom["EventHistory"], _player).Select(entry => new
            {
                name = Name(entry["Event"]),
                type = Text(entry["Type"]),
                triggeredOnDay = Number(entry["TriggeredOn"]),
                daysToResolve = Number(entry["SolvedInDays"]),
                advisorPosition = Text(entry["SolverLeader"]),
                ignored = Flag(entry["WasIgnored"]),
                difficulty = Number(entry["DC"]),
                roll = Number(entry["Roll"]),
                margin = Number(entry["Margin"]),
                changes = Object(entry["TotalChanges"], _player)?["m_Changes"],
                buildPointsChange = Number(Object(entry["TotalChanges"], _player)?["BPOneTime"])
            }),
            settlements = Items(kingdom["Regions"], _player)
                .Where(region => Flag(region["IsClaimed"]) == true)
                .Select(region =>
                {
                    var settlement = Object(region["Settlement"], _player);
                    var regionName = Name(region["Blueprint"]);
                    return new
                    {
                        region = regionName,
                        claimed = true,
                        name = Text(settlement?["Name"]),
                        capital = Text(region["Blueprint"]) == "caacbcf9f6d6561459f526e584ded703",
                        level = Text(settlement?["Level"]),
                        freeSlots = Number(settlement?["m_SlotsLeft"]),
                        buildings = Items(Object(settlement?["m_Buildings"], _player)?["m_Facts"], _player)
                            .Select(building => new
                            {
                                name = Name(building["Blueprint"]),
                                finished = Flag(building["IsFinished"]),
                                finishOnDay = Number(building["FinishedOn"]),
                                disabled = Flag(building["IsDisabled"])
                            }),
                        artisans = summaries[regionName].FirstOrDefault()?.Artisans
                    };
                })
        };
    }

    private object? Character(JObject unit, EnhancedCharacterParser parser, string? roster)
    {
        var descriptor = Object(unit["Descriptor"], _party);
        var progression = Object(descriptor?["Progression"], _party);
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

        if (build != null)
        {
            build.FormattedSpellcasting = null;
            if (build.Equipment?.WeaponSets?.Count > 0)
            {
                build.Equipment.MainHand = null;
                build.Equipment.OffHand = null;
            }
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
            lifeState = Text(Object(descriptor?["State"], _party)?["LifeState"]),
            savedCombatStats = SavedCombatStats(Object(descriptor?["Stats"], _party)),
            buffs = Items(Object(descriptor?["Buffs"], _party)?["m_Facts"], _party)
                .Select(buff => new { name = Name(buff["Blueprint"]), endsAtGameTime = Text(buff["m_EndTime"]) }),
            resources = Items(Object(descriptor?["Resources"], _party)?["PersistantResources"], _party)
                .Select(resource => new
                {
                    name = Name(resource["Blueprint"] ?? resource["m_Blueprint"] ?? resource["Resource"]),
                    remaining = Number(resource["Amount"] ?? resource["m_Amount"])
                }),
            spellAvailability = Items(descriptor?["m_Spellbooks"], _party)
                .Select(book => Object(book["Value"], _party)).OfType<JObject>()
                .Select(book => new
                {
                    spellbook = Name(book["Blueprint"]),
                    prepared = (book["m_MemorizedSpells"] as JArray ?? new JArray())
                        .SelectMany(level => Items(level, _party))
                        .Where(slot => Object(slot["Spell"], _party) != null)
                        .Select(slot =>
                        {
                            var spell = Object(slot["Spell"], _party)!;
                            return new
                            {
                                name = Name(spell["Blueprint"]),
                                level = Number(slot["SpellLevel"]),
                                slot = Number(slot["Index"]),
                                type = Text(slot["Type"]),
                                available = Flag(slot["Available"])
                            };
                        }),
                    savedSpontaneousSlots = book["m_SpontaneousSlots"] is JArray slots &&
                        slots.Any(slot => Number(slot) > 0) ? slots : null
                })
        };
    }

    private Dictionary<string, object>? SavedCombatStats(JObject? stats)
    {
        if (stats == null) return null;

        var savedStats = new Dictionary<string, object>();
        foreach (var key in CombatStatKeys)
        {
            var stat = Object(stats[key], _party);
            if (stat == null) continue;

            var modifiers = Items(stat["PersistentModifierList"], _party)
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
        Items(player[key], _player).Select(member => Text(member["m_UniqueId"])).OfType<string>().ToArray();

    private string? MapLocation(JObject? map, JToken? id)
    {
        if (Text(id) is not { } key) return null;
        var entry = Items(map?["Locations"], _player).FirstOrDefault(location => Text(location["Key"]) == key);
        return Name(Object(entry?["Value"], _player)?["Blueprint"]) ?? key;
    }

    private string? Name(JToken? value)
    {
        if (Text(value) is not { } id) return null;
        if (id.Length < 8) return id;
        var name = names.GetName(id);
        return name.StartsWith("Blueprint_", StringComparison.Ordinal) ? id : name;
    }

    private string? BlueprintType(JToken? value) =>
        Text(value) is { } id ? names.GetBlueprintType(id) : null;

    private static JObject? Object(JToken? value, RefResolver? resolver = null) =>
        (resolver == null ? value : resolver.Resolve(value)) as JObject;

    private static IEnumerable<JObject> Items(JToken? value, RefResolver resolver) =>
        (resolver.Resolve(value) as JArray ?? new JArray()).Select(entry => Object(entry, resolver)).OfType<JObject>();

    private static string? Text(JToken? value) => value is JValue scalar && scalar.Type != JTokenType.Null &&
        !string.IsNullOrWhiteSpace(scalar.ToString()) ? scalar.ToString() : null;

    private static int? Number(JToken? value) => value?.Type == JTokenType.Integer ? value.Value<int>() : null;
    private static bool? Flag(JToken? value) => value?.Type == JTokenType.Boolean ? value.Value<bool>() : null;

    private static readonly string[] CombatStatKeys =
    [
        "Strength", "Dexterity", "Constitution", "Intelligence", "Wisdom", "Charisma",
        "HitPoints", "TemporaryHitPoints", "AC", "Speed", "Initiative",
        "SaveFortitude", "SaveReflex", "SaveWill", "BaseAttackBonus", "AdditionalAttackBonus",
        "AdditionalDamage", "AdditionalCMB", "AdditionalCMD"
    ];

    private static readonly HashSet<string?> DifficultySettings =
    [
        "GameDifficulty", "DeathDoor", "TrueDeath", "RemoveNegativeEffectsOnRest", "DamageToParty",
        "CritsOnParty", "AutoLevelup", "StatsAdjustmentsType", "EnemyDifficulty", "EncumbranceSlowdown",
        "RespecAllowed", "KingdomDifficulty", "EternalKingdom"
    ];
}
