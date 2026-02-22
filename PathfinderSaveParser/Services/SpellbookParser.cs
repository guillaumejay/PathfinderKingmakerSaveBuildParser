using Newtonsoft.Json.Linq;
using System.Text;
using PathfinderSaveParser.Models;

namespace PathfinderSaveParser.Services;

/// <summary>
/// Parses spellbook information from character data.
/// Provides both structured data (ParseData) and formatted text (ParseSpellbooks/FormatSpellbooks).
/// </summary>
public class SpellbookParser
{
    private readonly BlueprintLookupService _blueprintLookup;
    private readonly RefResolver _resolver;
    private readonly ReportOptions _options;

    public SpellbookParser(BlueprintLookupService blueprintLookup, RefResolver resolver, ReportOptions options)
    {
        _blueprintLookup = blueprintLookup;
        _resolver = resolver;
        _options = options;
    }

    /// <summary>
    /// Parses spellbooks from a character descriptor and returns structured data.
    /// This is the single source of truth for spellbook parsing.
    /// </summary>
    public List<SpellbookJson>? ParseData(JToken? descriptor)
    {
        if (descriptor == null) return null;

        var spellbooksToken = descriptor["m_Spellbooks"];
        if (spellbooksToken == null || !spellbooksToken.HasValues) return null;

        var spellbooks = new List<SpellbookJson>();

        foreach (var spellbookEntry in spellbooksToken)
        {
            var spellbookData = spellbookEntry["Value"];
            if (spellbookData == null) continue;

            var resolved = _resolver.Resolve(spellbookData);
            if (resolved == null) continue;

            var parsed = ParseSingleSpellbookData(resolved);
            if (parsed != null)
            {
                spellbooks.Add(parsed);
            }
        }

        return spellbooks.Any() ? spellbooks : null;
    }

    /// <summary>
    /// Parses spellbooks and returns formatted text report.
    /// Uses ParseData() internally to avoid duplication.
    /// </summary>
    public string ParseSpellbooks(JToken? descriptor)
    {
        var data = ParseData(descriptor);
        if (data == null || !data.Any()) return "";
        return FormatSpellbooks(data);
    }

    /// <summary>
    /// Formats a list of SpellbookJson objects as text report.
    /// </summary>
    public string FormatSpellbooks(List<SpellbookJson> spellbooks)
    {
        var sb = new StringBuilder();
        sb.AppendLine("SPELLCASTING");
        sb.AppendLine(new string('=', 80));

        foreach (var spellbook in spellbooks)
        {
            sb.AppendLine();
            sb.AppendLine($"{spellbook.ClassName} (Caster Level {spellbook.CasterLevel})");
            sb.AppendLine(new string('-', 60));

            // Spell slots
            FormatSpellSlots(spellbook, sb);

            // Known spells
            FormatKnownSpells(spellbook, sb);
        }

        return sb.ToString();
    }

    private SpellbookJson? ParseSingleSpellbookData(JToken spellbook)
    {
        var blueprintId = spellbook["Blueprint"]?.ToString();
        if (string.IsNullOrEmpty(blueprintId)) return null;

        var spellbookName = _blueprintLookup.GetName(blueprintId);
        var casterLevel = spellbook["m_CasterLevelInternal"]?.Value<int>() ?? 0;

        var json = new SpellbookJson
        {
            ClassName = spellbookName,
            CasterLevel = casterLevel,
            SpellSlotsPerDay = new Dictionary<int, int>(),
            KnownSpells = new Dictionary<int, List<string>>(),
            DomainSlotLevels = new List<int>()
        };

        // Determine domain spell levels
        var domainLevels = GetDomainSpellLevels(spellbook);
        json.DomainSlotLevels = domainLevels.OrderBy(l => l).ToList();

        // Parse spell slots (spontaneous or prepared)
        var isSpontaneous = HasSpontaneousSlots(spellbook);
        if (isSpontaneous)
        {
            ParseSpontaneousSlotsData(spellbook, json);
        }
        else
        {
            ParsePreparedSlotsData(spellbook, json);
        }

        // Parse known spells (including domain spells)
        ParseKnownSpellsData(spellbook, json);

        return json;
    }

    private bool HasSpontaneousSlots(JToken spellbook)
    {
        var spontaneousSlots = spellbook["m_SpontaneousSlots"];
        if (spontaneousSlots == null || !spontaneousSlots.HasValues) return false;

        foreach (var slot in spontaneousSlots)
        {
            if (slot.Value<int>() > 0) return true;
        }

        return false;
    }

    private HashSet<int> GetDomainSpellLevels(JToken spellbook)
    {
        var result = new HashSet<int>();
        var specialSpells = spellbook["m_SpecialSpells"];
        
        if (specialSpells == null || !specialSpells.HasValues)
            return result;

        int level = 0;
        foreach (var levelSpells in specialSpells)
        {
            if (levelSpells != null && levelSpells.HasValues && levelSpells.Any())
            {
                result.Add(level);
            }
            level++;
        }

        return result;
    }

    private void ParseSpontaneousSlotsData(JToken spellbook, SpellbookJson json)
    {
        var spontaneousSlots = spellbook["m_SpontaneousSlots"];
        if (spontaneousSlots == null) return;

        int level = 0;
        foreach (var slot in spontaneousSlots)
        {
            var count = slot.Value<int>();
            if (count > 0)
            {
                json.SpellSlotsPerDay![level] = count;
            }
            level++;
        }
    }

