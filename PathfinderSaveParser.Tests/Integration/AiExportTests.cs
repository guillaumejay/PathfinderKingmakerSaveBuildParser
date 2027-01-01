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

    private static async Task<JObject> ExportAsync(string player, string party, params (string Name, string Json)[] entries)
    {
        var directory = Directory.CreateTempSubdirectory("kingmaker-ai-test-");
        try
        {
            var save = Path.Combine(directory.FullName, "test.zks");
            using (var zip = ZipFile.Open(save, ZipArchiveMode.Create))
            {
                Add(zip, "player.json", player);
                Add(zip, "party.json", party);
                foreach (var (name, content) in entries)
                    Add(zip, name, content);
            }
            var output = Path.Combine(directory.FullName, "Output");
            var path = await AiExport.WriteAsync(save, output);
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

    private static void Add(ZipArchive zip, string name, string json)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(json);
    }
}
