指南

把 Unity 游戏导出成「能在 Unity 里打开、能跑起来」的工程。

本文面向**使用者**。想了解实现原理、补丁写法、代码结构，看 [README](../README.zh.md)；
想脚本化调用 HTTP 接口，看 [JSON API](json-api.md)。

> **界面说明：** RipPatch 使用 Avalonia 原生桌面界面（下称「桌面版」）。旧的 Web 界面与
> 浏览器回退入口已移除。

---

## 目录

1. [最快路径](#1-最快路径)
2. [导出游戏](#2-导出游戏)
3. [浏览与预览](#3-浏览与预览)
4. [导出单个文件](#4-导出单个文件)
5. [界面](#5-界面)
6. [命令速查](#6-命令速查)
7. [环境要求](#7-环境要求)
8. [出问题怎么办](#8-出问题怎么办)

---

## 1. 最快路径

前提：**Windows 10/11 x64**，能上网。macOS / Linux 目前可交叉发布，但尚未实机验证，见第 7 节。

**双击仓库根目录的 `启动.vbs`**（或 `Start.vbs`，两个是同一份无窗口启动器）。

第一次双击会自动做完：环境检查 → 补装缺失的 .NET 11 SDK → 拉取依赖 → 编译 → 打开界面。
之后再双击就是直接打开界面，几秒。

无窗口启动器通过 WScript 运行隐藏的 PowerShell 脚本，不会创建或留下终端窗口；完成后只出现 RipPatch 窗口。
首次构建或检测到代码更新时会先弹出准备提示；启动失败会用对话框说明原因。
`启动.cmd` / `Start.cmd` 也能用：不带参数时会立即转交 `启动.vbs`，命令行带参数时保留终端输出。

> 如果 PowerShell 拦截脚本执行，用这个形式：
> `powershell -ExecutionPolicy Bypass -File .\启动.ps1`

下载中断了也没关系：**支持断点续传**，重跑同一条命令会接着下。

---

## 2. 导出游戏

### 桌面界面（默认）

```
双击 启动.vbs
```

| 步骤 | 操作 |
|---|---|
| 导入 | 左侧「导入游戏」→ 填 / 选游戏目录或单个文件（`.apk` / `.xapk` / `.assets` 等）→「开始导入」 |
| 等待 | 进度条走完；底部状态显示已载入的 Unity 版本 |
| 资源浏览 | 左侧「资源浏览」→ 顶部搜索 + 类型下拉 + 上一页 / 下一页；右侧看图片 / 音频 / 3D 模型 / 文本预览与属性 |
| 导出工程 | 左侧「导出工程」→ 填输出目录和可选类型筛选 →「开始导出」；完成后看摘要 |
| 日志 / 设置 / 关于 | 左侧对应入口；载入游戏后导入相关设置会锁定，其它设置仍可保存 |

**该选哪一层**——游戏在 `D:\Games\MyGame\`，里面长这样：

```
MyGame\
  MyGame.exe
  MyGame_Data\      ← 有这个文件夹，就选 MyGame 这一层
```

### 命令行导出

适合批量、脚本、CI。不需要开着界面：

```powershell
.\tools\arp.ps1 run "D:\Games\MyGame" "D:\Exports\MyGame"
```

- 全部补丁自动生效，不需要额外开关
- 退出码：`0` 成功，`1` 失败
- 日志写在程序目录的 `RipPatch.Headless.log`

### 只导出某些类型

大游戏全量导出要十几分钟。调试或只要某几类资源时：

```powershell
# 只要 Sprite 和 Texture2D（默认会连它们引用的依赖一起导出）
.\tools\arp.ps1 run "D:\Games\MyGame" "D:\Exports" -Only "Sprite,Texture2D"

# 通配符
.\tools\arp.ps1 run "D:\Games\MyGame" "D:\Exports" -Only "Sprite*"
```

桌面版的「导出工程」页提供同样的类型筛选输入框与常用类型标签。

> 「按岗位导出」与本节末尾的耗时对比都在桌面版中提供。

### 按岗位导出

导出页的「按岗位导出」把最常被问到的几件事做成了按钮：
点一下就把上面的「导出内容筛选」填好（填完还能继续改，不是隐藏开关）。

| 按钮 | 实际筛选 | 给谁用 |
|---|---|---|
| 只要图片 | `Sprite,Texture2D` | 美术看 UI、找参考、扒素材 |
| 只要模型与材质 | `Mesh,Material` | 美术看模型面数和材质配置，贴图与 shader 会跟着带出来 |
| 只要动画 | `AnimationClip,AnimatorController,Animation` | 动效看动作与特效节奏 |
| 只要文案与配置表 | `TextAsset` | 策划看数值、对话、本地化表，不用开 Unity |

卡片右下角会显示「这个包里大概有多少个文件」，方便先估计耗时。
这个包里没有的类型会淡化显示，但仍然可以点（有人就是想把筛选填好再自己导）。

筛选的效果很显著，实测同一个包：

| | 全量 | 只导 `Shader` |
|---|---|---|
| 文件数 | 53,472 | 103 |
| 大小 | 1.2 GB | 2.5 MB |
| 耗时 | ~15 分钟 | ~1 分钟 |

### ⚠️ 输出目录会被清空

**整包导出会先删除输出目录里的所有内容**，这是为了不混入上次的残留。

程序会拒绝这些危险位置：盘符根目录、桌面、用户主目录、系统目录。

但它**拦不住「你选了一个平时放别的东西的文件夹」**。所以请始终导出一个**专用空文件夹**，
例如 `D:\Exports\游戏名`。

> 删除不进回收站，不可恢复。

---

## 3. 浏览与预览

> 桌面版的浏览页提供本节介绍的功能：名称 / 类型搜索、分页与网格、搜内容、预览以及右键操作等。

### 两种视图

工具栏右侧可切换**列表** / **网格**：

- **列表**：信息密度高，适合按名称、大小、类型筛选
- **网格**：缩略图墙，适合找图（透明图片有棋盘格底衬）

切换会被记住，下次打开还是你习惯的那个。

### 3D 模型预览

选中 `Mesh` 类型，在「预览」标签里直接画出模型：

- **拖动**旋转，**滚轮**缩放
- 需要原始文件时点「下载 GLB 模型」

用的是内置的轻量 OpenGL（ANGLE）渲染器，不依赖任何第三方模型查看库。
压缩或加密过的 mesh 会显示「无法预览」，这时只能下载 GLB 看原文件。

### 搜索

搜索框支持多关键词（空格分隔，全部命中才显示），匹配范围包括：
资源名、类名、集合名、原始路径。

配合左侧的类型筛选可以快速收敛到目标资源。

### 搜内容（在配置表 / 文案里搜）

上面那个搜索框只匹配**资源名**。想知道「这个道具 ID 出现在哪些表里」
「这句台词的主键叫什么」，点工具栏的「**搜内容**」：

1. 输入关键词（多词空格分隔，**全部**命中才算一条），回车
2. 结果列出命中的文本资源、命中次数，以及每处命中的上下文和行号
3. 点某条结果 → 回到列表并打开它的「文本」标签；点「看全文」→ 带高亮看整份内容

只扫文本资源（`TextAsset`：`.json` / `.csv` / `.txt` / `.xml` / `.lua` …），
二进制内容会被跳过。几百个文本资源一般 1～2 秒出结果。

---

## 4. 导出单个文件

> 下面的右键单文件导出和批量导出都在桌面版中提供。

在资源列表里**右键**任意一行 →「导出这个文件」。

| 资源类型 | 导出的文件 |
|---|---|
| 图片 | `.png` |
| 模型 | `.glb` |
| 音频 | 原格式 |
| 视频 | `.mp4` |
| 字体 | `.ttf` |
| 文本 | `.txt` |
| 其它 | `.bin`（原始字节） |

选一个文件夹，里面就多出一个文件。**不会生成 `.meta`，也不会生成整个 Unity 工程**。
需要完整工程请用正常导出。

右键菜单里的其它几项：

| 菜单项 | 作用 | 适合 |
|---|---|---|
| 导出这个文件 | 默认方式，统一转成 PNG / GLB / 原格式音频 | 大多数情况 |
| 导出原尺寸 / 原格式 | 不转 PNG，按资源自己记录的格式存（`.png` / `.jpg` / `.bmp` …） | 要交回给程序，或不想再编码一次 |
| 复制名称 | 把资源名放进剪贴板 | 提工单、贴聊天记录，不用手敲 |
| 复制属性 | 属性表按「名称: 值」逐行复制 | 记录「这个贴图是什么格式、多长多宽」 |
| 复制资源路径 | 集合路径 + `pathId` | 让程序或同事精确找到同一个资源 |
| 导出预览图 | 把右侧预览里那张图存下来 | 有些资源「预览能看、导出会失败」时的兜底 |

导出成功后会在资源管理器里选中那个文件，省得自己去找。

### 批量导出

在列表或网格里 **Ctrl+点击**多选（支持 **Shift** 连选），底部会弹出操作条：

```
已选 12 项 · 约 4 秒    [ ] 导出后打开文件夹  [ ] 按资源类型分子文件夹   [导出所选] [取消选择]
```

- **剩余时间**：按上一次批量导出的实际速度估算，选完就知道大概要等多久
- **导出后打开文件夹**：导出完成自动打开目标目录，勾选状态会被记住
- **按资源类型分子文件夹**：`Sprite` 一类的进 `Sprite\`、贴图进 `Texture2D\`，
  一次导上千个文件时不会摊在同一个目录里
- 导出过程中按钮上显示 `37/1200`，剩余时间实时更新
- 用的文件夹会被记住，下次直接从这里开始

逐个导出到同一个文件夹。**部分失败会如实报告失败项，并保持选中，方便直接重试。**
只要有一项失败就不会自动清空选择，也不会假装成功。

### 安全约定

单文件导出**不会删除任何东西**：

- 只新增一个文件，不删目录、不删已有文件
- 同名文件不覆盖，自动变成 `名字 (1).png`
- 拒绝桌面、用户主目录、盘符根、系统目录

---

## 5. 界面

> 桌面版支持主题与语言切换。

### 主题

点标题栏右上角的圆形图标循环切换：

```
跟随系统 → 深色 → 浅色 → 跟随系统 …
```

- **跟随系统**（默认）：Windows 切换深浅色时界面实时跟着变
- 手动选择后会一直保持，重启也记得

### 语言

点标题栏的「中文 / EN」切换，选择同样会记住。

界面文案不在代码里，而是每种语言一个文件：

```
RipPatch\Localizations\en.json        英文（回退语言，key 以它为准）
RipPatch\Localizations\zh-Hans.json   简体中文
```

exe 旁边会有一份 `Localizations\`，**改完 JSON 重启程序即生效**，不用重新编译。
新增一种语言就是再放一个 `ja.json` 进去：文件名就是语言代码，文件里的
`"@name"` / `"@short"` 决定切换器上显示的名称。漏翻的 key 会回退英文，所以半成品翻译也能先放进去。

提交前跑一下文案检查（`tools\arp.ps1 test` 也会跑到）：

```powershell
dotnet test RipPatch.Tests --filter LocalizationTests
```

它会检查各语言是否缺 key、`{count}` 这类占位符是否与英文一致（写成 `{cout}` 时前端替换不出数字，肉眼几乎看不出来）。

---

## 6. 命令速查

```powershell
.\tools\arp.ps1                 # 检查 + 构建 + 启动界面（最常用）
.\tools\arp.ps1 setup           # 检查 + 构建，不启动
.\tools\arp.ps1 doctor          # 只体检，不动任何文件
.\tools\arp.ps1 build           # 只编译
.\tools\arp.ps1 restore         # 只拉依赖 + 还原 NuGet
.\tools\arp.ps1 publish         # 发布自包含目录
.\tools\arp.ps1 package         # 发布 + 打包成 zip（用于分发）
.\tools\arp.ps1 run             # 构建后启动界面
.\tools\arp.ps1 run <游戏> <输出>  # 命令行导出
.\tools\arp.ps1 clean           # 清掉 bin/obj/publish（子模块源码保留）
.\tools\arp.ps1 help            # 脚本自己的帮助
```

常用参数：

| 参数 | 作用 |
|---|---|
| `-Only "Sprite,Texture2D"` | 只导指定类型（仅 `run <游戏> <输出>` 有效） |
| `-Configuration Debug` | 用 Debug 构建（默认 Release） |
| `-Force` | 强制重下依赖 / `run` 时强制重建 |
| `-NoRestore` | 跳过 NuGet 还原 |
| `-Skip submodules,sdk` | 跳过某一步（`sdk` = 不自动装 .NET） |
| `-Quiet` | 少输出 |

### 分发给别人

```powershell
.\tools\arp.ps1 package
# → RipPatch-1.4.0-win-x64.zip（约 261 MB）
```

解压后双击 `RipPatch.exe` 即可，**目标机器不需要装 .NET**。

注意：

- **整个 `RipPatch\` 文件夹要一起发**，不要只给 exe —— 依赖、`Localizations`、
  `licenses` 都在旁边
- 包内已排除 `.pdb` 调试符号
- 按 GPL-3.0，分发二进制时**必须一并提供源码**（见 [第三方声明](THIRD-PARTY-NOTICES.md)）

> **为什么不是单个 exe？** 技术上做不到：本项目依赖 Harmony 做运行期补丁，
> 而 Harmony 需要从磁盘加载 `clrjit.dll` 才能生成 IL stub，它找这个库的方式
> 不兼容单文件打包模式。实测单文件版本启动即崩溃
> （`PlatformNotSupportedException: Could not locate clrjit library`），
> 手动把 clrjit.dll / coreclr.dll 放到旁边也无效。所以采用「目录 + zip」。
### 直接调用程序

不看脚本，直接调 exe 时的开关：

| 参数 | 作用 |
|---|---|
| 无参数 | 打开桌面窗口 |
| `--port 5199` | 固定端口（默认随机） |
| `--only <类型>` | 只导出指定类型（命令行导出时） |
| `--only-strict` | 配合 `--only`：只留匹配项，不跟依赖 |
| `--shader-asm` | 额外导出 DXBC 等原始 shader 子程序 |
| `--remove-packaged-dlls` | 删掉其实是 UPM 包产物的裸 DLL（**会断引用，慎用**） |

---

## 7. 环境要求

| 项 | 要求 | 缺了会怎样 | 怎么补 |
|---|---|---|---|
| 系统 | Windows 10 1703+ / 11，x64（已实测）；macOS / Linux 交叉发布产物（实验性，未实机验证） | 跑不起来 | — |
| PowerShell | 5.1（系统自带） | — | — |
| .NET SDK | **11.0** | 编译失败 | `arp.ps1` 会自动装，或手动装 |
| 图形 / 媒体运行库 | 随发布包附带 | 桌面版预览异常 | 重新下载完整发布包，不要只拷 exe |
| 网络 | 能访问 `github.com`、`api.nuget.org`、`builds.dotnet.microsoft.com` | 拉依赖 / 装 SDK / 还原失败 | 配代理 |
| 磁盘 | 约 5 GB 空闲 | 编译或发布中断 | — |
| Git | **不需要** | — | — |

> 从 GitHub 下载的压缩包没有 `.git`，`git submodule update` 会报
> `not a git repository`。`arp.ps1` 按版本直接下载源码压缩包铺到子模块目录，
> 两种情况都适用。

### macOS / Linux（实验性）

当前发布流程在 Windows 上验证；Avalonia 界面、.NET 11 与原生依赖已按目标 RID 做好交叉发布准备，
但 **macOS / Linux 版本还没有在真实机器上跑过**，请当成测试版。

在装有 **.NET 11 SDK** 的机器（Linux、macOS，或从 Windows 交叉发布）上运行：

```bash
dotnet publish RipPatch/RipPatch.csproj -c Release -r linux-x64 --self-contained true -o publish/RipPatch-linux-x64
dotnet publish RipPatch/RipPatch.csproj -c Release -r osx-arm64 --self-contained true -o publish/RipPatch-osx-arm64
```

- Windows 主机的 `arp.ps1` 也可用 `publish -Runtime linux-x64`（或 `osx-arm64`）交叉发布。
- **Linux 媒体预览**需要系统 libvlc（Debian / Ubuntu：`sudo apt install libvlc-dev vlc-plugin-base`，
  或安装 VLC 的对应运行库）。桌面界面的音频 / 视频页在找不到 LibVLC 时会禁用播放并显示原因。
- **macOS** 的 `VideoLAN.LibVLC.Mac` 会随 `osx-*` 发布自动带入；在 Apple Silicon 上请用 `osx-arm64`。
- 出版后运行入口在 `publish/RipPatch-<rid>/RipPatch`（没有 `.exe` 后缀）；Linux 如缺可执行权限先
  `chmod +x`。CLI 导出不依赖桌面窗口。
- 本次没有修改真正与平台相关的 AssetRipper 上游逻辑；如遇到问题请附系统、架构与运行日志反馈。

---

## 8. 出问题怎么办

先体检：

```powershell
.\tools\arp.ps1 doctor
```

| 现象 | 原因 | 处理 |
|---|---|---|
| `NETSDK1045: 当前 .NET SDK 不支持 net11.0` | 没装 11.0 SDK | `arp.ps1 build` 会自动装 |
| `MSB4068: 无法识别元素 <Solution>` | PATH 上的 `dotnet` 是旧版，`.slnx` 需要 9.0+ | 脚本会自动挑对的；doctor 会打印该用哪个 |
| `CS1061` / `CS1501`，缺 `DxbcPrograms` 或 GrabPass/UsePass 字段 | `ShaderRipper/` 是旧版（低于 v1.2.6） | `arp.ps1 build` 会识别并换成 v1.2.6 |
| `CS0122: 不可访问` | ShaderRipper 的 `InternalsVisibleTo` 没匹配上程序集名 | 确认用的是 `RipPatch` 这个程序集名 |
| 导出秒失败：`same key has already been added` | 同一个 Sprite 被两张图集纹理引用 | 已由「Sprite 归属」补丁修复；确认用最新版本 |
| 导出目录被拒绝 | 护栏：桌面 / 盘符根 / 用户目录 | 换一个专用子文件夹 |
| 桌面版打不开 / 闪退 | 没装 .NET 11，或缺了随包的运行库 | 用 `启动.vbs` / 完整发布包；仍不行请附日志反馈 |
| 导出后 Unity 里脚本全是 `Missing (Mono Script)` | IL2CPP 元数据被加密，或 DLL 被删 | 见 [已知限制](../README.zh.md#已知限制) |
| 想从头再来 | 产物乱了 | `.\tools\arp.ps1 clean` 后重跑 |

### 导出结果为空的 Prefab / 看不到 UI

如果不是配置问题，通常是 **IL2CPP 元数据被加密**：`global-metadata.dat` 的 magic 不是
`AF 1B B1 FA`。此时资源能导出，但脚本类为空，Prefab 里的组件引用找不到类。

可以用这段命令确认：

```powershell
# 从 apk 里取出 metadata，看前 4 字节
# 正常应该是 AF 1B B1 FA
```

这是数据源的问题，工具层面解决不了。

---

## 自己构建一个可分发的包

维护者发布版本时用的自动化脚本不包含在本仓库里。你自己打包只需要一条命令：

```powershell
.\tools\arp.ps1 package
```

产物在仓库根的 `release/<版本>/` 下：`RipPatch-<版本>-<Runtime>.zip`；默认 Windows 为 `RipPatch-<版本>-win-x64.zip`。

版本号在 `RipPatch/RipPatch.csproj` 的 `<Version>` 里改。

## 附：脚本做了什么

`tools/arp.ps1` 不含魔法，每一步都能手动对应：

```powershell
git submodule update --init --recursive     # 没有 git 时用源码压缩包代替
dotnet restore RipPatch.slnx
dotnet build   RipPatch.slnx -c Release
dotnet publish RipPatch/RipPatch.csproj -c Release -r win-x64 --self-contained true
dotnet publish RipPatch/RipPatch.csproj -c Release -r linux-x64 --self-contained true
```

区别在于它会判断每一步要不要做、缺的环境自动补、出错时说清楚缺什么。
想读明白某个命令，直接看 [tools/arp.ps1](../tools/arp.ps1)，带中文注释。

> 手动跑上面几条时，确保 `dotnet` 是 **11.0 那个**。机器上同时装了 8.0 时，
> PATH 通常指向旧版，会报 `MSB4068` 或 `NETSDK1045`。
