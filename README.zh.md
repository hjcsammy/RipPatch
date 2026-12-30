<div align="center">

<img src="Assets/icons/icon-256.png" width="120" alt="RipPatch">

<h1>RipPatch</h1>

<p><strong>把 Unity 游戏资源还原成可以直接打开的工程</strong></p>

<p>
  <a href="#快速开始">快速开始</a> ·
  <a href="#功能">功能</a> ·
  <a href="#修复了什么">修复了什么</a> ·
  <a href="#文档">文档</a> ·
  <a href="#构建">构建</a>
</p>

<p>
  <strong>中文</strong> · <a href="README.md">English</a>
</p>

<p>
  <a href="https://github.com/hjcsammy/RipPatch/releases/latest">
    <img src="https://img.shields.io/badge/Download-latest%20release-2ea44f?style=for-the-badge" alt="下载">
  </a>
</p>

</div>

---

RipPatch 在 [AssetRipper](https://github.com/AssetRipper/AssetRipper) 的导出流程上做增强。

AssetRipper 把游戏资源「搬」成工程，但那是**数据搬运，不是语义还原**——很多资源依赖
编辑器在导入时重新计算的东西，原样搬运就是错的或缺失的。RipPatch 把这些补齐：
导出的工程不是「能打开但跑不起来」，而是真的能编辑、能编译。

> 这是第三方工具，**不是 AssetRipper 的官方版本**，与上游项目没有隶属关系。

> [!IMPORTANT]
> **Windows（x64）已实测可用；macOS / Linux 可交叉发布，但仍属实验性支持（尚未实机验证）。**
> Releases 里目前只提供 `win-x64` 包。默认桌面界面是 Avalonia；原生媒体库按目标平台选择：
> Windows / macOS 随包带入 LibVLC，Linux 使用系统 libvlc。请把 Linux / macOS 产物先当作测试版。
> 适配进度会在此处与 [Releases](https://github.com/hjcsammy/RipPatch/releases) 更新。

## 快速开始

### 只想用的话

1. **[下载最新版本](https://github.com/hjcsammy/RipPatch/releases/latest)**（约 261 MB 的 zip）
2. 解压到任意目录
3. 双击 **`RipPatch.cmd`**

就这样。**不用装 .NET、不用 git、不用编译**——运行时已经打包在里面。

解压后是这样：

```
RipPatch-1.0.0-win-x64\
  RipPatch.cmd        ← 双击这个
  使用说明.txt
  RipPatch\           ← 程序本体
    RipPatch.exe
```

不用进 `RipPatch\` 找 exe——那里面有 450 个运行时文件，必须和 exe 待在一起，
所以正确的启动方式是双击外面的 `RipPatch.cmd`。

### 从源码构建

克隆仓库后双击：

```
启动.vbs        （或 Start.vbs，同一份无窗口启动器）
```

第一次双击会自动准备环境、拉取依赖、编译（约 2–5 分钟）；之后再双击直接打开界面（几秒）。
无窗口启动器通过 WScript 运行隐藏的 PowerShell 脚本，不会创建或留下终端窗口；完成后只出现 RipPatch 窗口。
首次构建或检测到代码更新时会先弹出准备提示。启动失败会弹出对话框说明原因。
`启动.cmd` / `Start.cmd` 仍可使用：不带参数时会立即转交 `启动.vbs`，带参数时保留终端输出。

偏好命令行的等价做法：

```powershell
.\tools\arp.ps1                    # 检查 + 构建 + 打开界面
.\tools\arp.ps1 run <游戏> <输出>   # 命令行导出，不开界面
.\tools\arp.ps1 doctor             # 只体检，不改动任何东西
```

在 macOS / Linux 上从源码构建需要自己安装 .NET 11 SDK，然后按 RID 发布（在 Windows 上也可以交叉发布）：

```bash
dotnet publish RipPatch/RipPatch.csproj -c Release -r linux-x64 --self-contained true -o publish/RipPatch-linux-x64
dotnet publish RipPatch/RipPatch.csproj -c Release -r osx-arm64 --self-contained true -o publish/RipPatch-osx-arm64
```

Linux 需要系统安装 libvlc（Debian / Ubuntu：`sudo apt install libvlc-dev vlc-plugin-base`）；
Windows / macOS 的 LibVLC 由 NuGet 包自动带入。`arp.ps1` 的自动安装与启动流程仍以 Windows 为主机。
详见 **[使用指南](docs/USAGE.md)**。

## 功能

RipPatch 使用单一的 **Avalonia 桌面界面**，后端在本进程内运行。界面提供导入、资源浏览与
缩略图网格、名称/类型与全文搜索、图片/音频/视频/3D/字体/文本预览、单文件与批量导出、
按岗位预设、右键操作、导出体检、日志、设置与关于页面，并支持中英文界面。

### 浏览与预览

- 按名称 / 类型 / 集合搜索，支持多关键词
- **搜内容**：在配置表 / 文案（TextAsset）里按关键词搜索，给出命中次数、行号与上下文，
  可带高亮看全文
- **列表**与**缩略图网格**两种视图，网格视图一屏可扫几十张图
- 图片、音频、视频、字体预览
- **3D 模型预览**：拖拽旋转、滚轮缩放，无需任何第三方库

### 导出

| 方式 | 说明 |
|---|---|
| 整包导出 | 导出完整工程，可按类型筛选 |
| 按岗位导出 | 美术（图片 / 模型材质 / 动画）、策划（文案配置表）各一个按钮，点完仍可改 |
| 右键单文件 | 直接把一个资源存成 png / glb / wav / txt…，或按原格式导出 |
| 右键复制 | 复制名称 / 属性表 / 资源路径，便于提工单、贴聊天 |
| 批量导出 | 多选后一次导出，显示剩余时间，可按类型分子文件夹，失败项自动保留供重试 |

### 界面

两个界面都提供深色 / 浅色 / **跟随系统**主题与语言切换；桌面版部分页面的英文文案仍在补齐中。

## 修复了什么

| 补丁 | 修复的问题 |
|---|---|
| **Shader** | 用内置反编译器替代占位 shader，输出可编译的 ShaderLab |
| **Sprite 网格** | Tight 网格缺失时，按 Unity 的算法重新生成 vertices/indices |
| **Sprite 轮廓** | 修复 `outline` / `physicsShape` 坐标系错位、`m_Pivot` 越界、Single/Multiple 模式误判 |
| **Sprite 归属** | 同一个 Sprite 被两张图集纹理引用时导出会崩溃，改为只归第一张 |
| **Sprite 图集拆解** | 打进 SpriteAtlas 的 Sprite 拆成独立纹理，导出的不再是一堆看不见的 `.asset` |
| **纯 alpha 纹理** | `Alpha8` 导出成白底透明图，而不是全黑 |
| **旧版动态字体** | 清掉悬空图集引用，让 Unity 重新渲染 |
| **脚本引用** | 补齐 `Plugins/` 与 `Packages/manifest.json` 里缺失的条目 |
| **资源去重** | 内容相同的资源只导一份，其余改写成引用，不产生 Missing |
| **MonoBehaviour 容错** | 结构不匹配时宽松读取并重试，日志限流 |
| **TypeTree 容错** | 没有 C# 类接管的资源逐字段恢复，不再整条作废 |
| **临时目录** | 清理上游导入残留的临时目录，避免占用几个 GB |

### Sprite 预览与导出

Sprite 的像素化沿用 AssetStudioMod 的那一套，而不是上游「把 `m_RD.texture` 整张端出来」的做法
（面板里预览一片图集、导出的 `.asset` 在 Unity 里看不见，都是同一个根因）：

| 场景 | 行为 |
|---|---|
| 面板 / 网格缩略图预览 | 显示 **Sprite 自己那一块**：按 `textureRect` 裁切、打包旋转回正、Tight 网格抠图 |
| 右键「导出这一个」 | 写出一张小 png（= 预览里看到的那张） |
| 整包导出 | 图集 Sprite 被拆成独立纹理：`Assets/Texture2D/<名字>.png` + 同名 importer，Prefab 里的引用直接可用 |

## 已知限制

**IL2CPP 元数据被加密的包无法自动还原脚本。**
如果 `global-metadata.dat` 的开头不是 `AF 1B B1 FA`，说明它被保护过。此时资源能正常导出，
但脚本类会是空的，Prefab 里的组件引用找不到对应类，UI 显示不出来。这是数据源的问题，
工具层面无法自动解决。

可以用 **dummy DLL** 缓解：把 Il2CppDumper 生成的脚本程序集目录填到导入页的「脚本程序集目录」，
或者命令行使用 `--dummy-dll <目录>`。RipPatch 会在导入前加载目录顶层的 DLL（不递归子目录）
并用它们做脚本类型解析，从而恢复脚本类名和字段；方法体仍是空壳，不会恢复真实逻辑。

**无法打包成单个 exe。**
本项目依赖 Harmony 做运行期补丁，而 Harmony 需要从磁盘加载 `clrjit.dll` 生成 IL stub，
这个查找过程不认单文件打包的解压目录。发布方式是「自包含目录 + zip」，解压即用，
目标机器不需要装 .NET。

**不保证对任意游戏通用。**
部分补丁的坐标换算基于对具体游戏数据的逆向分析，换游戏可能需要重新校准。

## 文档

| 文档 | 内容 |
|---|---|
| [使用指南](docs/USAGE.md) | 怎么用、参数、环境要求、排错 |
| [JSON API](docs/json-api.md) | 后端接口，也是脚本化调用的入口 |
| [第三方声明](docs/THIRD-PARTY-NOTICES.md) | 依赖组件与各自许可 |

## 构建

> **Windows 实测可用。** `tools/arp.ps1` 在 Windows 上运行，默认发布 `win-x64`，也可用
> `-Runtime linux-x64` / `-Runtime osx-arm64` 交叉发布；在 Linux / macOS 上请用上面的
> `dotnet publish` 命令。原生依赖已按 RID 条件化（macOS 用 `VideoLAN.LibVLC.Mac`，Linux 用系统
> libvlc），但 **macOS / Linux 还没有在真机上运行验证**；Linux 媒体预览需要系统 libvlc。

需要 **.NET 11 SDK**。两个依赖以子模块引入，版本由 `tools/arp.ps1` 自动锁定：

| 目录 | 内容 | 版本 |
|---|---|---|
| `AssetRipper/` | 上游本体 | `2.1.0` |
| `ShaderRipper/` | shader 反编译器 | tag `v1.2.6` |

```powershell
.\tools\arp.ps1 build      # 自动补 SDK、拉依赖、编译
.\tools\arp.ps1 publish    # 发布到 publish/RipPatch-win-x64/
.\tools\arp.ps1 publish -Runtime linux-x64   # 在 Windows 上交叉发布 Linux 版
.\tools\arp.ps1 package    # 发布 + 打包 zip（约 261 MB，解压即用）
dotnet test RipPatch.slnx  # 201 个测试
```

> ShaderRipper 必须是 **v1.2.6+**：shader 桥接使用了 v1.2.6 新增的 GrabPass/UsePass
> 字段；补丁还调用 `Translate(model, includeDxbc)` 并读 `DxbcPrograms`（v1.2.5 引入，
> v1.2.4 编译不过）。随仓库固定的版本是 tag `v1.2.6`。

### 结构与补丁写法

```
RipPatch/
  Patches/          每个补丁一个文件，用 [PatchMethod] 注解声明目标
  Patching/         注解、注册器、确定性重载排序
  Sprites/          移植自 Unity 的 SpriteUtility + SpriteMeshGenerator
  Shader/           shader 导出器
  Api/              UI 的 JSON 端点
  Desktop/          Avalonia 12 桌面壳（视图、API 客户端、OpenGL 模型预览）
Assets/             图标（icon.svg / icon.ico / 各尺寸 png）
tools/arp.ps1       一键：环境检查 / 拉依赖 / 构建 / 发布 / 运行
```

补丁目标用注解声明，编译期由 Roslyn 分析器校验、运行期由注册器绑定，两侧共用同一份声明：

```csharp
[PatchMethod(typeof(ExportHandler), nameof(ExportHandler.Export), PatchType = PatchType.Postfix)]
public static void DoSomething(GameData gameData, string outputPath, FileSystem fileSystem) { ... }
```

分析器检查目标是否存在、重载索引是否越界、参数注入是否合法（HRP001/002/003…）。
绑定失败在启动时直接抛异常，不静默跳过。

## License

**GPL-3.0** —— 因为本项目链接了同样以 GPL-3.0 发布的 AssetRipper。

这意味着**分发二进制时必须同时提供源码**，且不能改为闭源。详见 [License](License)。

## 来源与本项目改动

本项目基于 [StArraySharp/AssetRipperPatcher](https://github.com/StArraySharp/AssetRipperPatcher)
（GPL-3.0）修改而来。**核心架构与大部分补丁实现来自原项目**，包括：

- 补丁注册机制（`[PatchMethod]` 注解 + Roslyn 分析器校验 + 运行期绑定）
- Shader 反编译导出流程
- Sprite 网格生成器（移植自 Unity 的 `SpriteUtility` / `SpriteMeshGenerator`）
- 现有的多数 Patches 实现

**本项目相对原项目做了什么**：

| 类别 | 改动 |
|---|---|
| 品牌 | 项目/命名空间/产物重命名为 RipPatch（原 AssetRipperPatcher） |
| 新增补丁 | Sprite 归属冲突（同一 sprite 被两张图集引用时导出崩溃）、临时目录清理、LoadedGameData 暴露 |
| 新增功能 | 单文件导出（含路径护栏，防止误删用户目录）；文本内容搜索、按岗位导出预设、右键复制 |
| 界面增强 | 缩略图网格视图、3D 模型预览、批量导出（剩余时间 / 分子目录）、导出类型筛选、深/浅/跟随系统主题 |
| 工具链 | `tools/arp.ps1` 一键构建、`启动.vbs` / `启动.cmd` 启动器、发布打包流程 |
| 文档 | 全部 README / 使用指南 / 图标 |

原有代码的著作权归原作者所有，本项目整体继续以 **GPL-3.0** 分发。

> 如果你要基于本项目继续改，同样适用 GPL-3.0，也请保留这一段。

## 致谢

- [AssetRipper](https://github.com/AssetRipper/AssetRipper) —— 资源解析与工程导出（GPL-3.0）
- [ShaderRipper](https://github.com/StArraySharp/ShaderRipper) —— shader 反编译（Apache-2.0 + GPL 链接例外）
- [Harmony](https://github.com/pardeike/Harmony) —— 运行期补丁（MIT）
- [Avalonia](https://github.com/AvaloniaUI/Avalonia) —— 跨平台桌面界面框架（MIT）
- [Semi.Avalonia](https://github.com/irihitech/Semi.Avalonia) —— 桌面界面控件主题（MIT）
- [LibVLCSharp](https://github.com/videolan/libvlcsharp) / [LibVLC](https://www.videolan.org/vlc/libvlc.html) —— 音频 / 视频预览（LGPL-2.1+）

完整清单与许可副本见 [docs/THIRD-PARTY-NOTICES.md](docs/THIRD-PARTY-NOTICES.md)。
