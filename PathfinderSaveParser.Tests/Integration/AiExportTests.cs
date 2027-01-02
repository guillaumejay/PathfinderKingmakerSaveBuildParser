using System.IO.Compression;
using Newtonsoft.Json.Linq;
using PathfinderSaveParser.Services;
using Xunit;

namespace PathfinderSaveParser.Tests.Integration;

public class AiExportTests
{
    [Fact]
    public async Task ExportsReferencedTasksAndPreparedSpellsWithConstructionDates()
    {
        var report = await ExportAsync("""
                    {
                      "PartyCharacters":[{"m_UniqueId":"hero"}],
                      "m_QuestBook":{"PersistentQuests":[{"Blueprint":"quest001","m_State":"Started"}]},
                      "Kingdom":{
                        "CurrentDay":32,
                        "ActiveEvents":[{"$ref":"event"}],
                        "ActiveTasks":[{"$ref":"task"}],
                        "Leaders":[{"Type":"Regent","AssignedTask":{
                          "$id":"task","IsStarted":true,"StartedOn":29,
                          "Event":{"$id":"event","EventBlueprint":"event001"}
                        }}],
                        "Regions":[{"Blueprint":"caacbcf9f6d6561459f526e584ded703","IsClaimed":true,
                          "Settlement":{"Name":"Capital","m_Buildings":{"m_Facts":[
                            {"Blueprint":"building001","IsFinished":false,"FinishedOn":36}
                          ]}}
                        }]
                      }
                    }
                    """, """
                    {"m_EntityData":[{"UniqueId":"hero","Descriptor":{"m_Spellbooks":[{"Value":{
                      "Blueprint":"spellbook001","m_MemorizedSpells":[[],[
                        {"SpellLevel":1,"Available":false,"Spell":{"$ref":"spell"}}
                      ]],"m_KnownSpells":[[{"$id":"spell","Blueprint":"spell001"}]]
                    }}]}}]}
                    """);

        Assert.Equal("test.zks", report.SelectToken("save.file")?.Value<string>());
        Assert.Equal("Started", report.SelectToken("quests[0].status")?.Value<string>());
        Assert.Single((JArray)report.SelectToken("kingdom.events")!);
        Assert.Equal("inProgress", report.SelectToken("kingdom.events[0].status")?.Value<string>());
        Assert.Equal("Regent", report.SelectToken("kingdom.events[0].tasks[0].advisorPosition")?.Value<string>());
        Assert.Equal(29, report.SelectToken("kingdom.events[0].tasks[0].startedOnDay")?.Value<int>());
        Assert.Equal(36, report.SelectToken("kingdom.settlements[0].buildings[0].finishOnDay")?.Value<int>());
        Assert.Equal(false, report.SelectToken("characters[0].spellAvailability[0].prepared[0].available")?.Value<bool>());
        Assert.Contains("eventDeadlines", report["unknowns"]!.Values<string>());
    }

    [Fact]
    public async Task ListsUnclaimedRegionsAndFlagsThemAsPossibleSpoilers()
    {
        var report = await ExportAsync("""
                    {"Kingdom":{"Regions":[
                      {"Blueprint":"claimed001","IsClaimed":true},
                      {"Blueprint":"region001","IsClaimed":false,
                        "Settlement":{"Name":"Hidden town"},
                        "Artisans":[{"$ref":"smith"},{"$id":"smith","Blueprint":"artisan001"}]},
                      {"Blueprint":"region002","IsClaimed":false,"Settlement":null,"Artisans":[]},
                      {"Blueprint":"region003"}
                    ]}}
                    """, """{"m_EntityData":[]}""");

        var unclaimed = (JArray)report.SelectToken("kingdom.unclaimedRegions")!;
        Assert.Equal(["region001", "region002"], unclaimed.Select(region => region.Value<string>("region")));
        Assert.Equal(["artisan001", "artisan001"], unclaimed[0]["artisans"]!.Values<string>());
        Assert.Null(unclaimed[1]["artisans"]);
        Assert.Equal("Hidden town", unclaimed[0].SelectToken("settlement.name")?.Value<string>());
        Assert.Null(unclaimed[1]["settlement"]);
        Assert.Contains("kingdom.unclaimedRegions", report["possibleSpoilers"]!.Values<string>());
        Assert.Equal("claimed001", Assert.Single((JArray)report.SelectToken("kingdom.settlements")!).Value<string>("region"));
        Assert.Contains("claimCosts", report["unknowns"]!.Values<string>());
        Assert.Contains("claimRequirements", report["unknowns"]!.Values<string>());
    }

