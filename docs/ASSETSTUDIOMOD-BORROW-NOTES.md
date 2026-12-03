# 从 AssetStudioMod 可以借鉴 / 直接拿来用的东西

对照对象：

- **AssetStudioMod**（aelurum/AssetStudio，`v0.20.0.0`，GPL-3.0）
  路径：`<本地检出目录>`
- **RipPatch**（本仓库，基于 AssetRipper 2.0.0 导出的工程级修补工具，GPL-3.0）

两份代码都在 C#，但**数据结构完全不同**：AssetStudioMod 是「自己解析序列化文件，产出
「拆好的资源」」；RipPatch 是「寄生在 AssetRipper 的导出流水线上打补丁，产出 Unity 工程」。
所以绝大多数「功能」不能整块搬，只能搬**算法 / 判定条件 / 用户可见行为**。

结论先行：

| 优先级 | 内容 | 体量 | 风险 |
|---|---|---|---|
| P0 | Sprite 的 `alphaTexture`、`downscaleMultiplier`、`Rect` 尺寸、`m_Pivot` 空值 | 中（~300 行 + 测试） | 低，纯增量 |
| P0 | 新增「图集（SpriteAtlas）子图内旋转」检测与报告 | 小（~100 行） | 低 |
| P1 | 非 Ogg 音频转 Wav（FMOD 播放内核） | 大（第三方原生库） | 中 |
| P1 | `Texture2DArray` 导出策略 | 小 | 低 |
| P2 | Live2D Cubism 导出 | 很大（~1500 行） | 高，但与现有功能正交 |
| P2 | GUI 侧的「按容器过滤 / 正则 / 排除模式」 | 小 | 低，但 RipPatch 已有类似能力 |
| 参考不搬 | JsonDump、Scene Hierarchy、FBX/Animator 导出、Switch deswizzle 等 | — | RipPatch 侧已有更好实现 |
| 不要搬 | Live2D 的 FMOD 依赖、UnityCN 解密（本就只做检测） | — | — |

---

## 1. 先说结论：哪些东西 RipPatch 已经有了，不要重复造

| AssetStudioMod 有 | RipPatch 的对应实现 | 判断 |
|---|---|---|
| Sprite 裁切 + 打包旋转回正 + Tight 抠图 | `RipPatch/Sprites/SpriteImageDecoder.cs` | 已移植，且有像素级回归测试 |
| 图集子 Sprite 展平成独立纹理 | `RipPatch/Patches/SpriteAtlasFlattenPatch.cs` + `AssetRipper/.../SpriteAtlasFlattener.cs` | 已实现，且补丁挂在 `SpriteProcessor.Process` 的 Postfix 上 |
| Sprite 轮廓 / 网格算法 | `RipPatch/Sprites/SpriteUtility.cs`、`SpriteMeshGenerator.cs` + `SpriteOutlinePatch.cs` | 逐函数移植自 Unity 原版，比 AssetStudioMod 更完整 |
| Switch 纹理 deswizzle | `AssetRipper.SourceGenerated.Extensions/SwitchSwizzle.cs` | 上游自带的实现更完整（支持 Switch 2 等多格式） |
| 绝大多数压缩纹理解码（ASTC / ETC / BC7 / PVRTC / Crunch） | `AssetRipper.Export.Modules.Textures/TextureConverter.cs` + `AssetRipper.TextureDecoder.*` | 覆盖更广，不需要搬 |
| FSB5 音频解码 | `AssetRipper.Export.Modules.Audio/AudioClipDecoder.cs`（Fmod5Sharp） | 类似能力，但**不如** AssetStudioMod（见 2.3） |
| `Alpha8` 修复 | `RipPatch/Patches/AlphaTexturePatch.cs` | 已修，且更细（区分 TextureFormat / GraphicsFormat） |
| 旧版动态字体悬空引用 | `RipPatch/Patches/LegacyFontPatch.cs` | 已修 |
| MonoBehaviour 类型树缺失时容忍读取 | `RipPatch/Patches/TypeTreeReadPatch.cs`、`MonoBehaviourReadPatch.cs` | 已修，方向上等价 |
| 文件名去重（`name (1).png`） | `SingleAssetExporter.UniquePath` | 已有 |
| 导出时按类型筛选 | `--only` / `--only-strict` | 已有 |

> 一句话：**AssetStudioMod 在「图片/精灵」这条线上已经被 RipPatch 吸收得差不多了**，
> 剩下的价值集中在**精灵图集的几个边界字段**、**音频转码**、**冷门资源类型**。

