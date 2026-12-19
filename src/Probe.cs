using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using ProcGenGame;
using UnityEngine;

namespace OniProbe
{
    internal static class Probe
    {
        private const BindingFlags Priv = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>
        /// 水泉类型（所有产水的泉/喷口）。
        /// 不含液氯/液态CO2/污染氧/氢气/天然气/金属/火山/油井。
        /// </summary>
        private static readonly HashSet<string> WaterGeysers = new HashSet<string>
        {
            "steam",            // 蒸汽喷孔
            "hot_steam",        // 高温蒸汽喷孔
            "hot_water",        // 水泉
            "slush_water",      // 低温水泉(冰水)
            "filthy_water",     // 污水泉
            "slush_salt_water", // 低温盐水泉(冰盐水)
            "salt_water",       // 盐水泉
        };

        /// <summary>温水泉：产出常温水/可直接取用的水源(不含冰原低温水与蒸汽)。</summary>
        private static readonly HashSet<string> WarmWaterGeysers = new HashSet<string>
        {
            "filthy_water",  // 污水泉 ~30C
            "salt_water",    // 盐水泉 ~30C
            "hot_water",     // 清水泉 ~80C
        };

        /// <summary>
        /// 原版(无 DLC)随机泉池 = 20 种。依据：GeyserGenericConfig.GenerateConfigs() 的 27 项里，
        /// molten_aluminum/tungsten/niobium/cobalt、liquid_sulfur、murky_brine 为 DLC 专属，
        /// chlorine_gas_cool 只固定生成在 Relica，故 vanilla 池为下面 20 项(顺序即 configs 顺序)。
        /// </summary>
        private static readonly string[] VanillaGeyserPool =
        {
            "steam", "hot_steam", "hot_water", "slush_water", "filthy_water",
            "slush_salt_water", "salt_water", "small_volcano", "big_volcano",
            "liquid_co2", "hot_co2", "hot_hydrogen", "hot_po2", "slimy_po2",
            "chlorine_gas", "methane", "molten_copper", "molten_iron", "molten_gold",
            "oil_drip",
        };

        private static WorldGen.OfflineCallbackFunction _cb =
            (StringKey key, float percent, WorldGenProgressStages.Stages stage) => true;

        public static void Run(string[] args)
        {
            Console.WriteLine("[ok] loaded " + typeof(WorldGen).Assembly.FullName);

            var loadSettings = typeof(WorldGen)
                .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .First(m => m.Name == "LoadSettings");
            loadSettings.Invoke(null, new object[] { false });
            EnsureElements();

            if (args.Length > 0 && args[0] == "batch")
            {
                Batch(args);
                return;
            }

            Single(args);
        }

        /// <summary>
        /// RenderToMap -> WorldgenSimData.Init 需要 ElementLoader.elements / elementTable。
        /// 游戏里由 ElementLoader.Load 从 YAML 建表；这里照做，只把 SubstanceTable(Unity 资源)传 null，
        /// 配合已打补丁的 ManifestSubstanceForElement(直接返回 true) 跳过 Substance 绑定。
        /// </summary>
        private static void EnsureElements()
        {
            var loader = typeof(WorldGen).Assembly.GetType("ElementLoader");
            if (loader == null) throw new InvalidOperationException("ElementLoader type not found");

            var collect = loader.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .First(m => m.Name == "CollectElementsFromYAML");
            var entries = (IEnumerable)collect.Invoke(null, null);

            var substanceTable = typeof(WorldGen).Assembly.GetType("SubstanceTable");
            var dict = (IDictionary)Activator.CreateInstance(
                typeof(Dictionary<,>).MakeGenericType(typeof(string), substanceTable));

            int count = 0;
            foreach (var e in entries)
            {
                var dlc = (string)e.GetType().GetProperty("dlcId").GetValue(e);
                if (!dict.Contains(dlc))
                {
                    dict[dlc] = null;
                }
                count++;
            }

            var load = loader.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .First(m => m.Name == "Load");
            load.Invoke(null, new object[] { new Hashtable(), dict });
            Console.WriteLine($"[elements] yaml entries={count} dlcKeys={dict.Count}");
        }

