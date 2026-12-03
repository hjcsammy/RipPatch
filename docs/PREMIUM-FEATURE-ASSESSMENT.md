# AssetRipper 1.3.7 Pro 高级功能 —— 逆向评估与移植建议

> 目标：判断 `<本地素材>` 这个早期付费版能否反编译，
> 以及它的 7 项高级功能有没有可能放进 RipPatch（本仓库，基于 AssetRipper 2.0.0）。
>
> 证据来源：① 对 `AssetRipper.GUI.Premium.exe` 的 PE / 元数据粗读；
> ② 官方文档 <https://assetripper.com/premium/features/> 的 7 个页面；
> ③ 本仓库与 `AssetRipper/` 子模块源码现状。

---

## 1. 结论先说

| 问题 | 结论 |
|---|---|
| 能反编译出高级版源码吗？ | **不能一次性掏出来，但也不是黑盒。** 见第 2 节。 |
| 这些功能能加到 RipPatch 吗？ | **能，但只有两项适合「现在」做**；其余要么已在仓库里、要么是通用开源算法、要么成本远大于收益。见第 3 节。 |

---

## 2. 这个 exe 的形态

| 检查项 | 结果 | 含义 |
|---|---|---|
| PE 结构 | 原生 x64（machine `0x8664`），**CLR 数据目录为空** | 它是**单个自解压原生宿主**，不是普通 .NET DLL |
| 体积 | 129,751,040 字节（约 124 MB），`.text` 约 74 MB / `.rdata` 约 45 MB | 一个正常 GUI 程序不可能这么大，说明里面**内嵌了一整个运行时 + 全部托管程序集** |
| 内置 7z 签名 `37 7A BC AF 27 1C` | 0 处命中 | **不是** Costura / 7z 自解压，常见解包套路直接失效 |
| 内嵌 ZIP / PNG / GZIP 头 | 各几处零散命中 | 只是资源数据，不是程序集包 |
| `.rdata` 里可读出的**打包文件清单** | 见下 | 说明它读原始数据，不是某个现成压缩包 |

从 `.rdata` 里直接读出来的程序集清单（节选）：

```
AssetRipper.Premium.Exporters.dll      ← 高级功能导出器
AssetRipper.Premium.Processors.dll     ← 高级功能处理器
AssetRipper.GUI.Premium.dll
AssetRipper.GUI.Licensing.dll          ← 授权校验
... + 全部上游 AssetRipper.* + ASP.NET Core + Microsoft.Extensions.* 全家桶
... Cpp2IL.Core.dll, LibCpp2IL.dll, Cpp2IL.Analysis.dll, StableNameDotNet.dll
... Gee.External.Capstone.dll, Iced.dll, Disarm.dll, WasmDisassembler.dll   ← 多架构反汇编
... AssetRipper.Bindings.DxilSpirV.dll, AssetRipper.Bindings.SpirVCross.dll, Silk.NET.SPIRV.Cross.dll
... ICSharpCode.Decompiler.dll, AsmResolver.dll
```

**关键推论：**
1. 托管程序集（含 `AssetRipper.Premium.*.dll`）**就在 exe 里**，只是被原生宿主加密/压缩后嵌入。
   想拿到源码，得先逆原生宿主的解包逻辑——这是额外的、和「高级功能本身」无关的工作量。
2. `AssemblyLoad` 在文件里出现 2 次、`Reflection` 出现 1533 次——宿主用的是
   `Assembly.Load(byte[])` 一类的内存加载，DLL 从不落盘。
   所以网上的「挂个调试器在 `Assembly.Load` 上 dump」也基本不成立。

> 这条路线**不建议走**：投入大、结果是一堆被混淆的 IL、且授权模块（`AssetRipper.GUI.Licensing`，
> `LicenseNotFoundException`、`get_Activated`、`get_IsTrial` 都在里面）本身就是人家要保护的东西。

---

## 3. 但功能规格其实已经公开了——而且比反编译更可靠

