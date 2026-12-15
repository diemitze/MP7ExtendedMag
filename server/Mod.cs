using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MP7ExtendedMag.Models;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Server;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Modding.Custom;
using SPTarkov.Server.Core.Utils;
using Range = SemanticVersioning.Range;
using SysPath = System.IO.Path;

namespace MP7ExtendedMag;

public record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.20fpsguy.mp7extendedmag";
    public string Name { get; init; } = "MP7ExtendedMag";
    public string Author { get; init; } = "20fpsguy";
    public List<string>? Contributors { get; init; }
    public SemanticVersioning.Version Version { get; init; } =
        new(typeof(ModMetadata).Assembly.GetName().Version!.ToString(3));
    public Range SptVersion { get; init; } = new("~4.1.0");
    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, Range>? ModDependencies { get; init; }
    public string? Url { get; init; }
    public string License { get; init; } = "MIT";
    public bool HasPrepatcher { get; init; }
}

[Injectable(InjectionType.Singleton)]
public class AttachmentLoaderHolder
{
    public AttachmentLoader? Loader { get; set; }
}

[Injectable(TypePriority = OnLoadOrder.PostLoad + 100000)]
public class LateFitter(AttachmentLoaderHolder holder) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        holder.Loader?.LateFit();
        return Task.CompletedTask;
    }
}