---

## 2. 还没做、且值得做

### 2.1 【P0】Sprite 导出的 4 个边界字段没对齐

对照 `AssetStudioMod/AssetStudioUtility/SpriteConverter.cs` 与本仓库：

| 字段 | AssetStudioMod 的做法 | RipPatch 现状 | 影响 |
|---|---|---|---|
| `m_RD.alphaTexture` | 存在时**单独裁出来当 alpha 蒙版**（`CutSprite(alphaTex)` + `ApplyRgbMask`），并支持 `MaskOnly` / `Preview`（最近邻缩放）/ `On`（双三次缩放）三种模式 | `SpriteImageDecoder` 的注释里明确写了「没出现过、不处理」；`SpriteAtlasFlattener` 会把它 `Reset()` | 图集把 alpha 单独拆一张 A8 纹理时，导出图**边缘全硬、无半透明** |
| `m_RD.downscaleMultiplier` | `≠1` 时先按 `size / multiplier` **重采样整页**，再按 `textureRect` 裁 | 同样被注释为「不处理」 | 开了 SpriteAtlas 图集变体（Variant）或超过 maxTextureSize 的游戏，子图**坐标整体错位** |
| 导出尺寸取 `m_Rect` 还是 `textureRect` | `keepSpriteSize`（默认 **true**）：画布是 `m_Rect` 大小，按 `textureRectOffset` 贴回去；否则只出裁切块 | 只出裁切块（等于 AssetStudioMod 的 `keepSpriteSize=false`） | 单文件导出的图**尺寸比游戏里小**，pivot 不在几何中心。对 UI 拼图、九宫格影响明显 |
| `m_Pivot` | Unity ≥ 5.4.1p3 才读 `m_Pivot`，更早版本要 `pivot = (offset + rect.size/2) / rect.size` 反推 | 上游 `SpriteExtensions.GetSpriteCoordinatesInAtlas` 已经做了反推，但 RipPatch 在 `SpriteOutlinePatch` 里对 `Pivot` 有直接访问 | 老旧版本（≤5.4.1）的 Sprite 有 NRE 风险，值得加空值兜底 |

**建议落地方式**（不碰上游结构，全部在 RipPatch 侧）：

1. 新建 `RipPatch/Sprites/SpriteAlphaMask.cs`：给定 `ISprite`，取出 `RD.AlphaTexture`、按同样的
   `GetSpriteMeshRectPixelBounds` 裁切，得到灰度蒙版；再提供
   `Apply(bytes rgba, byte[] mask, MaskMode mode)`（`Off / On / Preview`）。
2. 在 `SpriteImageDecoder.TryDecode` 里，裁剪完成后、Tight 抠图之前插入两步：
   先 `downscaleMultiplier`，再 `alphaTexture` 合成。
3. `downscaleMultiplier` 的重采样不需要 ImageSharp：AssetStudioMod 用的是 ImageSharp 的
   默认 `Resize`（Bicubic）。RipPatch 里没有图像库，建议**只支持最近邻 + 面积平均**两档，
   并且优先保证「尺寸变对」；必要时把 ImageSharp 作为**可选**依赖加进来（见 3.1）。
4. `m_Rect` 画布模式做成 `SpriteImageDecoder` 的一个参数，由 `SingleAssetExporter` 传
   「保留原始尺寸」，由界面缩略图传「裁切块」（缩略图要的是紧凑图）。
5. 给每一项补一个像素级测试（照 `RipPatch.Tests/SpriteImageTests.cs` 的写法）。

> 依据：`SpriteConverter.cs:40-66`（取图集数据）、`:119-238`（裁切 + 旋转 + Tight）、
> `:145-151`（`downscaleMultiplier`）、`:92-113`（alpha 蒙版）、`:76-81`（`keepSpriteSize`）。

### 2.2 【P0】「图集子图内旋转」没有检测

`_Archive_SpriteFlattenPatches/SpriteOrientationFlipPatch.cs`（本仓库已归档）里留过一条判断：
**旋转 90° 打包后，`m_RD.textureRect` 与 `m_Rect` 会宽高互换**。归档理由是「当时的
AssetRipper 版本解析不出 `SettingsRaw` 里的旋转位，只能猜」。

现在上游已经有 `ISpriteRenderData.IsPacked` / `PackingRotation`（见 `SpriteMetaDataExtensions.GetPacking`），
可以把这个**诊断**恢复成「只报告、不改数据」：

