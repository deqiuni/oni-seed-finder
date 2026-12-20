# ONI Seed Finder（缺氧种子筛选器 · 眼冒金星）

离线复用《缺氧》游戏自带的 worldgen 代码，在游戏外精确计算任意种子、任意集群下**全部喷泉的坐标与类型**，用于挑选开局种子。

适用于 **Spaced Out（眼冒金星）多星球集群**，也支持本体（Base Game）地图。

---

## 这是什么

《缺氧》的喷泉分布由世界生成算法决定，但游戏内只能一个一个种子开档去看。这个工具把游戏自己的世界生成逻辑搬到离线环境跑一遍，几秒钟就能算出一个种子 9 个星球的全部喷泉。

**输出示例**（种子 829，类地星群）：

```
world 0（起始星）  打印舱 (74,132)
  低温泥浆泉 (64,158)    低温盐泥泉 (83,182)
  蒸汽喷孔   (134,104)   污水泉 (46,61)
  小型火山×3  火山 (54,86)  天然气×2
world 1  金火山×2  铜火山   盐水泉  CO2×2
world 3  铁火山×4
...
```

---

## 原理

1. **复用游戏程序集**：用 `Mono.Cecil` 把 `Assembly-CSharp` 与 Unity 模块里的 `[InternalCall]`/P-Invoke 方法替换成托管桩，让纯逻辑的 worldgen 可以在 .NET 8 下运行（不需要 Unity 运行时）。
2. **走真实生成流程**：调用 `WorldGen.Initialise` → `GenerateOffline` → `FinalizeStartLocation` → `RenderOffline`，其中 `RenderOffline` 内部按真实顺序执行 `WriteOverWorldNoise` → `RenderToMap`（填充 POI 边界）→ `DetermineTemplatesForWorld` → `PlaceTemplateSpawners`。
3. **多星球**：集群里每个星球的种子 = 主种子 + 星球序号（从游戏 IL 中确认，并被多个存档反向验证）。
4. **喷泉类型**：Spaced Out 中喷泉类型由星球模板决定；本体地图中随机泉类型由 `KRandom(worldSeed + x + y)` 在 20 种池中抽取。

---

## 验证记录

工具与实机存档逐条比对：

| 存档 | 平台 | 结果 |
|---|---|---|
| 种子 6661（本体） | Base Game | 17 个泉中 16 个坐标精确，1 个固定泉差 1 格（质心恰在整数边界） |
| 种子 6661（庇护所） | Spaced Out | 39 个泉类型与数量全部一致 |
| 种子 829（日食） | Spaced Out | **38 个泉坐标零偏差** |
| 种子 464419758 | Spaced Out | 17 个泉全部精确 |

---

## 使用方法

### 环境

- Windows
- .NET 8 SDK
- 《缺氧》正版（需要游戏目录里的托管程序集）
- 游戏路径默认写死在 `src/OniPatcher.cs` 的 `GameData` 常量里，**请改成你自己的路径**

### 编译

```powershell
cd src
dotnet build -c Release
```

### 运行

```powershell
# 单个种子（输出全部喷泉坐标）
OniProbe.exe expansion1::clusters/SandstoneStartCluster 829

# 批量扫描（种子 2001~12000，输出 CSV）
OniProbe.exe batch expansion1::clusters/SandstoneStartCluster 2001 10000 out.csv
```

集群 id 参考：

| 集群 | id |
|---|---|
| 类地星群（推荐） | `expansion1::clusters/SandstoneStartCluster` |
| 森林星群 | `expansion1::clusters/ForestStartCluster` |
| 本体大地图 | `clusters/SandstoneDefault` |

### CSV 字段

| 字段 | 含义 |
|---|---|
| `seed` | 种子 |
| `baseX/baseY` | 打印舱坐标 |
| `startWater` | 起始星水泉总数 |
| `startWarm` | 起始星温水泉数（污水/盐水/清水，可直接取用） |
| `startSteam` | 起始星蒸汽喷孔数 |
| `startPoi` | 起始星遗迹/POI 数量 |
| `waterCount` | 全集群水泉总数 |
| `goldCount/ironCount/copperCount` | 金/铁/铜火山数量 |
| `volcanoCount` | 普通火山（大+小）数量 |
| `co2Count/h2Count/saltCount` | 二氧化碳泉/氢气喷孔/盐水泉数量 |
| `coldWaterDist` | 距打印舱最近的冷水泉距离 |
| `allGeysers` | 全集群泉类型列表 |

---

## 数据说明

`data/` 下是批量扫描结果，格式为 UTF-8 CSV，字段见上表。

| 文件 | 覆盖种子 | 行数 | 说明 |
|---|---|---|---|
| `dlc_all_1_42k.csv` | 1 ~ 42000 | 41,546 | **推荐使用**，统一新表头，含全部字段 |
| `seeds_top.md` | — | — | 按条件筛出的候选清单 |

- 全部数据为同一套工具、同一天生成，表头统一，可直接用 pandas/Excel 分析。
- 扫描基于 **默认世界生成设置**（未开启生态融入/小行星碎片）。开启这些设置后坐标会改变。
- 泉的类型在 Spaced Out 中由星球模板固定，种子主要影响坐标。
- 个别种子会因地形生成异常失败（约 1%），失败种子不会出现在 CSV 中，属正常现象。

筛选示例（温水泉 ≥2、起始星遗迹 ≤8、有铜火山）：

```python
import pandas as pd
df = pd.read_csv("dlc_all_1_42k.csv")
hit = df[(df.startWarm >= 2) & (df.startPoi <= 8) & (df.copperCount >= 1)]
print(hit[["seed", "startWarm", "startPoi", "waterCount", "coldWaterDist"]])
```

---

## 相关项目

做同样事情的成熟工具，值得先看：

| 项目 | 说明 |
|---|---|
| [onimaxxing.com](https://onimaxxing.com/) | 同类工具站，提供 worldgen 预览、种子搜索（seed gambling）、存档编辑、世界生成编辑等。引擎为 WASM 版，可在浏览器直接使用，功能比本项目更全面，界面为英文 |
| [@onimaxxing/worldgen-node](https://www.npmjs.com/package/@onimaxxing/worldgen-node) | 上述站点的 WASM worldgen 引擎，可被 Node 项目直接调用 |
| [toolsnotincluded.net](https://toolsnotincluded.net/) | 经典的网页版种子/地图查询工具 |

本项目的定位是**补充**而非替代：

- 中文文档与中文社区说明
- 提供 Spaced Out 类地星群的批量扫描数据（CSV），可直接筛选，不用自己算
- 离线 .NET 方案，不依赖网页服务

## 免责声明

- 本项目不包含《缺氧》的任何游戏文件。使用时需要你自行拥有正版游戏。
- 工具通过反射和 IL 补丁读取游戏逻辑，属于个人研究工具，**不保证任何版本兼容性**，游戏更新后可能需要调整。
- 使用本工具产生的任何后果由使用者自行承担。

## License

MIT
