using System.Text;
using PathfinderSaveParser.Models;
using Newtonsoft.Json.Linq;

namespace PathfinderSaveParser.Services;

/// <summary>
/// Parses inventory items from the shared stash (personal chest) and party shared inventory.
/// Provides both structured data (ParseData) and formatted text (ParseBothInventories/FormatInventory).
/// </summary>
public class InventoryParser
{
    private readonly BlueprintLookupService _blueprintLookup;
    private readonly ItemCategorizationService _categorization;
    private readonly ReportOptions _options;

    public InventoryParser(BlueprintLookupService blueprintLookup, ItemCategorizationService categorizationService, ReportOptions options)
    {
        _blueprintLookup = blueprintLookup;
        _categorization = categorizationService;
        _options = options;
    }

    /// <summary>
    /// Parses both inventories and returns structured data.
    /// This is the single source of truth for inventory parsing.
    /// </summary>
    public InventoryJson ParseData(ItemCollection? personalChest, JToken? partyJson, RefResolver? resolver = null)
    {
        return new InventoryJson
        {
            PersonalChest = BuildInventoryCollectionJson(ParseItemsFromCollection(personalChest)),
            SharedInventory = BuildInventoryCollectionJson(ParseItemsFromParty(partyJson, resolver))
        };
    }

    /// <summary>
    /// Parses both inventories and returns formatted text report.
    /// Uses ParseData() internally to avoid duplication.
    /// </summary>
    public string ParseBothInventories(ItemCollection? personalChest, JToken? partyJson, RefResolver? resolver = null)
    {
        var data = ParseData(personalChest, partyJson, resolver);
        return FormatInventory(data);
    }

    /// <summary>
    /// Formats an InventoryJson as text report.
    /// </summary>
    public string FormatInventory(InventoryJson inventory)
    {
        var sb = new StringBuilder();
        sb.AppendLine("INVENTORY");
        sb.AppendLine(new string('=', 80));
        sb.AppendLine();
        
        // Format Personal Chest
        sb.AppendLine("PERSONAL CHEST (SharedStash):");
        sb.AppendLine(new string('-', 80));
        if (inventory.PersonalChest != null && HasItems(inventory.PersonalChest))
        {
            FormatCategorizedItems(sb, inventory.PersonalChest);
        }
        else
        {
            sb.AppendLine("(empty)");
        }
        
        sb.AppendLine();
        sb.AppendLine();
        
        // Format Shared Party Inventory
        sb.AppendLine("SHARED PARTY INVENTORY:");
        sb.AppendLine(new string('-', 80));
        if (inventory.SharedInventory != null && HasItems(inventory.SharedInventory))
        {
            FormatCategorizedItems(sb, inventory.SharedInventory);
        }
        else
        {
            sb.AppendLine("(empty)");
        }
        
        return sb.ToString();
    }

    private bool HasItems(InventoryCollectionJson collection)
    {
        return (collection.Weapons?.Count > 0) ||
               (collection.Armor?.Count > 0) ||
               (collection.Accessories?.Count > 0) ||
               (collection.Usables?.Count > 0) ||
               (collection.Other?.Count > 0);
    }

    private List<(string blueprint, int count, List<string>? enchantments, string? jsonType)> ParseItemsFromCollection(ItemCollection? collection)
    {
        var items = new List<(string blueprint, int count, List<string>? enchantments, string? jsonType)>();
        if (collection?.Items == null || collection.Items.Count == 0) return items;

        foreach (var item in collection.Items)
        {
            if (item?.Blueprint == null) continue;
            
            List<string>? enchantments = null;
            if (item.Enchantments?.Facts != null && item.Enchantments.Facts.Any())
            {
                enchantments = new List<string>();
                foreach (var enchantRef in item.Enchantments.Facts)
                {
                    if (!string.IsNullOrEmpty(enchantRef.Blueprint))
                    {
                        var enchantName = _blueprintLookup.GetName(enchantRef.Blueprint);
                        if (enchantName != enchantRef.Blueprint)
                        {
                            enchantments.Add(enchantName);
                        }
                    }
                }
            }
            
            items.Add((item.Blueprint, item.Count, enchantments?.Any() == true ? enchantments : null, null));
        }
        
        return items;
    }