    [Theory]
    [InlineData(true, "scheduledForDay", "appearedOnDay", 38)]
    [InlineData(false, "appearedOnDay", "scheduledForDay", 24)]
    public async Task UsesTheDateFieldThatMatchesTheEventStatus(bool planned, string expected, string omitted, int day)
    {
        var player = new JObject
        {
            ["Kingdom"] = new JObject
            {
                ["CurrentDay"] = 32,
                ["ActiveEvents"] = new JArray(new JObject
                {
                    ["EventBlueprint"] = "event001",
                    ["m_IsPlanned"] = planned,
                    ["m_StartedOn"] = day
                })
            }
        };
        var report = await ExportAsync(player.ToString(), "{}");
        var card = report.SelectToken("kingdom.events[0]")!;

        Assert.Equal(day, card[expected]?.Value<int>());
        Assert.Equal(planned ? "scheduled" : "pending", card["status"]?.Value<string>());
        Assert.Null(card[omitted]);
    }

    [Fact]
    public async Task ResolvesSharedInventoryAndCountsOnlyUnequippedItems()
    {
        var report = await ExportAsync("{}", """
            {
              "m_EntityData":[{"$ref":"hero"}],
              "units":[{"$id":"hero","Descriptor":{"$ref":"descriptor"}}],
              "descriptors":[{"$id":"descriptor","m_Inventory":{"$ref":"inventory"}}],
              "inventories":[{"$id":"inventory","m_Items":[{"$ref":"stack"},{"$ref":"equipped"}]}],
              "items":[
                {"$id":"stack","$type":"Kingmaker.Items.ItemEntityUsable, Assembly-CSharp",
                 "m_InventorySlotIndex":0,"m_Blueprint":"usable001","m_Count":3},
                {"$id":"equipped","m_InventorySlotIndex":-1,"m_Blueprint":"weapon001","m_Count":1}
              ]
            }
            """);

        Assert.Equal(3, report.SelectToken("inventory.sharedInventory.totalItems")?.Value<int>());
        Assert.Equal(1, report.SelectToken("inventory.sharedInventory.uniqueItems")?.Value<int>());
        Assert.Equal(3, report.SelectToken("inventory.sharedInventory.usables[0].count")?.Value<int>());
    }

    [Fact]
    public async Task MarksFormerCompanionsWithoutAddingThemToTheActiveParty()
    {
        var report = await ExportAsync("""
            {"ExCompanions":[{"m_UniqueId":"former-id"}]}
            """, """
            {"m_EntityData":[{"UniqueId":"former-id","Descriptor":{"CustomName":"Former companion"}}]}
            """);

        Assert.Empty((JArray)report["activeParty"]!);
        Assert.Equal("former", report.SelectToken("characters[0].roster")?.Value<string>());
        Assert.Equal("Former companion", report.SelectToken("characters[0].name")?.Value<string>());
    }

    [Fact]
    public async Task KeepsTheRestOfTheReportWhenOneCharacterBuildIsUnreadable()
    {
        var report = await ExportAsync("""
            {
              "PartyCharacters":[{"m_UniqueId":"hero"}],
              "m_QuestBook":{"PersistentQuests":[{"Blueprint":"quest001","m_State":"Started"}]},
              "Kingdom":{"CurrentDay":32}
            }
            """, """
            {"m_EntityData":[
              {"UniqueId":"broken","Descriptor":{"CustomName":"Unreadable","Blueprint":"unit0002",
                "Progression":{"CharacterLevel":1},
                "m_Spellbooks":[{"Value":{"Blueprint":"spellbook001","m_SpontaneousSlots":["unreadable"]}}]
              }},
              {"UniqueId":"hero","Descriptor":{"CustomName":"Hero","Blueprint":"unit0001","Progression":{"CharacterLevel":1}}}
            ]}
            """);

        Assert.Equal("Unreadable", report.SelectToken("characters[0].name")?.Value<string>());
        Assert.True(report.SelectToken("characters[0].buildIncomplete")?.Value<bool>());
        Assert.NotNull(report.SelectToken("characters[1].build"));
        Assert.Equal("Started", report.SelectToken("quests[0].status")?.Value<string>());
        Assert.Equal(32, report.SelectToken("kingdom.stats.kingdomDays")?.Value<int>());
    }