- 在 `SpriteProcessor.Process` 的 `Postfix` 里统计：`IsPacked && PackingRotation == Rotate90`
  且 `textureRect.width ≈ m_Rect.height`（且不是正方形）的 Sprite 数量，打一行日志。
- 命中说明「这批 Sprite 需要人工核对方向」，而不是让用户看到导出图转 90° 却不知道为什么。

成本很低（~100 行），收益是**可诊断性**，不改变任何数据。

### 2.3 【P1】音频转码：目前只有 Ogg 能转 Wav

- RipPatch：`AssetProbe.GetAudioBytes` 只在 `extension is "ogg"` 时调用 `AudioConverter.OggToWav`。
  FSB 里若是 MP3 / Vorbis 以外的编码（ADPCM、XMA、fmod 自家格式），Fmod5Sharp 解不出来就**整条失败**。
- AssetStudioMod：`AssetStudioUtility/Audio/AudioClipConverter.cs` 用 **FMOD 引擎本身**
  做「任意格式 → PCM Wav」，覆盖 MPEG / OGG / XMA / VAG / FLAC / 各种 mod 格式，
  并且处理了**旧版 Raw Wav（PPC 大端）**、**多声道 FSB 取 subSound(0)**、PCMFLOAT 的 16/32 位转换。

**取舍**：FMOD 是**闭源原生库**（`AssetStudioUtility/Audio/FMODStudioAPI/fmod.cs`，~190KB 的 P/Invoke 声明 +
`fmod.dll` 等原生二进制）。引入它意味着：

- ✔ 能极大提升「奇怪的音频能导出来」的比例；
- ✘ 分发体积增加、需要处理 Linux/macOS/arm64 的原生库、且 FMOD 的再分发许可需要单独确认
  （它**不是** GPL 兼容的自由软件，只能作为动态链接的运行时依赖附带）。

**可行的折中（推荐先做这个）**：

1. 照抄 AssetStudioMod `:191-230` 的**旧版 Raw Wav 头生成 + 大端字节交换**逻辑（纯 C#，~80 行），
   这块 RipPatch 完全没有，而老游戏（Unity ≤ 4）的 RawWav **所有**音频都导不出来。
2. 在 `AssetProbe.GetAudioBytes` 里，解码失败时增加「按魔数嗅探」的兜底：
   把原始字节直接落成 `mp3` / `ogg` / `wav` / `m4a` / `flac` / `fsb`（AssetStudioMod
   `AudioClipConverter.cs:246-286` 有一张完整的「编码 → 扩展名」表），而不是直接报「无法解码」。
3. FMOD 作为后续可选项，单独评估许可与体积。

### 2.4 【P1】`Texture2DArray` 的资源类型

AssetStudioMod 会把 `Texture2DArray` 拆成 `Texture2DArrayImage`（每层一张图）方便预览与导出
（`CHANGELOG v0.18`）。RipPatch 走 AssetRipper 的 `TextureArrayAssetExporter`，产出的是
Unity 认的数组纹理，但没有「单层预览」。对「我只想看看这张数组纹理长什么样」的用户，
这是可用性缺口。

建议：在 `AssetProbe` 里给 `ITexture2DArray` 增加「取第 N 层导出 png」的能力，
UI 上加一个层选择器。工作量小，纯粹是补齐预览体验。

### 2.5 【P2】Live2D Cubism 模型导出

AssetStudioMod 的 `AssetStudioUtility/CubismLive2DExtractor/` 是一整套
「从 `MonoBehaviour` 里还原 Live2D 模型 → 输出 Cubism 3 JSON + 纹理 + 动作 + 物理」的实现
（约 1500 行，含 `model3.json` / `motion3.json` / `physics3.json` / `pose3.json` / `cdi3.json`）。

- **技术可燃**：它的输入（`MonoBehaviour` 的原始字段）RipPatch 完全能拿到；
- **但它建立在一个 RipPatch 刻意不追求的方向上**：RipPatch 的定位是「导出成 Unity 可打开的工程」，
  而 Live2D 导出是一条**独立的产出流水线**（产出给 Live2D Viewer / Cubism Editor 用）。
- **前提条件**：需要游戏的 `MonoBehaviour` 脚本能被解析出字段（即 IL2CPP 元数据未加密）。
  这正是 RipPatch README「已知限制」里明确拦不住的那类游戏。