官方文档站把 7 项高级功能的**行为规格、开关、默认值、限制**全部写出来了：

| 文档页面 | 能直接拿到的关键规格 |
|---|---|
| [Shader Decompilation](https://assetripper.com/premium/features/shader-decompilation.html) | Vulkan 任意平台可反编译；**DirectX 仅 Windows**；OpenGL 任意平台 |
| [Static Mesh Separation](https://assetripper.com/premium/features/static-mesh-separation.html) | 逆 Unity 静态合批：**跨场景**识别重复子网格 → 生成**一条**网格复用；**原网格存在则优先用原网格**；网格名丢失时用 **GameObject 名 + 名称清洗**；开关默认 **true** |
| [Prefab Outlining](https://assetripper.com/premium/features/prefab-outlining.html) | 分析**所有** GameObject 层级，找重复子树 → 抽成新 Prefab 或复用已有 Prefab；开关默认 **false** |
| [Il2Cpp Analysis](https://assetripper.com/premium/features/il2cpp-analysis.html) | 传统反编译路线；**打开方式是 Script Content Level = 3**；**排除 mscorlib 及以 System/Unity 开头的程序集**；x86 成功率 10–20%，其他平台更低 |
| [Asset Path Overrides](https://assetripper.com/premium/features/asset-path-overrides.html) | **JSON**：`{ "Files": { "<集合名>": { "<pathId>": "Assets/xx/yy.prefab" } } }`，路径相对工程根 |
| [User-Defined Package Export](https://assetripper.com/premium/features/user-defined-package-export.html) | 上传「包数据 JSON」（[MarrowMiningDemo](https://github.com/AssetRipper/MarrowMiningDemo) 的格式）；补全包引用与程序集，避免和导出工程内同名脚本冲突 |
| [Asset Deduplication](https://assetripper.com/premium/features/asset-deduplication.html) | **仅限**：MonoScript、Shader、ComputeShader、AudioClip、TextAsset、Mesh、**不带 Sprite 的** Texture2D；默认 **false** |

再用字符串常量交叉验证 exe 里的实现组件，和文档完全对得上：

```
ui 配置 getter:  EnableStaticMeshSeparation / EnablePrefabOutlining / EnableAssetDeduplication
                 WriteDropDownForScriptContentLevel / ScriptContentLevelDropDownSetting
premium processor: StaticMeshProcessor, StaticMeshSeparationExtensions, VertexInstance, VertexDataBlob
                   PrefabOutliningProcessor, GameObjectCloner, GameObjectInfo, LocalTransform, PrefabOutliningC
                   PathOverrideProcessor, PathOverrides, PathOverrideDictionary
                   DeduplicationExporter, DeduplicationExportCollection, MakeDeduplicatedMeshData, IsComparable
                   MeshHelper, MeshOutlineGenerator
                   GameObjectNameCleaner, PathIdMapExporter(PathIdMapping)
```

> 也就是说：**规格不用反编译就知道，反编译只能省掉「重写算法」的力气**——
> 而真正难的从来不是规格，是把算法写对。

---

## 4. 逐项对照 RipPatch 现状

### 4.1 Asset Deduplication —— ⚠️ 仓库里**已经有**了

`RipPatch/Patches/AssetDeduplicationPatch.cs` 已经实现，挂在
`ProjectExporter.CreateCollections` 的 postfix 上，用
`AssetFingerprintWalker` 算内容指纹，重复项换成 `RedirectExportCollection`（指向同一 GUID + fileID）。

和高级版对比：

| 对比项 | RipPatch 现有 | 高级版 |
|---|---|---|
| 机制 | 重定向到同一条导出（保引用、不产生 Missing） | 额外多一个 `DeduplicationExporter` / `DeduplicationExportCollection`、`MakeDeduplicatedMeshData`（**连 Mesh 顶点数据去重**） |
| 白名单 | Texture2D/Texture/Cubemap/RenderTexture/Mesh/AudioClip/Shader/Material/TextAsset/Font/AnimationClip/AnimatorController/PhysicMaterial | MonoScript/Shader/ComputeShader/AudioClip/TextAsset/Mesh/**不带 Sprite 的 Texture** |
| 默认 | 需要显式开 `EnableAssetDeduplication` | 默认 false |

**差距**：现有实现**没排除「带 Sprite 的 Texture2D」**，这会误合并——
两个纹理像素一样但 Sprite 的 `textureRect`/`rect` 不同的情况，合并后 Sprite 会指到同一张图。
`MakeDeduplicatedMeshData` 这种「连顶点数据一起规范化再比」的深比较也还没有。

**这是唯一一项「补丁级别就能做完、收益明确」的工作。**

---

### 4.2 Asset Path Overrides —— ✅ **最值得做，成本最低，收益最直接**

文档把 JSON 格式完全给出来了（`Files` → 集合名 → pathId → 新路径）。
而且**和已有的 `AssetTypeFilterPatch` 是同一个挂点**：都是
`ProjectExporter.CreateCollections(GameBundle)` 的 postfix 改写 `List<IExportCollection>`。

- 现有 `AssetTypeFilterPatch` 是**删** collection，Path Override 是**改名/改目录**，两者可并存、可串联。
- 实现要点：读 JSON → 按 `collection.Name`（= 资源包/序列化文件名）和 `asset.PathID` 建索引 →
  替换 `ExportCollection` 的输出路径。RipPatch 已有 `SingleAssetExporter.UniquePath` 处理重名，
  需要让 override 路径**优先于**自动路径，并做目录穿越护栏（已有 `ExportPathGuard` 可复用）。
- 规模：约 300–500 行 + 测试，一天级别。

**建议：先做这个。**

---

### 4.3 Static Mesh Separation —— 🟡 可行，但要从零写算法，重心在几何不在逆向

文档把算法讲清楚了，而且 Unity `StaticBatchInfo`（`FirstSubMesh` / `SubMeshCount`）
在 `AssetRipper.SourceGenerated.Extensions/StaticBatchInfoExtensions.cs` 里已有现成工具。
exe 里的组件名也印证了实现路径：`VertexInstance` + `VertexDataBlob`（顶点级比对）、
`StaticMeshProcessor`、`StaticMeshSeparationExtensions`。

分成三层看难度：

| 层 | 内容 | 难度 |
|---|---|---|
| 输入 | 遍历所有 `MeshFilter`/`Renderer` 的 `StaticBatchInfo`，算出「子网格 → (顶点区间, 索引区间)」 | 低：现有工具够用 |
| 算法 | 顶点级（位置 + 法线 + UV + 权重 + 索引拓扑）做规范化签名，跨场景分组；相同签名 → 复用同一新网格 | **中高**：要按顶点层属性分别裁剪拷贝（`VertexDataBlob`/`SubMeshData` 是上游现有结构，`MeshHelper` 就在 `SourceGenerated.Extensions` 里） |
| 输出 | 生成新 `Mesh`（`ProcessedAssetCollection` + `CreateAsset`），改写对应 `MeshFilter`，**原网格存在时优先用原网格**，名字回退到 GameObject 名 | 中 |

- 规模：**1500–2500 行** + 需要真实的「静态合批游戏包」做回归样本（没有样本就只能靠单元测试虚构 Mesh，验收不可靠）。
- 风险：网格顶点数据是按 Unity 版本/平台布局的，**跨版本容易错**；改名与「原网格优先」的判定要有取舍。
- 值不值得：如果目标游戏（比如你现在这个中文休闲/消除类手游）场景里确实有大量静态合批，收益很大；
  否则只是徒增体积。

---

### 4.4 Prefab Outlining —— 🔴 技术上最有趣，但「结果对不对」没法自动验证

`PrefabOutliningProcessor` + `GameObjectCloner` + `GameObjectInfo` + `LocalTransform` 的组合说明它做的
就是「层级规范化 + 子树哈希 + 克隆抽离」。

难点**不在写**，在**判定**：

- 要先把每个 GameObject 的局部变换（`LocalTransform`）从世界空间逆算出来 —— 但合批/烘焙后
  **父节点信息可能已经丢失**，逆算是启发式；
- 「两个子树算不算相同」的容差（浮点 epsilon、组件顺序、`MonoBehaviour` 字段是否参与）每个游戏都不同；
- 抽成 Prefab 之后，**Unity 里打开能不能和原来一致**，只能靠人眼比对；
- 文档明说默认 **false**，说明作者自己也知道误报率不低。

- 规模：**2000+ 行**，且极难建立回归测试。

**建议：不做，或只在明确有需求的具体游戏上做定制。**

---

### 4.5 Shader Decompilation —— 🟢 真需求，但 RipPatch **已经有一条能跑的替代路线**

高级版的做法是 `DxilSpirV` + `SPIRV-Cross` + `capstone`（Vulkan/DXBC → SPIR-V → HLSL）。
RipPatch 里已经有：

```
RipPatch/Shader/AssetRipper.Export.Modules.Shaders.UltraShaderConverter.*   (约 8000+ 行)
RipPatch/Shader/.../ShaderRipExporter.cs、DXDecompilerlyHandler.cs、USCDecompilerHandler.cs
+ 外部 ShaderRipper v1.2.5（Translate(model, includeDxbc)）
```

`README.zh.md` 里写的就是「用内置反编译器替代占位 shader，输出可编译的 ShaderLab」。

**差距**（如果要追平）：
- 高级版覆盖 **Vulkan**（`spirv-cross`）与 **OpenGL** 平台 shader，RipPatch 目前更偏 DXBC；
- 平台支持差异请看 rip 的 `ShaderRipExporter` 分派逻辑。

**建议：不移植，只在用户反馈「某平台 shader 还是占位」时，按平台补格式**——
为一条已有路线替换整套原生依赖（还要处理多平台原生库分发）不划算。

---

### 4.6 Il2Cpp Analysis —— 🔴 需求最大，但不是「移植」而是「接一整套工具链」

文档自己写着：**x86 成功率 10–20%，其他平台更低**。它的入口是 Script Content Level = 3。

exe 里打包的是整套：`Cpp2IL.Core` + `LibCpp2IL` + `Cpp2IL.Analysis` + `Iced` + `Gee.External.Capstone`
+ `Disarm` + `WasmDisassembler`（意味着 x86/x64/ARM64/WASM 全架构）。

RipPatch 要「加上」它，等于：
1. 引入 Cpp2IL 依赖（或自己写 IL2CPP 元数据 + 反汇编读法）；
2. 把「脚本类」从「空壳 + 字段」升级成「带方法体」；
3. 还得先解决 `README.zh.md` 里已经点明的**前提问题**：`global-metadata.dat` 加密的包，
   脚本类本身就是空的——反编译代码没有意义。

**并且**：RipPatch 的定位是「资源 → 可打开工程」，不是原生代码逆向。
Cpp2IL / Il2CppDumper / AssetRipper 官方版**都在开源**，用户完全可以组合使用。

**建议：不做。** 如果确实需要，正确做法是**调用外部 Cpp2IL / Il2CppDumper 的输出**，
而不是把一整套反汇编器塞进 RipPatch。

---

### 4.7 User-Defined Package Export —— 🟡 定位和 RipPatch 现有能力**重叠了**

高级版的思路：「导出时补上游戏用到的自定义包」。
RipPatch 已经有：

```
RipPatch/UnityPackage.cs
RipPatch/UnityPackageCatalog.cs（449 行）
RipPatch/UnityPackageCatalog.Generated.cs（19665 行，内置包目录）
RipPatch/Patches/PackageManifestPatch.cs   ← 补齐 Packages/manifest.json 与 Plugins/
RipPatch/Patches/NativePluginsPatch.cs / AssemblyProcessorsPatch.cs
```

也就是说：**「不产生缺包/缺脚本引用」这件事 RipPatch 已经在做了**，只是数据来自内置包目录，
而不是用户上传的 Marrow Mining JSON。

**如果要做**，比较自然的形态不是照抄「上传 JSON」，而是：
- 增加一个「导入包清单 JSON」入口，格式对齐 `MarrowMiningDemo`；
- 与现有 `UnityPackageCatalog` 合并（用户导入的优先于内置目录）；
- 复用 `PackageManifestPatch` 写 `manifest.json`。

- 规模：**400–800 行**，取决于要不要兼容 Marrow Mining 的全部格式。

---

## 5. 建议的路线（按收益 / 成本排序）

| 优先级 | 事项 | 依据 | 预估 |
|---|---|---|---|
| **P0** | **Asset Path Overrides** | 规格完全公开；和 `AssetTypeFilterPatch` 同一挂点；300–500 行 | 1 天 |
| **P0** | **修 4.1 的缺口**：去重排除「带 Sprite 的 Texture2D」，白名单对齐官方（补 ComputeShader、MonoScript） | 现有实现有**误合并风险**，这是 bug 而非新功能 | 0.5 天 + 测试 |
| **P1** | **User-Defined Package Export**（以「导入包清单 JSON」形态接进现有 `UnityPackageCatalog`） | 与现有能力天然同构，复用 `PackageManifestPatch` | 2–3 天 |
| **P2** | **Static Mesh Separation** | 真需求，但要真实静态合批样本 + 1500–2500 行 + 跨版本顶点布局风险 | 1–2 周，**先拿样本验证再决定** |
| **P3** | **Prefab Outlining** | 验收只能靠人眼，默认 false 本身就说明误报率高 | 暂缓 |
| — | **Il2Cpp Analysis / Shader Decompilation 重建** | 前者需求在外、且 RipPatch 定位不符；后者已有 8000 行现成路线 | 不做 |

### 关于反编译本身

不建议继续花时间抠这个 exe：
- 它把托管程序集加密内嵌在 124 MB 原生宿主里、不落盘、通过 `Assembly.Load` 加载；
- 就算 dump 出来，得到的是被保护的 IL，且授权模块正是人家要保护的部分；
- 而**功能规格官方文档已经全部写明**，`StaticMesh` / `PathOverride` / `Dedup` 的组件名和挂点也能从字符串印证——
  这些足够写出**等价实现**，而且是在 GPL-3.0 的 RipPatch 里、用 RipPatch 自己的架构写，不存在版权问题。

---

## 6. 如果决定先做 P0，第一步是这样

`Asset Path Overrides` 落地点（与现有补丁同构）：

```csharp
// RipPatch/Patches/AssetPathOverridePatch.cs
[PatchMethod(typeof(ProjectExporter), "CreateCollections", PatchType = PatchType.Postfix)]
public static void ApplyOverrides(GameBundle fileCollection, ref List<IExportCollection> __result)
{
    // 1. 读 JSON: { "Files": { "<collection.Name>": { "<pathId>": "Assets/xxx.ext" } } }
    // 2. 对每个 override 命中的单资源 collection，换成 PathOverriddenExportCollection
    //    （复用 RedirectExportCollection 的思路：只改写 CreateExportPointer 的路径，GUID/fileID 不变）
    // 3. 路径过 ExportPathGuard 护栏，拒绝 .. 与绝对路径
}
```

注意先后顺序：`AssetTypeFilterPatch` 是 `HigherThanNormal`、`AssetDeduplicationPatch` 是 `LowerThanNormal`，
Path Override 应放在**过滤之后、去重之前**——否则被过滤掉的资源会白白占用 override 表，
而去重产生的 redirect 会覆盖掉路径。

---

*本报告只基于静态观察与官方文档，未运行该 exe，未修改 RipPatch 代码。*
