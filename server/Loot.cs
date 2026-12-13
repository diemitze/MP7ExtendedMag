using MP7ExtendedMag.Models;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace MP7ExtendedMag;

// Adds an item to every static container pool and loose spawn point that already holds a mirrored
// item, at factor times its weight. Bot loadouts are not touched.
[Injectable]
public class LootInjector(LocationTable locations, ISptLogger<LootInjector> logger)
{
    private const double Scale = 10;

    public void Queue(string tpl, LootSpawn spawn)
    {
        if (!MongoId.IsValidMongoId(spawn.Mirror))
        {
            logger.Error($"[MP7ExtendedMag] loot mirror '{spawn.Mirror}' is not a valid id, skipped");
            return;
        }

        var mirror = new MongoId(spawn.Mirror);
        var ours = new MongoId(tpl);
        foreach (var (name, location) in locations.GetDictionary())
        {
            if (location is null)
            {
                continue;
            }

            var map = name;
            if (spawn.Static && location.StaticLoot is not null)
            {
                location.StaticLoot.AddTransformer(statics =>
                {
                    try
                    {
                        foreach (var (_, details) in statics ?? [])
                        {
                            AddToContainer(details, mirror, ours, spawn.Factor);
                        }
                    }
                    catch (Exception ex)
                    {
                        logger.Error($"[MP7ExtendedMag] static loot on {map}: {ex.Message}");
                    }

                    return statics;
                });
            }

            if (spawn.Loose && location.LooseLoot is not null)
            {
                location.LooseLoot.AddTransformer(loose =>
                {
                    try
                    {
                        foreach (var point in loose?.Spawnpoints ?? [])
                        {
                            AddToSpawnpoint(point, mirror, ours, spawn.Factor);
                        }
                    }
                    catch (Exception ex)
                    {
                        logger.Error($"[MP7ExtendedMag] loose loot on {map}: {ex.Message}");
                    }

                    return loose;
                });
            }
        }

        logger.Info($"[MP7ExtendedMag] raid loot queued, mirrors {spawn.Mirror} at x{spawn.Factor}");
    }

    private static void AddToContainer(StaticLootDetails details, MongoId mirror, MongoId ours, double factor)
    {
        var pool = details.ItemDistribution?.ToList();
        var source = pool?.FirstOrDefault(d => d.Tpl == mirror);
        if (pool is null || source is null || pool.Any(d => d.Tpl == ours))
        {
            return;
        }

        // Weights are small, so scale the whole pool to leave room for a fractional share.
        var weight = (source.RelativeProbability ?? 0) * Scale * factor;
        foreach (var d in pool)
        {
            d.RelativeProbability = (d.RelativeProbability ?? 0) * (float)Scale;
        }

        pool.Add(new ItemDistribution { Tpl = ours, RelativeProbability = (float)Math.Max(1, Math.Round(weight)) });
        details.ItemDistribution = pool;
    }

    private static void AddToSpawnpoint(Spawnpoint point, MongoId mirror, MongoId ours, double factor)
    {
        var items = point.Template?.Items?.ToList();
        var distribution = point.ItemDistribution?.ToList();
        if (items is null || distribution is null)
        {
            return;
        }

        // Only roots carry a composed key; children (mods, cartridges) do not.
        var roots = items.Where(i => i.Template == mirror && !string.IsNullOrEmpty(i.ComposedKey)).ToList();
        if (roots.Count == 0 || items.Any(i => i.Template == ours))
        {
            return;
        }

        var weight = 0.0;
        foreach (var root in roots)
        {
            weight += distribution.Where(d => d.ComposedKey?.Key == root.ComposedKey)
                .Sum(d => d.RelativeProbability ?? 0);
        }

        if (weight <= 0)
        {
            return;
        }

        foreach (var d in distribution)
        {
            d.RelativeProbability = (d.RelativeProbability ?? 0) * (float)Scale;
        }

        var key = $"mp7ext-{ours}-{point.Template!.Id}";
        items.Add(new SptLootItem
        {
            Id = new MongoId(),
            Template = ours,
            ComposedKey = key,
            Upd = new Upd { StackObjectsCount = 1 },
        });
        distribution.Add(new LooseLootItemDistribution
        {
            ComposedKey = new ComposedKey { Key = key },
            RelativeProbability = (float)Math.Max(1, Math.Round(weight * Scale * factor)),
        });
        point.Template!.Items = items;
        point.ItemDistribution = distribution;
    }
}