    private void ParsePreparedSlotsData(JToken spellbook, SpellbookJson json)
    {
        var memorizedSpells = spellbook["m_MemorizedSpells"];
        if (memorizedSpells == null) return;

        int level = 0;
        foreach (var levelSlots in memorizedSpells)
        {
            if (levelSlots.HasValues)
            {
                int count = levelSlots.Count();
                if (count > 0)
                {
                    json.SpellSlotsPerDay![level] = count;
                }
            }
            level++;
        }
    }

    private void ParseKnownSpellsData(JToken spellbook, SpellbookJson json)
    {
        var knownSpells = spellbook["m_KnownSpells"];
        var specialSpells = spellbook["m_SpecialSpells"];

        if ((knownSpells == null || !knownSpells.HasValues) && 
            (specialSpells == null || !specialSpells.HasValues))
        {
            return;
        }

        int maxLevel = Math.Max(
            knownSpells?.Count() ?? 0, 
            specialSpells?.Count() ?? 0
        );

        for (int i = 0; i < maxLevel; i++)
        {
            var spells = new List<string>();

            // Collect domain/special spell names first
            var domainSpellNames = new HashSet<string>();
            if (specialSpells != null && i < specialSpells.Count())
            {
                var levelSpecialSpells = specialSpells.ElementAtOrDefault(i);
                if (levelSpecialSpells != null && levelSpecialSpells.HasValues)
                {
                    foreach (var spell in levelSpecialSpells)
                    {
                        var spellBlueprint = spell["Blueprint"]?.ToString();
                        if (!string.IsNullOrEmpty(spellBlueprint))
                        {
                            var spellName = _blueprintLookup.GetName(spellBlueprint);
                            if (!string.IsNullOrEmpty(spellName) && 
                                !spellName.StartsWith("Blueprint_") && 
                                spellName != "None")
                            {
                                domainSpellNames.Add(spellName);
                            }
                        }
                    }
                }
            }

            // Track which domain spells also appear in regular list
            var matchedDomainSpells = new HashSet<string>();

            // Add regular known spells
            if (knownSpells != null && i < knownSpells.Count())
            {
                var levelSpells = knownSpells.ElementAtOrDefault(i);
                if (levelSpells != null && levelSpells.HasValues)
                {
                    foreach (var spell in levelSpells)
                    {
                        var spellBlueprint = spell["Blueprint"]?.ToString();
                        if (!string.IsNullOrEmpty(spellBlueprint))
                        {
                            var spellName = _blueprintLookup.GetName(spellBlueprint);
                            if (!string.IsNullOrEmpty(spellName) && 
                                !spellName.StartsWith("Blueprint_") && 
                                spellName != "None")
                            {
                                spells.Add(spellName);
                                if (domainSpellNames.Contains(spellName))
                                {
                                    matchedDomainSpells.Add(spellName);
                                }
                            }
                        }
                    }
                }
            }

            // Add domain-only spells (those not already in the regular list)
            foreach (var domainSpell in domainSpellNames)
            {
                if (!matchedDomainSpells.Contains(domainSpell))
                {
                    spells.Add(domainSpell + " (Domain)");
                }
                else
                {
                    // Spell exists in both regular and domain lists — mark it as domain
                    int idx = spells.IndexOf(domainSpell);
                    if (idx >= 0)
                    {
                        spells[idx] = domainSpell + " (Domain)";
                    }
                }
            }

            if (spells.Any())
            {
                json.KnownSpells![i] = spells;
            }
        }
    }

    private void FormatSpellSlots(SpellbookJson spellbook, StringBuilder sb)
    {
        sb.AppendLine("Spell Slots per Day:");

        if (spellbook.SpellSlotsPerDay?.Any() == true)
        {
            foreach (var kvp in spellbook.SpellSlotsPerDay.OrderBy(k => k.Key))
            {
                var hasDomain = spellbook.DomainSlotLevels?.Contains(kvp.Key) == true;
                if (hasDomain && kvp.Value > 1)
                {
                    var baseSlots = kvp.Value - 1;
                    sb.AppendLine($"  Level {kvp.Key}: {baseSlots} slot{(baseSlots != 1 ? "s" : "")} + 1 domain slot");
                }
                else
                {
                    sb.AppendLine($"  Level {kvp.Key}: {kvp.Value} slot{(kvp.Value != 1 ? "s" : "")}");
                }
            }
        }
        else
        {
            sb.AppendLine("  (No spell slots available)");
        }
    }

    private void FormatKnownSpells(SpellbookJson spellbook, StringBuilder sb)
    {
        if (spellbook.KnownSpells == null || !spellbook.KnownSpells.Any())
        {
            return;
        }

        sb.AppendLine();
        sb.AppendLine("Known Spells:");

        bool hasAnySpells = false;
        foreach (var kvp in spellbook.KnownSpells.OrderBy(k => k.Key))
        {
            if (kvp.Value.Any())
            {
                hasAnySpells = true;
                sb.AppendLine($"  Level {kvp.Key}: {string.Join(", ", kvp.Value)}");
            }
        }

        if (!hasAnySpells)
        {
            sb.AppendLine("  (No spells known)");
        }
    }
}