    private List<(string blueprint, int count, List<string>? enchantments, string? jsonType)> ParseItemsFromParty(JToken? partyJson, RefResolver? resolver)
    {
        var items = new List<(string blueprint, int count, List<string>? enchantments, string? jsonType)>();
        if (partyJson == null) return items;
        resolver ??= new RefResolver(partyJson);

        int failedItems = 0;
        int sharedItems = 0;
        int totalItems = 0;

        try
        {
            var entityData = partyJson["m_EntityData"];
            if (entityData == null || !entityData.Any()) return items;

            var firstEntity = resolver.Resolve(entityData.First);
            var descriptor = resolver.Resolve(firstEntity?["Descriptor"]);
            var inventory = resolver.Resolve(descriptor?["m_Inventory"]);
            var itemsArray = resolver.Resolve(inventory?["m_Items"]);

            if (itemsArray == null || !itemsArray.Any()) return items;

            totalItems = itemsArray.Count();
            foreach (var entry in itemsArray)
            {
                try
                {
                    if (resolver.Resolve(entry) is not JObject item) continue;

                    var slotIndex = item["m_InventorySlotIndex"]?.Value<int>();
                    if (slotIndex == null || slotIndex < 0) continue;

                    sharedItems++;

                    var blueprint = item["m_Blueprint"]?.Value<string>();
                    var count = item["m_Count"]?.Value<int>() ?? 1;
                    var jsonType = item["$type"]?.Value<string>();

                    if (!string.IsNullOrEmpty(blueprint))
                    {
                        var enchantments = new List<string>();
                        try
                        {
                            var enchantsToken = resolver.Resolve(item["m_Enchantments"]);
                            if (enchantsToken != null && enchantsToken.Type == JTokenType.Object)
                            {
                                var factsArray = resolver.Resolve(enchantsToken["m_Facts"]);
                                
                                if (factsArray != null && factsArray is JArray arr && arr.Any())
                                {
                                    foreach (var fact in arr)
                                    {
                                        var enchantBlueprint = resolver.Resolve(fact)?["Blueprint"]?.Value<string>();
                                        if (!string.IsNullOrEmpty(enchantBlueprint))
                                        {
                                            var enchantName = _blueprintLookup.GetName(enchantBlueprint);
                                            if (enchantName != enchantBlueprint)
                                            {
                                                enchantments.Add(enchantName);
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        catch
                        {
                            // If enchantment parsing fails, continue with empty enchantments list
                        }
                        
                        items.Add((blueprint, count, enchantments.Any() ? enchantments : null, jsonType));
                    }
                }
                catch
                {
                    failedItems++;
                    continue;
                }
            }

            if (failedItems > 0)
            {
                Console.WriteLine($"Warning: Failed to parse {failedItems} shared inventory items (out of {sharedItems} shared items from {totalItems} total)");
            }
        }
        catch (Exception)
        {
            return new List<(string blueprint, int count, List<string>? enchantments, string? jsonType)>();
        }

        return items;
    }

    /// <summary>
    /// Categorizes parsed items into an InventoryCollectionJson model.
    /// Uses 4-level priority: Blueprint Type → JSON $type → Equipment Type → Name-based fallback.
    /// </summary>
    private InventoryCollectionJson BuildInventoryCollectionJson(List<(string blueprint, int count, List<string>? enchantments, string? jsonType)> items)
    {
        var collection = new InventoryCollectionJson
        {
            Weapons = new List<InventoryItemJson>(),
            Armor = new List<InventoryItemJson>(),
            Accessories = new List<InventoryItemJson>(),
            Usables = new List<InventoryItemJson>(),
            Other = new List<InventoryItemJson>()
        };

        int skippedCount = 0;
        foreach (var (blueprint, count, enchantments, jsonType) in items)
        {
            var name = _blueprintLookup.GetName(blueprint);
            if (name == blueprint)
            {
                skippedCount++;
                continue; // Skip unknown items
            }

            var equipmentType = _blueprintLookup.GetEquipmentType(blueprint);
            var blueprintType = _blueprintLookup.GetBlueprintType(blueprint);
            var displayType = _categorization.GetDisplayType(blueprintType, equipmentType);
            var description = _options.ShowItemDescriptions ? _blueprintLookup.GetDescription(blueprint) : null;

            var item = new InventoryItemJson
            {
                Name = name,
                Type = displayType,
                Count = count,
                Enchantments = enchantments,
                Description = description
            };

            // Categorize using priority: 1) Blueprint type, 2) JSON $type, 3) equipment type, 4) name-based fallback
            var categoryFromBlueprint = _categorization.GetCategoryFromBlueprintType(blueprintType);
            var categoryFromJsonType = _categorization.GetCategoryFromJsonType(jsonType);
            
            if (categoryFromBlueprint == "Weapon")
                collection.Weapons!.Add(item);
            else if (categoryFromBlueprint == "Armor")
                collection.Armor!.Add(item);
            else if (categoryFromBlueprint == "Usable")
                collection.Usables!.Add(item);
            else if (categoryFromBlueprint == "Accessories")
                collection.Accessories!.Add(item);
            else if (categoryFromBlueprint == "Other")
                collection.Other!.Add(item);
            else if (categoryFromJsonType == "Weapon")
                collection.Weapons!.Add(item);
            else if (categoryFromJsonType == "Armor")
                collection.Armor!.Add(item);
            else if (categoryFromJsonType == "Usable")
                collection.Usables!.Add(item);
            else if (_categorization.IsWeapon(equipmentType))
                collection.Weapons!.Add(item);
            else if (_categorization.IsArmor(equipmentType))
                collection.Armor!.Add(item);
            else if (_categorization.IsUsable(name))
                collection.Usables!.Add(item);
            else if (_categorization.IsAccessory(name))
                collection.Accessories!.Add(item);
            else
                collection.Other!.Add(item);
        }

        collection.TotalItems = items.Sum(i => i.count);
        collection.UniqueItems = collection.Weapons!.Count + collection.Armor!.Count +
                                collection.Accessories!.Count + collection.Usables!.Count +
                                collection.Other!.Count;

        if (skippedCount > 0)
        {
            Console.WriteLine($"Warning: Skipped {skippedCount} items with unknown blueprints (not in database)");
        }

        return collection;
    }

    private void FormatCategorizedItems(StringBuilder sb, InventoryCollectionJson collection)
    {
        FormatItemCategory(sb, "WEAPONS:", collection.Weapons, showType: true);
        FormatItemCategory(sb, "ARMOR & SHIELDS:", collection.Armor, showType: true);
        FormatItemCategory(sb, "ACCESSORIES (Belts, Amulets, Rings, etc.):", collection.Accessories, showType: false);
        FormatItemCategory(sb, "USABLES (Potions, Scrolls, Flasks, etc.):", collection.Usables, showType: false);
        FormatItemCategory(sb, "OTHER ITEMS:", collection.Other, showType: false);

        // Summary
        sb.AppendLine(new string('-', 80));
        sb.AppendLine($"Total: {collection.TotalItems} items ({collection.UniqueItems} unique)");
        sb.AppendLine();
    }

    private void FormatItemCategory(StringBuilder sb, string header, List<InventoryItemJson>? items, bool showType)
    {
        if (items == null || items.Count == 0) return;

        sb.AppendLine(header);
        foreach (var item in items.OrderBy(i => i.Name))
        {
            var countStr = item.Count > 1 ? $" x{item.Count}" : "";
            var typeStr = showType && !string.IsNullOrEmpty(item.Type) ? $" [{item.Type}]" : "";
            var enchantStr = item.Enchantments != null && item.Enchantments.Any() ? $" ({string.Join(", ", item.Enchantments)})" : "";
            sb.AppendLine($"  {item.Name}{typeStr}{enchantStr}{countStr}");

            if (!string.IsNullOrEmpty(item.Description))
            {
                sb.AppendLine($"     {item.Description}");
                sb.AppendLine();
            }
        }
        sb.AppendLine();
    }
}