// Below SaveCallbacks so CustomItemService still accepts new items, and below
// HandbookCallbacks so the handbook entries land before it caches.
[Injectable(TypePriority = OnLoadOrder.HandbookCallbacks - 10)]
public class AttachmentLoader(
    CustomItemService customItemService,
    TemplateTable templateTable,
    TradersTable tradersTable,
    LootInjector lootInjector,
    AttachmentLoaderHolder holder,
    JsonUtil jsonUtil,
    ModHelper modHelper,
    ISptLogger<AttachmentLoader> logger) : IOnLoad
{
    private const string Tag = "[MP7ExtendedMag]";
    private const string SlotProto = "55d30c4c4bdc2db4468b457e";

    private static readonly Dictionary<string, string> Traders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["prapor"] = "54cb50c76803fa8b248b4571",
        ["therapist"] = "54cb57776803fa99248b456e",
        ["fence"] = "579dc571d53a0658a154fbec",
        ["skier"] = "58330581ace78e27b8b10cee",
        ["peacekeeper"] = "5935c25fb3acc3127c3d8cd9",
        ["mechanic"] = "5a7c2eca46aef81a7ca2145d",
        ["ragman"] = "5ac3b934156ae10c4430e83c",
        ["jaeger"] = "5c0647fdd443bc2504c2d371",
        ["ref"] = "6617beeaa9cfa777ca915b7c",
    };

    private static readonly Dictionary<string, string> Currencies = new(StringComparer.OrdinalIgnoreCase)
    {
        ["RUB"] = "5449016a4bdc2d6f028b456f",
        ["USD"] = "5696686a4bdc2da3298b456a",
        ["EUR"] = "569668774bdc2da2298b4568",
    };

    private static readonly JsonSerializerOptions ConfigJson = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private string _modDir = "";

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        holder.Loader = this;
        // An unhandled throw here stops the server, so nothing escapes.
        try
        {
            _modDir = modHelper.GetAbsolutePathToModFolder(Assembly.GetExecutingAssembly());
            var defs = Load<AttachmentDef>("attachments").Where(d => d.Enabled).ToList();
            var created = defs.Count(Create);
            var patches = Load<CompatPatch>("compat");
            var patched = patches.Count(Apply);
            logger.Info($"{Tag} {created}/{defs.Count} attachments added, {patched}/{patches.Count} compat patches applied");
        }
        catch (Exception ex)
        {
            logger.Error($"{Tag} load failed: {ex}");
        }

        return Task.CompletedTask;
    }

    // Every .json in the folder holds one entry or an array of them.
    private List<T> Load<T>(string folder)
    {
        var dir = SysPath.Join(_modDir, "config", folder);
        var result = new List<T>();
        if (!Directory.Exists(dir))
        {
            return result;
        }

        foreach (var file in Directory.GetFiles(dir, "*.json").Order())
        {
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(file), documentOptions: new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                });
                if (node is JsonArray array)
                {
                    result.AddRange(array.Select(n => n.Deserialize<T>(ConfigJson)!));
                }
                else if (node is not null)
                {
                    result.Add(node.Deserialize<T>(ConfigJson)!);
                }
            }
            catch (Exception ex)
            {
                logger.Error($"{Tag} {SysPath.GetFileName(file)}: {ex.Message}");
            }
        }

        return result;
    }

    // Other mods (trader weapon variants, e.g. ISB Aishi) clone the vanilla guns after this loader
    // runs, so their magazine filters miss the new item. Re-run once everything else has loaded.
    internal void LateFit()
    {
        try
        {
            _modDir = modHelper.GetAbsolutePathToModFolder(Assembly.GetExecutingAssembly());
            foreach (var def in Load<AttachmentDef>("attachments").Where(d => d.Enabled && d.FitsLikeClone))
            {
                if (templateTable.Items.ContainsKey(def.Id))
                {
                    FitLikeClone(def.Id, def.CloneFrom);
                }
            }
        }
        catch (Exception ex)
        {
            logger.Error($"{Tag} late fit failed: {ex}");
        }
    }

    private bool Create(AttachmentDef def)
    {
        var label = string.IsNullOrEmpty(def.Name) ? def.Id : def.Name;
        if (!MongoId.IsValidMongoId(def.Id))
        {
            logger.Error($"{Tag} '{label}': id '{def.Id}' is not a 24-char hex id, skipped");
            return false;
        }

        if (!MongoId.IsValidMongoId(def.CloneFrom) || !templateTable.Items.TryGetValue(def.CloneFrom, out var donor))
        {
            logger.Error($"{Tag} '{label}': cloneFrom '{def.CloneFrom}' is not in the item DB, skipped");
            return false;
        }

        var result = customItemService.CreateItemFromClone(new NewItemFromCloneDetails
        {
            ItemTplToClone = def.CloneFrom,
            ParentId = donor.Parent,
            NewId = def.Id,
            NewItemName = def.Name,
            HandbookParentId = def.HandbookParent ?? HandbookParentOf(def.CloneFrom),
            HandbookPriceRoubles = def.HandbookPrice,
            FleaPriceRoubles = def.FleaPrice ?? def.HandbookPrice,
            Locales = new Dictionary<string, LocaleDetails>
            {
                ["en"] = new() { Name = def.Name, ShortName = def.ShortName, Description = def.Description },
            },
        }, Assembly.GetExecutingAssembly());

        if (result.Success != true)
        {
            logger.Error($"{Tag} could not create '{label}': {string.Join("; ", result.Errors ?? [])}");
            return false;
        }

        var item = templateTable.Items[def.Id];
        if (def.Props is not null)
        {
            MergeProps(item, def.Props);
        }

        var hasBundle = def.Bundle is not null && File.Exists(SysPath.Join(_modDir, "bundles", def.Bundle));
        if (hasBundle)
        {
            item.Properties!.Prefab = new Prefab { Path = def.Bundle, Rcid = "" };
        }

        if (def.Capacity is { } capacity)
        {
            SetCapacity(item, capacity, label);
        }

        // The clone shares the donor's slot ids, which have to be unique per template.
        foreach (var slot in AllSlots(item))
        {
            slot.Id = DeriveId(def.Id, slot.Name ?? "");
            slot.Parent = def.Id;
        }

        if (def.FitsLikeClone)
        {
            FitLikeClone(def.Id, def.CloneFrom);
        }

        foreach (var target in def.FitsIn)
        {
            AllowIn(target.Item, target.Slot, def.Id, create: false, required: false, label);
        }

        if (def.Trader is not null)
        {
            Sell(def, label);
        }

        if (def.Loot is not null)
        {
            lootInjector.Queue(def.Id, def.Loot);
        }

        logger.Info($"{Tag}   {label} ({(hasBundle ? "custom model" : "clone's model")})");
        return true;
    }

    private string? HandbookParentOf(string tpl)
    {
        return templateTable.Handbook?.Items?.FirstOrDefault(h => h.Id == tpl)?.ParentId;
    }

    // Round-trips through the server's own serializer, so any key EFT knows works, typed or not.
    private void MergeProps(TemplateItem item, JsonObject props)
    {
        var current = JsonNode.Parse(jsonUtil.Serialize(item.Properties)!)!.AsObject();
        foreach (var (key, value) in props)
        {
            current[key] = value?.DeepClone();
        }

        item.Properties = jsonUtil.Deserialize<TemplateItemProperties>(current.ToJsonString());
    }

    private void SetCapacity(TemplateItem item, int capacity, string label)
    {
        var cartridges = item.Properties?.Cartridges?.FirstOrDefault();
        if (cartridges is null)
        {
            logger.Warning($"{Tag} '{label}': capacity set but the clone has no cartridges slot");
            return;
        }

        cartridges.MaxCount = capacity;
    }

    private static IEnumerable<Slot> AllSlots(TemplateItem item)
    {
        var p = item.Properties;
        return (p?.Slots ?? []).Concat(p?.Chambers ?? []).Concat(p?.Cartridges ?? []);
    }

    internal void FitLikeClone(string newTpl, string donorTpl)
    {
        MongoId donor = donorTpl;
        MongoId added = newTpl;
        foreach (var other in templateTable.Items.Values)
        {
            foreach (var filter in AllSlots(other).SelectMany(s => s.Properties?.Filters ?? []))
            {
                if (filter.Filter?.Contains(donor) == true && !filter.Filter.Contains(added))
                {
                    filter.Filter.Add(added);
                }
            }

            if (other.Properties?.ConflictingItems?.Contains(donor) == true && !other.Properties.ConflictingItems.Contains(added))
            {
                other.Properties.ConflictingItems.Add(added);
            }
        }
    }

    private bool AllowIn(string itemTpl, string slotName, string tpl, bool create, bool required, string label)
    {
        if (!MongoId.IsValidMongoId(itemTpl) || !templateTable.Items.TryGetValue(itemTpl, out var target) || target.Properties is null)
        {
            logger.Warning($"{Tag} '{label}': item {itemTpl} not found");
            return false;
        }

        var slot = target.Properties.Slots?.FirstOrDefault(s => s.Name == slotName);
        if (slot is null)
        {
            if (!create)
            {
                logger.Warning($"{Tag} '{label}': {itemTpl} has no slot '{slotName}' (use a compat patch with createSlot)");
                return false;
            }

            slot = new Slot
            {
                Name = slotName,
                Id = DeriveId(itemTpl, slotName),
                Parent = itemTpl,
                Properties = new SlotProperties { Filters = [new SlotFilter { Filter = [] }] },
                Required = required,
                MergeSlotWithChildren = false,
                Prototype = SlotProto,
            };
            target.Properties.Slots = (target.Properties.Slots ?? []).Append(slot).ToList();
        }

        var filter = slot.Properties?.Filters?.FirstOrDefault();
        if (filter is null)
        {
            logger.Warning($"{Tag} '{label}': slot '{slotName}' on {itemTpl} has no filter");
            return false;
        }

        filter.Filter ??= [];
        if (!filter.Filter.Contains(tpl))
        {
            filter.Filter.Add(tpl);
        }

        return true;
    }

    private bool Apply(CompatPatch patch)
    {
        var label = $"compat {patch.Item}/{patch.Slot}";
        var ok = true;
        foreach (var tpl in patch.Allow)
        {
            ok &= AllowIn(patch.Item, patch.Slot, tpl, patch.CreateSlot, patch.Required, label);
        }

        return ok;
    }

    private void Sell(AttachmentDef def, string label)
    {
        var offer = def.Trader!;
        var traderId = Traders.GetValueOrDefault(offer.Trader, offer.Trader);
        if (!MongoId.IsValidMongoId(traderId) || !tradersTable.TryGetValue(traderId, out var trader) || trader.Assort is null)
        {
            logger.Warning($"{Tag} '{label}': trader '{offer.Trader}' not found, not sold");
            return;
        }

        var currency = Currencies.GetValueOrDefault(offer.Currency, offer.Currency);
        var assortId = offer.AssortId ?? DeriveId(def.Id, "assort");
        trader.Assort.Items.Add(new Item
        {
            Id = assortId,
            Template = def.Id,
            ParentId = "hideout",
            SlotId = "hideout",
            Upd = new Upd { UnlimitedCount = true, StackObjectsCount = 9999999 },
        });
        trader.Assort.BarterScheme[assortId] = [[new BarterScheme { Count = offer.Price, Template = currency }]];
        trader.Assort.LoyalLevelItems[assortId] = offer.Loyalty;
    }

    // Stable ids so slot and assort ids survive restarts without being written in the config.
    private static string DeriveId(string seed, string salt)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes($"{seed}:{salt}"));
        return Convert.ToHexStringLower(hash)[..24];
    }
}