        private static void Single(string[] args)
        {
            string clusterId = args.Length > 0 ? args[0] : "clusters/SandstoneDefault";
            int seed = args.Length > 1 ? int.Parse(args[1]) : 741346036;

            Vector2I basePos;
            int startPoi;
            var hits = Evaluate(clusterId, seed, true, out basePos, out startPoi);
            Console.WriteLine($"[geyser] total = {hits.Count} base=({basePos.x},{basePos.y})");
            foreach (var g in hits.GroupBy(h => h.World).OrderBy(g => g.Key))
            {
                Console.WriteLine($"  -- world {g.Key} --");
                foreach (var h in g)
                {
                    Console.WriteLine($"    {(h.Random ? "RANDOM" : "FIXED ")} pos=({h.X},{h.Y}) -> {h.Type}");
                }
            }
            double cold = NearestColdWater(hits.Where(h => h.World == 0).ToList(), basePos);
            Console.WriteLine($"[coldwater] nearest={(cold < 0 ? "-" : cold.ToString("F1"))} (<=100 required)");
            PrintVerdict(seed, hits);
        }

        private static void Batch(string[] args)
        {
            string clusterId = args.Length > 1 ? args[1] : "clusters/SandstoneDefault";
            int start = args.Length > 2 ? int.Parse(args[2]) : 1;
            int count = args.Length > 3 ? int.Parse(args[3]) : 10;
            string outPath = args.Length > 4 ? args[4] : "seeds.csv";

            Console.WriteLine($"[batch] cluster={clusterId} seeds={start}..{start + count - 1} out={outPath}");

            using var w = new StreamWriter(outPath, false, new UTF8Encoding(true));
            w.WriteLine("seed,baseX,baseY,startWater,startWarm,startSteam,startPoi,waterCount,goldCount,ironCount,volcanoCount,copperCount,co2Count,h2Count,saltCount,coldWaterDist,ok,allGeysers");

            var sw = Stopwatch.StartNew();
            int matched = 0, failed = 0;
            for (int i = 0; i < count; i++)
            {
                int seed = start + i;
                List<GeyserHit> hits;
                Vector2I basePos;
                int startPoi;
                try
                {
                    hits = Evaluate(clusterId, seed, false, out basePos, out startPoi);
                }
                catch (Exception e)
                {
                    failed++;
                    Console.Error.WriteLine($"[seed {seed}] FAILED: {(e.InnerException ?? e).GetType().Name} {(e.InnerException ?? e).Message}");
                    continue;
                }

                // 起始星(序号 0)的水源构成：温水泉=可直接取用，蒸汽=需冷凝
                var startHits = hits.Where(h => h.World == 0).ToList();
                int startWater = startHits.Count(h => WaterGeysers.Contains(h.Type));
                int startWarm = startHits.Count(h => WarmWaterGeysers.Contains(h.Type));
                int startSteam = startHits.Count(h => h.Type == "steam" || h.Type == "hot_steam");

                var water = hits.Where(h => WaterGeysers.Contains(h.Type)).ToList();
                int gold = hits.Count(h => h.Type == "molten_gold");
                int iron = hits.Count(h => h.Type == "molten_iron");
                int volc = hits.Count(h => h.Type == "small_volcano" || h.Type == "big_volcano");
                int copper = hits.Count(h => h.Type == "molten_copper");
                int co2 = hits.Count(h => h.Type == "liquid_co2" || h.Type == "hot_co2");
                int h2 = hits.Count(h => h.Type == "hot_hydrogen");
                int salt = hits.Count(h => h.Type == "salt_water");
                double coldDist = NearestColdWater(startHits, basePos);

                bool ok = gold >= 1 && iron >= 1 && volc >= 1 && copper >= 1 && co2 >= 1 && h2 >= 1
                          && salt >= 1;
                if (ok) matched++;
                w.WriteLine(string.Join(",",
                    seed, basePos.x, basePos.y, startWater, startWarm, startSteam, startPoi,
                    water.Count, gold, iron, volc, copper, co2, h2, salt,
                    coldDist.ToString("F1", System.Globalization.CultureInfo.InvariantCulture),
                    ok ? 1 : 0,
                    string.Join("|", hits.OrderBy(h => h.Type).Select(h => h.Type))));
                w.Flush();

                if ((i + 1) % 10 == 0 || i + 1 == count)
                {
                    double per = sw.Elapsed.TotalSeconds / (i + 1);
                    Console.WriteLine($"[progress] {i + 1}/{count} matched={matched} failed={failed} " +
                                      $"{per:F2}s/seed mem={Environment.WorkingSet / (1024 * 1024)}MB");
                    GC.Collect();
                }
            }

            Console.WriteLine($"[done] {count} seeds, matched={matched}, failed={failed}, elapsed={sw.Elapsed.TotalSeconds:F1}s -> {outPath}");
        }