结论：**能做，但工程量大、与主线正交**。如果要做，建议作为独立项目或单独分支，
并且先确认目标游戏的 Cubism 版本（AssetStudioMod v0.20 支持到 Cubism 5.3）。

### 2.6 【P2】GUI 的过滤能力

AssetStudioMod 的过滤是一套成熟模型（`AssetStudioCLI/Options/CLIOptions.cs:466-521`）：

| 模式 | 说明 |
|---|---|
| `--filter-by-name` / `--filter-by-container` / `--filter-by-text` | 名称 / 容器 / 二者任一，多值逗号分隔 |
| `--filter-with-regex` | 值按正则解释 |
| `--filter-exclude-mode` | **反选**：命中条件的被排除 |
| 组合 | name **且** container（`NameAndContainer`） |
| `--filter-by-pathid` | 按 PathID 精确过滤 |

RipPatch 现有的是 `--only`（按类型 + 通配）和 UI 的关键词搜索。缺的是：

1. **排除模式**（`--only` 的反义，比如「导出全部，但排除 `Sprites/` 和 `TextMeshPro/`」）；
2. **按容器路径过滤**（容器名就是图集名 / 包名，比资源名更能定位一个功能模块）；
3. **正则**。

这三条可以直接抄语法与语义，实现在 `CommandLineOptions` + `AssetTypeFilterPatch` 之外新增一个
「资产名/容器名过滤」阶段即可，不需要动导出流水线。

### 2.7 【P2】其它零碎

| 项 | AssetStudioMod 位置 | 是否值得 |
|---|---|---|
| 模型导出时同时 dump Material 为 json（`--fbx-dump-materials`） | `AssetStudioCLI/Studio.cs` | 可考虑：RipPatch 没有「材质参数一览」的导出 |
| 图片导出支持 Webp | `AssetStudioUtility/ImageExtensions.cs:37-43`（无损 WebP） | 低优先：RipPatch 只出 png，但对做素材库的用户有用 |
| 多个输入路径（`,` / `;` 分隔） | `CHANGELOG v0.19` | 低优先，`run <游戏> <输出>` 场景少 |
| 导出「assetName@hash」命名 | `CHANGELOG v0.20` | 低优先，但可作为「解决重名」的可选方案 |
| 导入选项可存盘（含 Unity 版本） | `CHANGELOG v0.19` | 已有 `AssetRipper.Settings.json`，等价 |
| 自定义压缩类型（Zstd 块解压） | `CHANGELOG v0.18` | 已有？需确认 AssetRipper 是否覆盖 Zstd 块 |

---

## 3. 「直接拿过来用」的三类代码

### 3.1 可以直接复制的（纯 C#、无新依赖、许可兼容）

| 代码 | 来源 | 说明 |
|---|---|---|
| 旧版 Raw Wav 头 + 大端交换 | `AssetStudioUtility/Audio/AudioClipConverter.cs:191-230` | ~80 行，纯字节操作 |
| 音频编码 → 扩展名表 | 同上 `:246-286` | 一张 `switch`，做魔数兜底用 |
| 音频魔数嗅探（IMPM / XM / S3M / MOD） | `AssetRipper` 已有（`AudioClipDecoder`），**不需要**抄 |
| `SpritePackingRotation` 的位提取 | `AssetStudio/Classes/Sprite.cs:49-59` | 上游已有 `SettingsRaw` 字段，只抄语义 |
| A8 alpha 蒙版合成 | `AssetStudioUtility/ImageExtensions.cs:54-78` | `ApplyRgbMask` 的灰度化 + 缩放语义 |
| 容器名归一化 / base path 计算 | `AssetStudioCLI/Studio.cs:1033-1070` | 处理「同名 base path 冲突」的小算法 |

### 3.2 需要新依赖的

| 代码 | 依赖 | 说明 |
|---|---|---|
| 图像缩放（`downscaleMultiplier`、alpha 蒙版 Preview 快速预览） | `SixLabors.ImageSharp`（Apache-2.0） | 也可以自己写最近邻/面积平均，避免依赖 |
| FMOD 音频转码 | FMOD 原生库（**闭源**） | 见 2.3，建议放到最后评估 |
| Live2D 导出 | 无（纯 C# + 已有 JSON 库） | 但工程量大 |

### 3.3 不建议搬的