    [Fact]
    public async Task ExportsOnlyCurrentAreaLootAndDistinguishesUnviewedFromEmpty()
    {
        const string area = "973dacf5a7642a04183f0f10539ce093";
        const string main = """
            {"m_MainState":{"SceneName":"Main","m_EntityData":[
              {"UniqueId":"chest","m_IsInGame":true,"m_IsRevealed":true,"m_ComponentsData":[
                {"ComponentTypeName":"LootComponent","Data":{"IsViewed":true,"Loot":{"m_Items":[]},
                 "m_KnownItems":[{"Key":"olditem01","Value":2}]}}
              ]},
              {"UniqueId":"cache","m_IsInGame":true,"m_IsRevealed":false,"m_ComponentsData":[
                {"ComponentTypeName":"LootComponent","Data":{"IsViewed":false,"Loot":{"m_Items":[]}}}
              ]}
            ]}}
            """;
        const string extra = """
            {"SceneName":"Extra","m_EntityData":[
              {"UniqueId":"corpse","$type":"Kingmaker.View.MapObjects.DroppedLoot+EntityData, Assembly-CSharp",
               "m_ComponentsData":[{"ComponentTypeName":"LootComponent","Data":{"Unit":"enemy001",
                "Loot":{"m_Items":[{"$ref":"item"}]}}}]}
            ],"item":{"$id":"item","m_Blueprint":"usable001","m_Count":3}}
            """;
        var report = await ExportAsync($$"""{"CurrentArea":"{{area}}"}""", "{}",
            ($"{area}.json", main), ($"{area}extra.json", extra), ("other.json", main));

        var scenes = (JArray)report.SelectToken("areaLoot.scenes")!;
        Assert.Equal(2, scenes.Count);
        Assert.Equal("emptyAfterViewing", scenes[0].SelectToken("sources[0].state")?.Value<string>());
        Assert.Empty((JArray)scenes[0].SelectToken("sources[0].items")!);
        Assert.Equal("unknown", scenes[0].SelectToken("sources[1].state")?.Value<string>());
        Assert.Equal(false, scenes[0].SelectToken("sources[1].revealed")?.Value<bool>());
        Assert.Equal("corpse", scenes[1].SelectToken("sources[0].kind")?.Value<string>());
        Assert.Equal("itemsRecorded", scenes[1].SelectToken("sources[0].state")?.Value<string>());
        Assert.Equal(3, scenes[1].SelectToken("sources[0].items[0].count")?.Value<int>());
        Assert.Contains("unrecordedAreaLoot", report["unknowns"]!.Values<string>());
    }

    [Fact]
    public async Task ExportsSavedCombatValuesWithoutTreatingThemAsFinalTotals()
    {
        var report = await ExportAsync("""
            {"PartyCharacters":[{"m_UniqueId":"hero"}]}
            """, """
            {"m_EntityData":[{"UniqueId":"hero","Descriptor":{"m_Damage":0,"Stats":{"$ref":"stats"}}}],
             "stats":{"$id":"stats","HitPoints":{"m_BaseValue":27,"PermanentValue":27,
              "PersistentModifierList":[{"$ref":"hpModifier"}]},
              "AC":{"m_BaseValue":10,"PermanentValue":10},
              "SaveReflex":{"m_BaseValue":1,"PermanentValue":4}},
             "modifier":{"$id":"hpModifier","ModDescriptor":"BaseStatBonus","ModValue":10,"StackMode":"Default"}}
            """);

        var stats = report.SelectToken("characters[0].savedCombatStats")!;
        Assert.Equal(27, stats.SelectToken("hitPoints.permanentValue")?.Value<int>());
        Assert.Equal(10, stats.SelectToken("hitPoints.persistentModifiers[0].value")?.Value<int>());
        Assert.Equal(10, stats.SelectToken("ac.baseValue")?.Value<int>());
        Assert.Equal(4, stats.SelectToken("saveReflex.permanentValue")?.Value<int>());
        Assert.Null(stats["saveWill"]);
        Assert.Contains("finalCombatStats", report["unknowns"]!.Values<string>());
    }

