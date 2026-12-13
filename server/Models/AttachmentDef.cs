using System.Text.Json.Nodes;

namespace MP7ExtendedMag.Models;

// One new item, from config/attachments/*.json. Property names match the JSON keys.
public class AttachmentDef
{
    public string Id { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string CloneFrom { get; set; } = "";

    public string Name { get; set; } = "";
    public string ShortName { get; set; } = "";
    public string Description { get; set; } = "";

    public string? HandbookParent { get; set; }
    public double HandbookPrice { get; set; }
    public double? FleaPrice { get; set; }

    // Bundle key under bundles/. Until that file exists the clone's model is used.
    public string? Bundle { get; set; }

    // Magazines only: new cartridge count.
    public int? Capacity { get; set; }

    // Raw template properties merged over the clone's, with EFT's own key names.
    public JsonObject? Props { get; set; }

    // Allow it everywhere the clone is allowed (slot filters and conflict lists).
    public bool FitsLikeClone { get; set; }
    public List<SlotRef> FitsIn { get; set; } = [];

    public TraderOffer? Trader { get; set; }

    // Raid loot: spawns wherever the mirrored item does, at a fraction of its weight.
    public LootSpawn? Loot { get; set; }
}

public class LootSpawn
{
    public string Mirror { get; set; } = "";
    public double Factor { get; set; } = 0.25;
    public bool Static { get; set; } = true;
    public bool Loose { get; set; } = true;
}

public class SlotRef
{
    public string Item { get; set; } = "";
    public string Slot { get; set; } = "";
}

public class TraderOffer
{
    public string Trader { get; set; } = "";
    public int Loyalty { get; set; } = 1;
    public double Price { get; set; }
    public string Currency { get; set; } = "RUB";
    public string? AssortId { get; set; }
}

// One change to an existing item, from config/compat/*.json.
public class CompatPatch
{
    public string Item { get; set; } = "";
    public string Slot { get; set; } = "";
    public List<string> Allow { get; set; } = [];

    // Creates the slot when the item does not have it yet.
    public bool CreateSlot { get; set; }
    public bool Required { get; set; }
}