| 项 | 原因 |
|---|---|
| FBX / Animator 导出（`AssetStudioFBXWrapper`） | 依赖 **FBX SDK** 原生库，且属于 AssetStudioMod 的核心卖点；RipPatch 的目标是**工程**而非模型文件 |
| Scene Hierarchy 树 | AssetStudioMod 的树是给 FBX 导出用的；RipPatch 的 UI 已有资源目录 |
| Switch 纹理 deswizzle | 上游实现更完整 |
| 任何 UnityCN 解密 | AssetStudioMod 本身**只做检测**，不实现解密；RipPatch 的定位也不该碰 |

---

## 4. 许可与合规

- AssetStudioMod：**GPL-3.0**（`LICENSE`）。RipPatch 同为 GPL-3.0，**许可证兼容**，
  复制代码是合法的，但需要：
  - 保留原作者署名（aelurum / Perfare）；
  - 在 `docs/THIRD-PARTY-NOTICES.md` 里登记「代码移植自 AssetStudioMod」，并说明移植范围；
  - 按 GPL-3.0 分发时，RipPatch 本就要求一并提供源码，无额外负担。
- **FMOD 不在 GPL 覆盖范围内**：它是第三方商业中间件，只能作为**可执行程序的运行时依赖**
  动态链接/附带，且需遵守其 `FMOD Studio 许可`（一般在游戏里随附）。若要引入，
  建议**作为可选组件**（缺失时自动降级为「原格式直出」），并在 `licenses/` 里单独放一份。
- `SixLabors.ImageSharp`：Apache-2.0，可自由包含，需保留 NOTICE。

---

## 5. 建议的落地顺序

1. **第 1 步（半天）**：恢复「图集旋转」诊断日志（2.2），零风险，立刻提升可诊断性。
2. **第 2 步（1–2 天）**：Sprite 四个边界字段（2.1），
   其中 `alphaTexture` 和「按 `m_Rect` 出画布」对 UI 类游戏价值最大，可先做这两个。
3. **第 3 步（半天）**：旧版 Raw Wav 导出（2.3 的折中方案 1 + 魔数兜底 2），覆盖老游戏。
4. **第 4 步（1 天）**：`Texture2DArray` 单层预览（2.4）。
5. **视需要**：过滤能力（2.6）→ FMOD（2.3 完整版）→ Live2D（2.5，独立分支）。

---

## 附：关键代码索引

**AssetStudioMod**

| 主题 | 文件 | 行 |
|---|---|---|
| Sprite 裁切 / 回正 / Tight / alpha 蒙版 / downscale / 原始尺寸 | `AssetStudioUtility/SpriteConverter.cs` | 40–331 |
| Sprite 数据布局（含 `settingsRaw` 位提取） | `AssetStudio/Classes/Sprite.cs` | 19–59 |
| SpriteAtlas 数据布局 | `AssetStudio/Classes/SpriteAtlas.cs` | 83–168 |
| 音频转码（FMOD） | `AssetStudioUtility/Audio/AudioClipConverter.cs` | 64–286 |
| WebP / BMP / TGA 编码 | `AssetStudioUtility/ImageExtensions.cs` | 13–78 |
| 过滤器语义 | `AssetStudioCLI/Options/CLIOptions.cs` | 466–521 |
| 容器名归一化 | `AssetStudioCLI/Studio.cs` | 1033–1070 |
| Live2D 导出 | `AssetStudioUtility/CubismLive2DExtractor/` | 全部 |

**RipPatch**

| 主题 | 文件 |
|---|---|
| Sprite 像素还原 | `RipPatch/Sprites/SpriteImageDecoder.cs` |
| Sprite 网格算法 | `RipPatch/Sprites/SpriteUtility.cs`、`SpriteMeshGenerator.cs` |
| 图集展平 | `RipPatch/Patches/SpriteAtlasFlattenPatch.cs` |
| 单文件导出 | `RipPatch/Api/SingleAssetExporter.cs` |
| 音频探测 | `RipPatch/Api/AssetProbe.cs`（`GetAudioBytes`） |
| 上游图集展平实现 | `AssetRipper/Source/AssetRipper.Export.UnityProjects/Textures/SpriteAtlasFlattener.cs` |
| 上游 Sprite 归一化 | `AssetRipper/Source/AssetRipper.Processing/Textures/SpriteProcessor.cs` |
| 上游纹理导入设置 | `AssetRipper/Source/AssetRipper.Export.UnityProjects/Textures/ImporterFactory.cs`、`TextureExportCollection.cs` |