    [Fact]
    public async Task ExportsOnlyReceivedObjectivesAndTheActualDifficultyKeys()
    {
        var report = await ExportAsync("""
            {"m_QuestBook":{"PersistentQuests":[{"Blueprint":"quest001","m_State":"Started","PersistentObjectives":[
               {"Blueprint":"given001","m_State":"Started","m_IsVisible":true},
               {"Blueprint":"future01","m_State":"None","m_IsVisible":true},
               {"Blueprint":"hidden01","m_State":"Started","m_IsVisible":false}]}]},
             "UISettings":{"SettingsList":[
               {"Key":"CriticalHits","Value":"1"},{"Key":"StatsAdjustments","Value":"2"},
               {"Key":"DeadCompanionsRiseAfterCombat","Value":"False"},{"Key":"ShowEnemyHP","Value":"1"}]}}
            """, "{}");

        Assert.Equal(["given001"], report.SelectTokens("quests[0].objectives[*].name").Values<string>());
        Assert.Equal(["CriticalHits", "StatsAdjustments", "DeadCompanionsRiseAfterCombat"],
            report.SelectTokens("save.difficulty.settings[*].key").Values<string>());
        Assert.Equal(["areaLoot"], report["possibleSpoilers"]!.Values<string>());
    }

    [Fact]
    public async Task MergesKingdomHistoryAndKeepsArtisansWithoutSettlement()
    {
        var report = await ExportAsync("""
            {"Kingdom":{
              "EventHistory":[{"$id":"shared","Event":"shared001","TriggeredOn":5,"SolverLeader":"Spymaster"}],
              "FinishedEvents":[{"Event":"bandits1","TriggeredOn":3,"Margin":-2,"SolverLeader":"GrandDiplomat",
                "TotalChanges":{"BPOneTime":-50}},{"$ref":"shared"}],
              "Leaders":[{"Type":"Spymaster","AssignedTask":{"IsStarted":true}}],
              "Regions":[{"Blueprint":"region001","IsClaimed":true,"Settlement":null,
                "Artisans":[{"Blueprint":"artisan001"}]}]}}
            """, "{}");

        Assert.Equal(["bandits1", "shared001"], report.SelectTokens("kingdom.history[*].name").Values<string>());
        Assert.Equal(-50, report.SelectToken("kingdom.history[0].buildPointsChange")?.Value<int>());
        Assert.Equal(["Grand Diplomat", "Minister"],
            report.SelectTokens("kingdom.history[*].advisorPosition").Values<string>());
        Assert.Equal("Minister", report.SelectToken("kingdom.otherTasks[0].advisorPosition")?.Value<string>());
        Assert.Equal("Minister", report.SelectToken("kingdom.stats.advisors[0].position")?.Value<string>());
        Assert.Single((JArray)report.SelectToken("kingdom.settlements[0].artisans")!);
        Assert.Contains("kingdom.events", report["possibleSpoilers"]!.Values<string>());
    }

    [Fact]
    public async Task ExportsCurrentAlignmentAndSpentSpontaneousSlots()
    {
        var report = await ExportAsync("""
            {"m_MainCharacter":{"m_UniqueId":"hero"},"PartyCharacters":[{"m_UniqueId":"hero"}]}
            """, """
            {"m_EntityData":[{"UniqueId":"hero","Descriptor":{"Progression":{},
              "Alignment":{"m_History":[{"Direction":"LawfulNeutral"},{"Direction":"LawfulGood"}]},
              "m_Spellbooks":[
                {"Value":{"Blueprint":"sorcerer1","m_SpontaneousSlots":[0,0],"m_MemorizedSpells":[[],[{"Index":0,"Spell":null}]]}},
                {"Value":{"Blueprint":"cleric001","m_SpontaneousSlots":[0,0],
                  "m_MemorizedSpells":[[],[{"Index":0,"Spell":{"Blueprint":"spell001"}}]]}}]}}]}
            """);

        Assert.Equal("Lawful Good", report.SelectToken("characters[0].build.alignment")?.Value<string>());
        Assert.Equal([0, 0], report.SelectToken("characters[0].spellAvailability[0].savedSpontaneousSlots")!.Values<int>());
        Assert.Null(report.SelectToken("characters[0].spellAvailability[1].savedSpontaneousSlots"));
    }

