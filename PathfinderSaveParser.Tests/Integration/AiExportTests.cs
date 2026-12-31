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
        var directory = Directory.CreateTempSubdirectory("kingmaker-ai-test-");
        try
        {
            var save = Path.Combine(directory.FullName, "test.zks");
            using (var zip = ZipFile.Open(save, ZipArchiveMode.Create))
            {
                Add(zip, "player.json", """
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
                    """);
                Add(zip, "party.json", """
                    {"m_EntityData":[{"UniqueId":"hero","Descriptor":{"m_Spellbooks":[{"Value":{
                      "Blueprint":"spellbook001","m_MemorizedSpells":[[],[
                        {"SpellLevel":1,"Available":false,"Spell":{"$ref":"spell"}}
                      ]],"m_KnownSpells":[[{"$id":"spell","Blueprint":"spell001"}]]
                    }}]}}]}
                    """);
            }

            var output = Path.Combine(directory.FullName, "Output");
            var path = await AiExport.WriteAsync(save, output);
            var json = await File.ReadAllTextAsync(path);
            var report = JObject.Parse(json);

            Assert.Single(Directory.GetFiles(output));
            Assert.DoesNotContain('\n', json);
            Assert.Equal("test.zks", report.SelectToken("save.file")?.Value<string>());
            Assert.Equal("Started", report.SelectToken("quests[0].status")?.Value<string>());
            Assert.Single((JArray)report.SelectToken("kingdom.events")!);
            Assert.Equal("Regent", report.SelectToken("kingdom.events[0].tasks[0].advisorPosition")?.Value<string>());
            Assert.Equal(29, report.SelectToken("kingdom.events[0].tasks[0].startedOnDay")?.Value<int>());
            Assert.Equal(36, report.SelectToken("kingdom.settlements[0].buildings[0].finishOnDay")?.Value<int>());
            Assert.Equal(false, report.SelectToken("characters[0].spellAvailability[0].prepared[0].available")?.Value<bool>());
            Assert.Contains("eventDeadlines", report["unknowns"]!.Values<string>());
        }
        finally
        {
            File.Delete(Path.Combine(directory.FullName, "test.zks"));
            var output = Path.Combine(directory.FullName, "Output");
            if (Directory.Exists(output))
            {
                File.Delete(Path.Combine(output, "Kingmaker-IA.json"));
                Directory.Delete(output);
            }
            directory.Delete();
        }
    }

    private static void Add(ZipArchive zip, string name, string json)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(json);
    }
}