        private sealed class GeyserHit
        {
            public string Type;
            public int X;
            public int Y;
            public bool Random;
            public int World;
        }

        /// <summary>
        /// 跑一个种子的完整 worldgen，返回所有喷泉（含固定 POI 泉与随机泉）解析后的真实类型。
        /// </summary>
        /// <summary>冷水泉：低温水泉(冰水)与低温盐水泉(冰盐水)。</summary>
        private static readonly HashSet<string> ColdWaterGeysers = new HashSet<string>
        {
            "slush_water",
            "slush_salt_water",
        };

        private static bool IsGeyserId(string id)
        {
            return id == "geysers/generic" || id == "GeyserGeneric" ||
                   id.StartsWith("GeyserGeneric_", StringComparison.Ordinal);
        }

        /// <summary>离打印舱最近的冷水泉的欧氏距离；没有冷水泉返回 -1。</summary>
        private static double NearestColdWater(List<GeyserHit> hits, Vector2I basePos)
        {
            double best = -1;
            foreach (var h in hits)
            {
                if (!ColdWaterGeysers.Contains(h.Type)) continue;
                double dx = h.X - basePos.x;
                double dy = h.Y - basePos.y;
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (best < 0 || d < best) best = d;
            }
            return best;
        }

        private static List<GeyserHit> Evaluate(string clusterId, int seed, bool verbose, out Vector2I basePos, out int startPoi)
        {
            var hits = new List<GeyserHit>();
            basePos = default(Vector2I);
            startPoi = 0;

            // 用 Cluster 建好每个 WorldGen 实例(带正确的 placement / 尺寸 / 世界特质)，但不走它的异步生成流程
            var cluster = new Cluster(clusterId, seed, new List<string>(), true, false, false);
            var worlds = (IList)typeof(Cluster).GetField("worlds", Priv).GetValue(cluster);
            if (verbose) Console.WriteLine($"[gen] cluster={clusterId} seed={seed} worlds={worlds.Count}");

            int worldIndex = 0;
            foreach (WorldGen wg in worlds)
            {
                var size = wg.GetSize();
                if (verbose) Console.WriteLine($"[world] {wg.Settings.world.name} size={size.x}x{size.y}");

                // 与 Cluster.Generate 一致：每个世界的四个种子都加世界序号
                int worldSeed = seed + worldIndex;

                GridSettings.Reset(size.x, size.y);
                BackwallManager.Clear();
                wg.Initialise(_cb, null, worldSeed, worldSeed, worldSeed, worldSeed, false, false);
                if (!wg.GenerateOffline())
                {
                    throw new InvalidOperationException("GenerateOffline failed");
                }
                wg.FinalizeStartLocation();

                // 关键：必须走 RenderOffline，它内部按真实顺序做
                //   WriteOverWorldNoise -> POIBounds=new List -> RenderToMap(填 POIBounds)
                //   -> DetermineTemplatesForWorld(..., ref POIBounds, ...) -> PlaceTemplateSpawners
                // 直接调 DetermineTemplatesForWorld 并传空 bounds 会让摆放区域和 RNG 顺序全错。
                bool isStartingWorld = (bool)typeof(WorldGen).GetField("isStartingWorld", Priv).GetValue(wg);
                var simData = default(WorldgenSimData);
                var placedTraits = new List<ProcGen.WorldTrait>();
                if (!wg.RenderOffline(false, (uint)seed, null, ref simData, worldIndex, ref placedTraits, isStartingWorld))
                {
                    throw new InvalidOperationException("RenderOffline failed");
                }

                var spawners = (IList)typeof(WorldGen).GetField("POISpawners", Priv).GetValue(wg);
                if (verbose) Console.WriteLine($"  spawners = {spawners.Count}");

                // 打印舱(基地起点)在 RenderToMap 里由 worldLayout.GetStartLocation() 写入。
                // 多星球时只取起始世界的那一个。
                if (isStartingWorld || worldIndex == 0)
                {
                    basePos = wg.data.gameSpawnData.baseStartPos;
                }
                if (verbose) Console.WriteLine($"  baseStartPos = ({wg.data.gameSpawnData.baseStartPos.x},{wg.data.gameSpawnData.baseStartPos.y})");

                foreach (TemplateSpawning.TemplateSpawner sp in spawners)
                {
                    var entities = sp.container.otherEntities;
                    if (entities == null) continue;

                    // 起始星(序号 0)里不含喷泉的模板视为 POI/遗迹，用于评估「遗迹密度」
                    if (worldIndex == 0 && !entities.Any(e => IsGeyserId(e.id)))
                    {
                        startPoi++;
                    }

                    if (verbose)
                    {
                        var ids = entities.Select(e => e.id).ToList();
                        var cen = sp.terrainCell.poly.Centroid();
                        Console.WriteLine($"   pos=({sp.position.x},{sp.position.y}) centroid=({cen.x:F3},{cen.y:F3}) " +
                                          $"bounds=({sp.bounds.x},{sp.bounds.y},{sp.bounds.width},{sp.bounds.height}) " +
                                          $"template={sp.container.name} entities=[{string.Join(",", ids)}]");
                    }

                    foreach (var e in entities)
                    {
                        string id = e.id;
                        // 实体在模板内的偏移：固定泉(如 poi/poi_ocean_geyser_saltwater 里的盐泉)必须加上才是真实格坐标
                        int ex = sp.position.x + e.location_x;
                        int ey = sp.position.y + e.location_y;

                        if (id == "geysers/generic" || id == "GeyserGeneric")
                        {
                            // 随机泉：类型由 GeyserGenericConfig 的 prefabInit 决定，
                            // 种子 = globalWorldSeed + (int)pos.x + (int)pos.y，取 pool[KRandom.Next(0, 20)]。
                            // 已用存档里 4 个随机泉(147,214/187,121/77,140/239,68)逐个验证通过。
                            int idx = new KRandom(worldSeed + ex + ey).Next(0, VanillaGeyserPool.Length);
                            hits.Add(new GeyserHit
                            {
                                Type = VanillaGeyserPool[idx],
                                X = ex,
                                Y = ey,
                                Random = true,
                                World = worldIndex,
                            });
                        }
                        else if (id.StartsWith("GeyserGeneric_", StringComparison.Ordinal))
                        {
                            hits.Add(new GeyserHit
                            {
                                Type = id.Substring("GeyserGeneric_".Length),
                                X = ex,
                                Y = ey,
                                Random = false,
                                World = worldIndex,
                            });
                        }
                    }
                }
                worldIndex++;
            }

            return hits;
        }

        private static void PrintVerdict(int seed, List<GeyserHit> hits)
        {
            int water = hits.Count(h => WaterGeysers.Contains(h.Type));
            int randomWater = hits.Count(h => h.Random && WaterGeysers.Contains(h.Type));
            int gold = hits.Count(h => h.Type == "molten_gold");
            int iron = hits.Count(h => h.Type == "molten_iron");
            int volc = hits.Count(h => h.Type == "small_volcano" || h.Type == "big_volcano");
            Console.WriteLine($"[verdict] seed={seed} water={water}(random {randomWater}) gold={gold} iron={iron} volcano={volc}");
            Console.WriteLine($"[verdict] {(water >= 2 && gold >= 1 && iron >= 1 && volc >= 1 ? "MATCH" : "no match")}");
        }
    }
}