    [Fact]
    public async Task ExportsLootLeftOnDeadUnitsWithoutNaturalWeapons()
    {
        const string area = "973dacf5a7642a04183f0f10539ce093";
        var report = await ExportAsync($$"""{"CurrentArea":"{{area}}"}""", "{}", ($"{area}.json", """
            {"m_MainState":{"m_EntityData":[
              {"UniqueId":"dead","m_IsInGame":true,"Descriptor":{"Blueprint":"wolf0001","State":{"LifeState":"Dead"},
                "m_Inventory":{"m_Items":[{"m_Blueprint":"pelt0001","m_Count":1,"m_InventorySlotIndex":0},
                  {"m_Blueprint":"bite0001","m_Count":1,"m_InventorySlotIndex":-1}]}}},
              {"UniqueId":"bare","Descriptor":{"State":{"LifeState":"Dead"},
                "m_Inventory":{"m_Items":[{"m_Blueprint":"bite0001","m_InventorySlotIndex":-1}]}}},
              {"UniqueId":"alive","Descriptor":{"State":{"LifeState":"Conscious"},
                "m_Inventory":{"m_Items":[{"m_Blueprint":"sword001","m_InventorySlotIndex":0}]}}}
            ]}}
            """));

        var source = Assert.Single((JArray)report.SelectToken("areaLoot.scenes[0].sources")!);
        Assert.Equal("corpse", source.Value<string>("kind"));
        Assert.Equal("wolf0001", source.Value<string>("unit"));
        Assert.Equal(["pelt0001"], source.SelectTokens("items[*].name").Values<string>());
    }

    [Theory]
    [InlineData("frFR", "frFR", "Rapidit\u00e9")]
    [InlineData("xxXX", "enGB", "Haste")]
    public async Task ListsDisplayedNamesOfTheSpellsInTheSave(string requested, string language, string displayed)
    {
        var report = await ExportAsync("{}", """
            {"m_EntityData":[{"UniqueId":"hero","Descriptor":{"m_Spellbooks":[{"Value":{"Blueprint":"spellbook001",
              "m_KnownSpells":[[{"Blueprint":"486eaff58293f6441a5c2759c4872f98"},{"Blueprint":"modded01"}]]}}]}}]}
            """, requested);

        Assert.Equal(language, report.SelectToken("spellNames.language")?.Value<string>());
        var name = Assert.Single(((JObject)report.SelectToken("spellNames.names")!).Properties());
        Assert.Equal("Haste", name.Name);
        Assert.Equal(displayed, name.Value.Value<string>());
    }

    [Fact]
    public async Task WatcherExportsOnlyNewSavesAndRetriesUnreadableOnes()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var output = Path.Combine(folder, "Output");
            var watcher = new AiExportWatcher(folder, output);
            var start = DateTime.UtcNow.AddHours(-1);
            Assert.Null(await watcher.CheckAsync());

            var first = WriteSave("first.zks", start);
            Assert.Equal(first, await watcher.CheckAsync());
            Assert.Null(await watcher.CheckAsync());

            WriteSave("first.zks", start.AddMinutes(1));
            Assert.Equal(first, await watcher.CheckAsync());

            var second = Path.Combine(folder, "second.zks");
            File.WriteAllText(second, "partial");
            File.SetLastWriteTimeUtc(second, start.AddMinutes(2));
            await Assert.ThrowsAsync<InvalidDataException>(watcher.CheckAsync);
            WriteSave("second.zks", start.AddMinutes(2));
            Assert.Equal(second, await watcher.CheckAsync());
            var json = File.ReadAllText(Path.Combine(output, "Kingmaker-AI.json"));
            Assert.Contains("second.zks", json);
            var saved = new DateTimeOffset(start.AddMinutes(2)).ToLocalTime();
            Assert.Contains($"\"fileModifiedAt\":\"{saved:yyyy-MM-ddTHH:mm:sszzz}\"", json);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        string WriteSave(string name, DateTime modified)
        {
            var path = Path.Combine(folder, name);
            File.Delete(path);
            CreateSave(path, "{}", "{}");
            File.SetLastWriteTimeUtc(path, modified);
            return path;
        }
    }

    private static Task<JObject> ExportAsync(string player, string party, params (string Name, string Json)[] entries) =>
        ExportAsync(player, party, null, entries);

    private static async Task<JObject> ExportAsync(string player, string party, string? language,
        params (string Name, string Json)[] entries)
    {
        var directory = Directory.CreateTempSubdirectory("kingmaker-ai-test-");
        try
        {
            var save = Path.Combine(directory.FullName, "test.zks");
            CreateSave(save, player, party, entries);
            var output = Path.Combine(directory.FullName, "Output");
            var path = await AiExport.WriteAsync(save, output, language);
            var json = await File.ReadAllTextAsync(path);

            Assert.Single(Directory.GetFiles(output));
            Assert.DoesNotContain('\n', json);
            return JObject.Parse(json);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void CreateSave(string path, string player, string party, params (string Name, string Json)[] entries)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        Add(zip, "player.json", player);
        Add(zip, "party.json", party);
        foreach (var (name, content) in entries)
            Add(zip, name, content);
    }

    private static void Add(ZipArchive zip, string name, string json)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(json);
    }
}
