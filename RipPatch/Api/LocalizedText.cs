using System.Globalization;

namespace RipPatch.Api;

/// <summary>
/// 界面文案的集中定义。
///
/// <para><b>为什么不用 AssetRipper 的 Localization。</b>那套是源生成器从
/// <c>Localizations/*.json</c> 生成的、面向服务端 HTML 的静态属性，拿不到
/// 「某个枚举值对应哪段说明」的结构化数据，也没法把文案随 API 一起发给前端。
/// 这里用一张显式的双语表，前端拿到 <see cref="Text"/> 就能直接渲染。</para>
/// </summary>
internal static class LocalizedText
{
	public static string CurrentLanguage { get; private set; } = DetectSystemLanguage();

	public static void SetLanguage(string? code)
	{
		CurrentLanguage = Normalize(code);
	}

	/// <summary>
	/// 把语言代码归一到「本程序实际支持的两种」之一。
	///
	/// <para><b>为什么用前缀而不是完整列表。</b>各平台的标签写法不统一：
	/// .NET 给 <c>zh-Hans-CN</c>、浏览器给 <c>zh-CN</c>、环境变量常见 <c>zh_CN</c>。
	/// 这里统一做小写化 + 下划线转连字符，再按 <c>zh</c> 前缀判断：
	/// 只要是中国话（<c>zh</c>/<c>zh-CN</c>/<c>zh-SG</c>/<c>zh-TW</c>/<c>zh-HK</c>…）都给简体中文。
	/// 目前没有繁体文案，把繁体用户放到简体界面比塞进英文界面更可用；
	/// 以后补了繁体文案，只需在这里把 <c>zh-hant*</c>/<c>zh-tw</c>/<c>zh-hk</c>/<c>zh-mo</c>
	/// 拆出来指向新的语言代码即可。其它任何语言一律回退英文，不猜。</para>
	/// </summary>
	public static string Normalize(string? code)
	{
		string tag = code?.Trim().Replace('_', '-').ToLowerInvariant() ?? string.Empty;
		// 前缀判断要带分隔符：避免 zh 之后直接跟字母的伪标签（例如 "zhxx"）被误判。
		if (tag == "zh" || tag.StartsWith("zh-", StringComparison.Ordinal))
		{
			return "zh-Hans";
		}
		return "en";
	}

	/// <summary>
	/// 按系统语言决定初始界面语言。
	///
	/// <para><b>为什么先看 <see cref="CultureInfo.CurrentUICulture"/>。</b>
	/// 在 Windows 上它来自已安装的显示语言（MUI），比 <c>CultureInfo.InstalledUICulture</c>
	/// （系统安装语言）更贴近用户实际看到的界面语言；前者为空或不可变区域性时再退回后者。</para>
	/// </summary>
	private static string DetectSystemLanguage()
	{
		try
		{
			string tag = CultureInfo.CurrentUICulture.Name;
			if (string.IsNullOrEmpty(tag))
			{
				tag = CultureInfo.InstalledUICulture.Name;
			}
			return Normalize(tag);
		}
		catch (Exception)
		{
			// 区域数据被裁剪/损坏时不值得让程序起不来，直接按英文。
			return "en";
		}
	}

	/// <summary>取文案。<paramref name="key"/> 缺英文时回退中文，不会露出 key。</summary>
	public static string Get(string key)
	{
		Dictionary<string, string> table = CurrentLanguage == "en" ? En : Zh;
		if (table.TryGetValue(key, out string? value))
		{
			return value;
		}
		return Zh.TryGetValue(key, out string? fallback) ? fallback : key;
	}

	/// <summary>语言选项，供前端渲染切换器。</summary>
	public static IReadOnlyList<(string Code, string Name)> Languages { get; } =
	[
		("zh-Hans", "简体中文"),
		("en", "English"),
	];

		/// <summary>当前语言的完整文案表，随 /api/text 一次性发给前端。</summary>
		public static Dictionary<string, string> Export() => new(CurrentLanguage == "en" ? En : Zh, StringComparer.Ordinal);

	private static readonly Dictionary<string, string> Zh = new(StringComparer.Ordinal)
	{
		// ---- 通用 ----
		["app.name"] = "RipPatch",
		["nav.browse"] = "资源",
		["nav.tree"] = "文件",
		["nav.export"] = "导出",
		["nav.settings"] = "设置",
		["nav.log"] = "日志",
		["nav.about"] = "关于",
		["nav.import"] = "导入",
		["nav.reset"] = "重置",
		["nav.needsImport"] = "请先导入游戏文件",
		["common.save"] = "保存设置",
		["common.refresh"] = "刷新",
		["common.cancel"] = "取消",
		["common.ok"] = "确定",
		["common.browse"] = "浏览…",
		["common.loadMore"] = "加载更多",
		["common.noChange"] = "没有改动。",
		["common.saved"] = "设置已保存",
		["common.ready"] = "就绪",
		["common.importing"] = "正在导入…",
		["common.exporting"] = "正在导出…",
		["common.failed"] = "失败",
		["common.loading"] = "读取中…",
		["common.empty"] = "该资源没有可视化预览。",
		["common.notImage"] = "图片无法解码。",
		["common.readFailed"] = "读取失败",
		["common.yes"] = "是",
		["common.no"] = "否",

		// ---- 欢迎页 ----
		["welcome.title1"] = "把游戏资源",
		["welcome.title2"] = "还原成可编辑工程",
		["welcome.lead"] = "把 Unity 游戏资源还原成可直接打开的工程。自动修复 Shader、Sprite 网格与轮廓、Alpha 纹理、旧版字体，并补齐缺失的包依赖。",
		["welcome.pickFolder"] = "选择游戏目录",
		["welcome.pickFile"] = "选择单个文件",
		["welcome.fact.assets"] = "资源",
		["welcome.fact.collections"] = "集合",
		["welcome.fact.scenes"] = "场景",
		["welcome.fact.failed"] = "失败文件",

		// ---- 资源浏览 ----
		["browse.search"] = "搜索名称、类名、路径…",
		["browse.col.name"] = "名称",
		["browse.col.class"] = "类型",
		["browse.col.collection"] = "集合",
		["browse.col.size"] = "大小",
		["browse.col.dimensions"] = "尺寸",
		["browse.empty"] = "还没有导入任何文件。",
		["browse.noMatch"] = "没有匹配的资源。",
		["browse.detailPlaceholder"] = "选中左侧一行查看详情",
		["browse.selectFromEmpty"] = "选择游戏目录",
		["browse.allClasses"] = "全部",
		["browse.importHint"] = "导入文件后可按类型筛选。",
		["browse.counting"] = "正在统计…",
		["panel.classes"] = "资源类型",
		["panel.import"] = "导入游戏",
		["panel.tree"] = "文件与集合",
		["panel.export"] = "导出选项",
		["panel.settings"] = "配置说明",
		["panel.log"] = "日志来源",
		["panel.treeHint"] = "在右侧展开 bundle 与集合，点集合可跳转到资源列表。",
		["panel.exportHint"] = "导出会把全部资源写成 Unity 工程，并应用已注册的补丁。",
		["panel.settingsHint"] = "改动会立即写入设置文件；导入资源后设置会被锁定。",
		["panel.logHint"] = "包含导入、处理、导出与补丁的诊断信息。",

		// ---- 侧栏事实 ----
		["side.assets"] = "资源总数",
		["side.bundles"] = "bundle 数",
		["side.collections"] = "集合文件",
		["side.failedFiles"] = "失败文件",
		["side.targetVersion"] = "Unity 版本",
		["side.outputDir"] = "输出目录",
		["side.settingsFile"] = "设置文件",
		["side.loaded"] = "已导入",
		["side.settingsLocked"] = "已锁定 · 需先重置",
		["side.settingsEditable"] = "可编辑",
		["side.currentExportOptions"] = "当前导出选项",
		["side.logSource"] = "来源",
		["side.logSourceGeneral"] = "General",
		["side.entriesBuffered"] = "缓冲条数",
		["side.webview"] = "渲染引擎",
		["side.matched"] = "当前筛选",
		["side.sortBy"] = "排序",
		["side.importNote"] = "支持整个游戏目录，也支持单个 .assets / .bundle / .apk / .xapk 文件。",
		["side.reimportHint"] = "重新导入",
		["side.replaceWarning"] = "当前已导入资源。再次导入会清空现有索引，请先完成导出。",

		// ---- 重置 ----
		["reset.title"] = "重置并释放资源",
		["reset.confirm"] = "这会断开当前导入的游戏文件、清空资源索引并删除导出记录。设置项会重新变为可编辑。确定继续吗？",
		["reset.done"] = "已重置",

		// ---- 详情 ----
		["detail.tab.preview"] = "预览",
		["detail.tab.info"] = "属性",
		["detail.tab.text"] = "文本",
		["detail.tab.json"] = "JSON",
		["detail.tab.yaml"] = "YAML",
            ["detail.tab.fields"] = "字段",
            ["detail.fieldsUnavailable"] = "这个资源没有可解码的脚本字段。",
		["detail.tab.tree"] = "层级",
		["detail.treeUnavailable"] = "这个资源没有组件层级（只有 GameObject 和组件才显示）。",
		["detail.fieldsFilter"] = "过滤字段名或值…",
		["detail.fieldsNoMatch"] = "没有匹配的字段。",
		["detail.treeJump"] = "点击打开这个资源",
		["export.health"] = "检查工程",
		["health.title"] = "工程健康检查",
		["health.close"] = "收起",
		["health.running"] = "检查中…",
		["health.scanned"] = "扫描 {count} 个资源",
		["health.scripts"] = "脚本 {resolved}/{total} 可解析",
            ["detail.fieldsCount"] = "{count} 个字段 · {type}",
            ["detail.fieldRefHint"] = "引用 pathId {id}",
		["detail.downloadGlb"] = "下载 GLB 模型",
		["detail.downloadFont"] = "下载字体文件",
		["detail.pngPreview"] = "PNG 预览",
		["theme.switch"] = "切换主题",
		["theme.mode.system"] = "跟随系统",
		["theme.mode.dark"] = "深色",
		["theme.mode.light"] = "浅色",
		["export.onlyTitle"] = "导出内容筛选",
		["export.onlyHint"] = "留空导出全部。点下面的类型可快速添加；多个用逗号分隔，支持 * 通配。依赖会自动带上。",
		["export.onlyPlaceholder"] = "例如 Sprite,Texture2D 或 Sprite*",
		["export.onlyClear"] = "清空",
		["export.onlyStrict"] = "只保留匹配的类型，不跟依赖（引用会断，适合快速查看）",
		["browse.viewList"] = "列表视图",
		["browse.viewGrid"] = "网格视图（缩略图）",
		["batch.selected"] = "已选 {count} 项",
		["batch.export"] = "导出所选",
		["batch.clear"] = "取消选择",
		["batch.done"] = "已导出 {ok} 个文件 → {path}",
		["batch.donePartial"] = "成功 {ok} 个，失败 {failed} 个（失败的仍保持选中，可直接重试）",
		["detail.modelUnavailable"] = "无法预览这个模型",
		["detail.modelHint"] = "拖动旋转，滚轮缩放",
		["context.exportOne"] = "导出这个文件",
		["context.exportOneHint"] = "图片存 PNG，模型存 GLB，音频存原格式",
		["context.pickOutput"] = "选择导出目录",
		["context.typeOutput"] = "输入导出目录的完整路径：",
		["context.exporting"] = "正在导出 {name}…",
		["context.exported"] = "已导出 → {path}",
		["context.exportFailed"] = "导出失败",
		["detail.prop.className"] = "类名",
		["detail.prop.collection"] = "集合",
		["detail.prop.collectionPath"] = "集合路径",
		["detail.prop.originalPath"] = "原始路径",
		["detail.prop.originalName"] = "原始文件名",
		["detail.prop.extension"] = "扩展名",
		["detail.prop.mainAsset"] = "主资源",
		["detail.prop.assetBundle"] = "AssetBundle",
		["detail.prop.size"] = "尺寸",

		// ---- 导出 ----
		["export.title"] = "导出 Unity 工程",
		["export.lead"] = "把已导入的资源写成可在 Unity 中直接打开的工程目录。",
		["export.pathPlaceholder"] = "输出目录，例如 D:\\Exports\\MyGame",
		["export.pickDir"] = "选择目录…",
		["export.subfolder"] = "在输出目录下创建时间戳子文件夹",
		["export.start"] = "开始导出",
		["export.openOutput"] = "打开输出目录",
		["export.preparing"] = "准备中…",
		["export.needLoad"] = "请先导入游戏文件。",
		["export.needPath"] = "请先选择输出目录。",
		["export.done"] = "导出完成",
		["export.failed"] = "导出失败",
		["export.completed"] = "完成：",
		["import.done"] = "导入完成",
		["import.failed"] = "导入失败",

		// ---- 设置 ----
		["settings.locked"] = "已经导入资源，设置已锁定。请先重置再修改。",
		["settings.group.import"] = "导入",
		["settings.group.processing"] = "处理",
		["settings.group.export"] = "导出",
		["settings.group.experimental"] = "实验性",

		// 设置项标题
		["setting.Import.ScriptContentLevel"] = "脚本内容级别",
		["setting.Import.StreamingAssetsMode"] = "StreamingAssets 处理",
		["setting.Import.DefaultVersion"] = "默认 Unity 版本",
		["setting.Import.TargetVersion"] = "目标 Unity 版本",
		["setting.Processing.EnablePrefabOutlining"] = "Prefab 展开",
		["setting.Processing.EnableStaticMeshSeparation"] = "静态网格拆分",
		["setting.Processing.EnableAssetDeduplication"] = "资源去重",
		["setting.Processing.RemoveNullableAttributes"] = "移除可空注解",
		["setting.Processing.PublicizeAssemblies"] = "程序集公开化",
		["setting.Processing.BundledAssetsExportMode"] = "内嵌资源导出",
		["setting.Export.AudioExportFormat"] = "音频格式",
		["setting.Export.ImageExportFormat"] = "图片格式",
		["setting.Export.LightmapTextureExportFormat"] = "Lightmap 格式",
		["setting.Export.ScriptExportMode"] = "脚本导出模式",
		["setting.Export.ScriptLanguageVersion"] = "脚本语言版本",
		["setting.Export.ScriptTypesFullyQualified"] = "脚本类型全限定",
		["setting.Export.ShaderExportMode"] = "Shader 导出模式",
		["setting.Export.SpriteExportMode"] = "Sprite 导出模式",
		["setting.Export.TextExportMode"] = "文本导出模式",
		["setting.Export.TerrainExportMode"] = "地形导出模式",
		["setting.Export.ExportUnreadableAssets"] = "导出不可读资源",
		["setting.Export.PreferOriginalTextureExtension"] = "优先原始纹理扩展名",
		["setting.Export.SaveSettingsToDisk"] = "保存设置到磁盘",

		// 设置项说明（与原始 WebUI 对齐）
		["setting.Import.DefaultVersion.desc"] = "版本号在游戏文件中缺失时使用的 Unity 版本。",
		["setting.Import.TargetVersion.desc"] = "把所有资源转换到的目标 Unity 版本。实验性。",
		["setting.Processing.EnablePrefabOutlining.desc"] = "把 Prefab 的层级展开成独立资源，便于阅读但文件更多。",
		["setting.Processing.EnableStaticMeshSeparation.desc"] = "把合并的静态网格拆回原始网格。",
		["setting.Processing.EnableAssetDeduplication.desc"] = "内容完全相同的资源只导出一份，其余改写为指向它的引用（GUID 与 fileID 一并保持一致，所以不会出现 Missing）。只处理纹理、网格、音频、着色器、材质等纯数据类型；每条资源必须独占一个导出集合。实验性。",
		["setting.Processing.RemoveNullableAttributes.desc"] = "导出脚本时移除可空引用注解。",
		["setting.Processing.PublicizeAssemblies.desc"] = "把程序集的 internal 成员改成 public。",
		["setting.Export.ScriptTypesFullyQualified.desc"] = "反编译脚本里的类型引用使用完全限定名。",
		["setting.Export.ExportUnreadableAssets.desc"] = "连无法完整解析的资源也一并导出（可能产出不完整的文件）。",
		["setting.Export.PreferOriginalTextureExtension.desc"] = "纹理有原始扩展名（如 .png）时优先使用它，而不是所选格式。",
		["setting.Export.SaveSettingsToDisk.desc"] = "把当前设置写入程序目录的 AssetRipper.Settings.json。",

		// ---- 下拉选项：显示名 ----
		["opt.ShaderExportMode.Dummy"] = "虚拟着色器（Dummy Shader）",
		["opt.ShaderExportMode.Yaml"] = "Yaml 资源",
		["opt.ShaderExportMode.Decompile"] = "反编译",
		["opt.SpriteExportMode.Yaml"] = "Yaml",
		["opt.SpriteExportMode.Native"] = "Unity",
		["opt.SpriteExportMode.Texture2D"] = "纹理（Texture）",
		["opt.AudioExportFormat.Yaml"] = "Yaml",
		["opt.AudioExportFormat.Native"] = "原始格式（Raw）",
		["opt.AudioExportFormat.PreferWav"] = "转换成 WAV",
		["opt.AudioExportFormat.Default"] = "默认",
		["opt.TextExportMode.Bytes"] = "字节（Bytes）",
		["opt.TextExportMode.Txt"] = "纯文本（Plain Text）",
		["opt.TextExportMode.Parse"] = "解析（Parse）",
		["opt.ScriptExportMode.Decompiled"] = "反编译",
		["opt.ScriptExportMode.Hybrid"] = "混合",
		["opt.ScriptExportMode.DllExportWithRenaming"] = "导出重命名后的 DLL",
		["opt.ScriptExportMode.DllExportWithoutRenaming"] = "导出未重命名的 DLL",
		["opt.ScriptContentLevel.Level0"] = "0 级",
		["opt.ScriptContentLevel.Level1"] = "1 级",
		["opt.ScriptContentLevel.Level2"] = "2 级",
		["opt.ScriptContentLevel.Level3"] = "3 级",
		["opt.BundledAssetsExportMode.GroupByAssetType"] = "按资源类型分组",
		["opt.BundledAssetsExportMode.GroupByBundleName"] = "按包名分组",
		["opt.BundledAssetsExportMode.DirectExport"] = "直接导出",
		["opt.StreamingAssetsMode.Ignore"] = "忽略",
		["opt.StreamingAssetsMode.Extract"] = "提取",

		// ---- 下拉选项：说明（选中后显示）----
		["desc.ShaderExportMode.Dummy"] = "导出色着色器为虚拟着色器。虽然保留了 Properties 和 FallBack 等数据，但使用通用且不透明的着色器代码。",
		["desc.ShaderExportMode.Yaml"] = "导出为 Yaml 资源。实验性，仅可用于在 Unity Editor 中查看，Editor 可能随机损坏这些文件。",
		["desc.ShaderExportMode.Decompile"] = "导出为 ShaderLab 反编译结果。本构建通过 ShaderRipper 完整反编译（上游已移除该功能）。",
		["desc.SpriteExportMode.Yaml"] = "导出成可在文本编辑器中查看的 Yaml 资源。这是确保精准恢复所有 Sprite 元数据的唯一模式。打进图集的 Sprite 会被 RipPatch 拆成独立纹理，不会变成看不见的 .asset。",
		["desc.SpriteExportMode.Native"] = "导出为 Unity 原生 Sprite 格式（网格与轮廓写入 .meta）。不能在 Unity 外查看。",
		["desc.SpriteExportMode.Texture2D"] = "导出为 Sprite Sheet 图片。可在 Unity 外查看，但导出速度更慢。",
		["desc.AudioExportFormat.Default"] = "按 FSB 里内嵌的内容类型导出。大多数是 WAV，部分是 OGG。",
		["desc.AudioExportFormat.Yaml"] = "导出为 Yaml 资源和 resS 文件。安全选项，出问题时可作为备份。",
		["desc.AudioExportFormat.Native"] = "原始 FSB 音频。无法导入 Unity，仅建议高级用户使用。",
		["desc.AudioExportFormat.PreferWav"] = "把所有音频转换成 WAV。不建议导入 Unity 时使用，可能因重压缩损失音质。",
		["desc.TextExportMode.Bytes"] = "把 Text Asset 的原始数据导出为 .bytes 文件。",
		["desc.TextExportMode.Txt"] = "导出为纯文本文件（.txt）。",
		["desc.TextExportMode.Parse"] = "导出为纯文本并猜测正确扩展名（例如 JSON 用 .json）。",
		["desc.ScriptExportMode.Decompiled"] = "用 ILSpy 反编译生成 C# 源码。可靠但耗时，且可能包含许多编译错误。",
		["desc.ScriptExportMode.Hybrid"] = "Assembly-CSharp 之类的特殊程序集反编译，其余以编译后的 DLL 导出。",
		["desc.ScriptExportMode.DllExportWithRenaming"] = "尚未实现。",
		["desc.ScriptExportMode.DllExportWithoutRenaming"] = "程序集以编译后的 DLL 导出。Unity 可能会覆写 Assembly-CSharp 之类的特殊程序集。",
		["desc.ScriptContentLevel.Level0"] = "不导出脚本。",
		["desc.ScriptContentLevel.Level1"] = "反编译导出时移除方法体。",
		["desc.ScriptContentLevel.Level2"] = "默认。Mono 游戏导出完整方法，IL2Cpp 游戏导出占位方法。",
		["desc.ScriptContentLevel.Level3"] = "尽可能安全地恢复 IL2Cpp 方法。",
		["desc.BundledAssetsExportMode.GroupByAssetType"] = "内嵌资源与其他文件中的资源同样处理。",
		["desc.BundledAssetsExportMode.GroupByBundleName"] = "内嵌资源按 AssetBundle 名称分组。",
		["desc.BundledAssetsExportMode.DirectExport"] = "内嵌资源不分组直接导出。",
		["desc.StreamingAssetsMode.Ignore"] = "跳过 StreamingAssets 目录。某些游戏会因此导出失败，但速度更快、体积更小。",
		["desc.StreamingAssetsMode.Extract"] = "原样提取 StreamingAssets 目录内容。",
		["desc.Export.ImageExportFormat"] = "这会影响所有导出的图片。",
		["desc.Export.LightmapTextureExportFormat"] = "这会影响所有导出的光照贴图。",
		["desc.Export.ScriptLanguageVersion"] = "反编译脚本时使用的 C# 语言版本。",

		// ---- 日志 ----
		["log.filter"] = "过滤日志…",
		["log.autoscroll"] = "自动滚动",
		["log.clear"] = "清空视图",
		["log.empty"] = "暂无日志。导入或导出时这里会实时输出。",

		// ---- 对话框 ----
		["dialog.pickGameFolder"] = "选择游戏目录",
		["dialog.pickGameFile"] = "选择游戏文件",
		["dialog.pickOutput"] = "选择导出目录",
		["dialog.allFiles"] = "所有文件 (*.*)",
		["dialog.pathPlaceholder"] = "输入路径",
		["dialog.pathRequired"] = "路径不能为空。",
	};

	private static readonly Dictionary<string, string> En = new(StringComparer.Ordinal)
	{
		["app.name"] = "RipPatch",
		["nav.browse"] = "Assets",
		["nav.tree"] = "Files",
		["nav.export"] = "Export",
		["nav.settings"] = "Settings",
		["nav.log"] = "Log",
		["nav.about"] = "About",
		["nav.import"] = "Import",
		["nav.reset"] = "Reset",
		["nav.needsImport"] = "Import game files first",
		["common.save"] = "Save settings",
		["common.refresh"] = "Refresh",
		["common.cancel"] = "Cancel",
		["common.ok"] = "OK",
		["common.browse"] = "Browse…",
		["common.loadMore"] = "Load more",
		["common.noChange"] = "Nothing changed.",
		["common.saved"] = "Settings saved",
		["common.ready"] = "Ready",
		["common.importing"] = "Importing…",
		["common.exporting"] = "Exporting…",
		["common.failed"] = "Failed",
		["common.loading"] = "Loading…",
		["common.empty"] = "No visual preview for this asset.",
		["common.notImage"] = "Image could not be decoded.",
		["common.readFailed"] = "Load failed",
		["common.yes"] = "Yes",
		["common.no"] = "No",

		["welcome.title1"] = "Turn game assets",
		["welcome.title2"] = "back into an editable project",
		["welcome.lead"] = "Turn Unity game assets into a project you can open right away. Fixes shaders, sprite meshes and outlines, alpha textures and legacy fonts, and fills in missing package dependencies.",
		["welcome.pickFolder"] = "Choose game folder",
		["welcome.pickFile"] = "Choose a file",
		["welcome.fact.assets"] = "Assets",
		["welcome.fact.collections"] = "Collections",
		["welcome.fact.scenes"] = "Scenes",
		["welcome.fact.failed"] = "Failed files",

		["browse.search"] = "Search name, class, path…",
		["browse.col.name"] = "Name",
		["browse.col.class"] = "Type",
		["browse.col.collection"] = "Collection",
		["browse.col.size"] = "Size",
		["browse.col.dimensions"] = "Dimensions",
		["browse.empty"] = "No files imported yet.",
		["browse.noMatch"] = "No matching assets.",
		["browse.detailPlaceholder"] = "Select a row to see details",
		["browse.selectFromEmpty"] = "Choose game folder",
		["browse.allClasses"] = "All",
		["browse.importHint"] = "Import files to filter by type.",
		["browse.counting"] = "Counting…",
		["panel.classes"] = "Asset types",
		["panel.import"] = "Import game",
		["panel.tree"] = "Files & collections",
		["panel.export"] = "Export",
		["panel.settings"] = "About settings",
		["panel.log"] = "Log sources",
		["panel.treeHint"] = "Expand bundles and collections; click a collection to jump to its assets.",
		["panel.exportHint"] = "Export writes every asset as a Unity project and applies all registered patches.",
		["panel.settingsHint"] = "Changes are written to the settings file immediately; settings lock once files are loaded.",
		["panel.logHint"] = "Diagnostics from import, processing, export and patches.",

		["side.assets"] = "Assets",
		["side.bundles"] = "Bundles",
		["side.collections"] = "Collection files",
		["side.failedFiles"] = "Failed files",
		["side.targetVersion"] = "Unity version",
		["side.outputDir"] = "Output folder",
		["side.settingsFile"] = "Settings file",
		["side.loaded"] = "Imported",
		["side.settingsLocked"] = "Locked · reset first",
		["side.settingsEditable"] = "Editable",
		["side.currentExportOptions"] = "Active export options",
		["side.logSource"] = "Source",
		["side.logSourceGeneral"] = "General",
		["side.entriesBuffered"] = "Entries buffered",
		["side.webview"] = "Renderer",
		["side.matched"] = "Matching",
		["side.sortBy"] = "Sort",
		["side.importNote"] = "A whole game folder, or a single .assets / .bundle / .apk / .xapk file.",
		["side.reimportHint"] = "Re-importing",
		["side.replaceWarning"] = "Assets are already imported. Importing again clears the current index, so finish exporting first.",

		["reset.title"] = "Reset and release assets",
		["reset.confirm"] = "This detaches the imported game files, clears the asset index and forgets the export target. Settings become editable again. Continue?",
		["reset.done"] = "Reset complete",

		["detail.tab.preview"] = "Preview",
		["detail.tab.info"] = "Properties",
		["detail.tab.text"] = "Text",
		["detail.tab.json"] = "JSON",
		["detail.tab.yaml"] = "YAML",
            ["detail.tab.fields"] = "Fields",
            ["detail.fieldsUnavailable"] = "This asset has no decodable script fields.",
		["detail.tab.tree"] = "Hierarchy",
		["detail.treeUnavailable"] = "This asset has no component hierarchy (only GameObjects and components do).",
		["detail.fieldsFilter"] = "Filter by field name or value…",
		["detail.fieldsNoMatch"] = "No matching fields.",
		["detail.treeJump"] = "Click to open this asset",
		["export.health"] = "Check project",
		["health.title"] = "Project health",
		["health.close"] = "Collapse",
		["health.running"] = "Checking…",
		["health.scanned"] = "Scanned {count} assets",
		["health.scripts"] = "scripts {resolved}/{total} resolved",
            ["detail.fieldsCount"] = "{count} fields · {type}",
            ["detail.fieldRefHint"] = "references pathId {id}",
		["detail.downloadGlb"] = "Download GLB model",
		["detail.downloadFont"] = "Download font file",
		["detail.pngPreview"] = "PNG preview",
		["theme.switch"] = "Switch theme",
		["theme.mode.system"] = "Follow system",
		["theme.mode.dark"] = "Dark",
		["theme.mode.light"] = "Light",
		["export.onlyTitle"] = "Export filter",
		["export.onlyHint"] = "Leave empty to export everything. Click types below to add; separate with commas, * works. Dependencies are included.",
		["export.onlyPlaceholder"] = "e.g. Sprite,Texture2D or Sprite*",
		["export.onlyClear"] = "Clear",
		["export.onlyStrict"] = "Keep only matched types, without dependencies (references break; good for a quick look)",
		["browse.viewList"] = "List view",
		["browse.viewGrid"] = "Grid view (thumbnails)",
		["batch.selected"] = "{count} selected",
		["batch.export"] = "Export selected",
		["batch.clear"] = "Clear selection",
		["batch.done"] = "Exported {ok} file(s) → {path}",
		["batch.donePartial"] = "{ok} succeeded, {failed} failed (failed items stay selected for retry)",
		["detail.modelUnavailable"] = "Cannot preview this model",
		["detail.modelHint"] = "Drag to rotate, scroll to zoom",
		["context.exportOne"] = "Export this file",
		["context.exportOneHint"] = "Images as PNG, models as GLB, audio as-is",
		["context.pickOutput"] = "Choose export folder",
		["context.typeOutput"] = "Enter the full export folder path:",
		["context.exporting"] = "Exporting {name}…",
		["context.exported"] = "Exported → {path}",
		["context.exportFailed"] = "Export failed",
		["detail.prop.className"] = "Class",
		["detail.prop.collection"] = "Collection",
		["detail.prop.collectionPath"] = "Collection path",
		["detail.prop.originalPath"] = "Original path",
		["detail.prop.originalName"] = "Original name",
		["detail.prop.extension"] = "Extension",
		["detail.prop.mainAsset"] = "Main asset",
		["detail.prop.assetBundle"] = "AssetBundle",
		["detail.prop.size"] = "Dimensions",

		["export.title"] = "Export Unity project",
		["export.lead"] = "Write the imported assets as a project folder Unity can open directly.",
		["export.pathPlaceholder"] = "Output directory, e.g. D:\\Exports\\MyGame",
		["export.pickDir"] = "Choose folder…",
		["export.subfolder"] = "Create a timestamped subfolder",
		["export.start"] = "Start export",
		["export.openOutput"] = "Open output folder",
		["export.preparing"] = "Preparing…",
		["export.needLoad"] = "Import game files first.",
		["export.needPath"] = "Choose an output directory first.",
		["export.done"] = "Export complete",
		["export.failed"] = "Export failed",
		["export.completed"] = "Done: ",
		["import.done"] = "Import complete",
		["import.failed"] = "Import failed",

		["settings.locked"] = "Settings are locked after importing. Reset first to change them.",
		["settings.group.import"] = "Import",
		["settings.group.processing"] = "Processing",
		["settings.group.export"] = "Export",
		["settings.group.experimental"] = "Experimental",

		["setting.Import.ScriptContentLevel"] = "Script content level",
		["setting.Import.StreamingAssetsMode"] = "StreamingAssets mode",
		["setting.Import.DefaultVersion"] = "Default Unity version",
		["setting.Import.TargetVersion"] = "Target Unity version",
		["setting.Processing.EnablePrefabOutlining"] = "Prefab outlining",
		["setting.Processing.EnableStaticMeshSeparation"] = "Static mesh separation",
		["setting.Processing.EnableAssetDeduplication"] = "Asset deduplication",
		["setting.Processing.RemoveNullableAttributes"] = "Remove nullable attributes",
		["setting.Processing.PublicizeAssemblies"] = "Publicize assemblies",
		["setting.Processing.BundledAssetsExportMode"] = "Bundled assets export",
		["setting.Export.AudioExportFormat"] = "Audio format",
		["setting.Export.ImageExportFormat"] = "Image format",
		["setting.Export.LightmapTextureExportFormat"] = "Lightmap format",
		["setting.Export.ScriptExportMode"] = "Script export mode",
		["setting.Export.ScriptLanguageVersion"] = "C# language version",
		["setting.Export.ScriptTypesFullyQualified"] = "Fully qualified type names",
		["setting.Export.ShaderExportMode"] = "Shader export mode",
		["setting.Export.SpriteExportMode"] = "Sprite export mode",
		["setting.Export.TextExportMode"] = "Text export mode",
		["setting.Export.TerrainExportMode"] = "Terrain export mode",
		["setting.Export.ExportUnreadableAssets"] = "Export unreadable assets",
		["setting.Export.PreferOriginalTextureExtension"] = "Prefer original texture extension",
		["setting.Export.SaveSettingsToDisk"] = "Save settings to disk",

		["setting.Import.DefaultVersion.desc"] = "Unity version used when the version is missing from game files.",
		["setting.Import.TargetVersion.desc"] = "Target Unity version to convert all assets to. Experimental.",
		["setting.Processing.EnablePrefabOutlining.desc"] = "Expand prefab hierarchies into separate assets. Easier to read, more files.",
		["setting.Processing.EnableStaticMeshSeparation.desc"] = "Split combined static meshes back into their originals.",
		["setting.Processing.EnableAssetDeduplication.desc"] = "Export byte-identical assets only once and rewrite the rest as references to that copy (GUID and fileID stay consistent, so no Missing references). Applies to pure-data types such as textures, meshes, audio, shaders and materials, and only when each asset owns its own export collection. Experimental.",
		["setting.Processing.RemoveNullableAttributes.desc"] = "Strip nullable reference annotations when exporting scripts.",
		["setting.Processing.PublicizeAssemblies.desc"] = "Turn internal members of assemblies into public.",
		["setting.Export.ScriptTypesFullyQualified.desc"] = "Use fully qualified type names in decompiled scripts.",
		["setting.Export.ExportUnreadableAssets.desc"] = "Also export assets that cannot be fully parsed (may produce incomplete files).",
		["setting.Export.PreferOriginalTextureExtension.desc"] = "Use the texture's original extension (e.g. .png) when available instead of the selected format.",
		["setting.Export.SaveSettingsToDisk.desc"] = "Write the current settings to AssetRipper.Settings.json next to the executable.",

		["opt.ShaderExportMode.Dummy"] = "Dummy Shader",
		["opt.ShaderExportMode.Yaml"] = "Yaml Asset",
		["opt.ShaderExportMode.Decompile"] = "Decompilation",
		["opt.SpriteExportMode.Yaml"] = "Yaml",
		["opt.SpriteExportMode.Native"] = "Unity",
		["opt.SpriteExportMode.Texture2D"] = "Texture",
		["opt.AudioExportFormat.Yaml"] = "Yaml",
		["opt.AudioExportFormat.Native"] = "Raw",
		["opt.AudioExportFormat.PreferWav"] = "Convert to WAV",
		["opt.AudioExportFormat.Default"] = "Default",
		["opt.TextExportMode.Bytes"] = "Bytes",
		["opt.TextExportMode.Txt"] = "Plain Text",
		["opt.TextExportMode.Parse"] = "Parse",
		["opt.ScriptExportMode.Decompiled"] = "Decompilation",
		["opt.ScriptExportMode.Hybrid"] = "Hybrid",
		["opt.ScriptExportMode.DllExportWithRenaming"] = "Dll Export With Renaming",
		["opt.ScriptExportMode.DllExportWithoutRenaming"] = "Dll Export Without Renaming",
		["opt.ScriptContentLevel.Level0"] = "Level 0",
		["opt.ScriptContentLevel.Level1"] = "Level 1",
		["opt.ScriptContentLevel.Level2"] = "Level 2",
		["opt.ScriptContentLevel.Level3"] = "Level 3",
		["opt.BundledAssetsExportMode.GroupByAssetType"] = "Group By Asset Type",
		["opt.BundledAssetsExportMode.GroupByBundleName"] = "Group By Bundle Name",
		["opt.BundledAssetsExportMode.DirectExport"] = "Direct Export",
		["opt.StreamingAssetsMode.Ignore"] = "Ignore",
		["opt.StreamingAssetsMode.Extract"] = "Extract",

		["desc.ShaderExportMode.Dummy"] = "Export the shader as a dummy shader. It preserves data like properties and fallback, but uses general, opaque shader code.",
		["desc.ShaderExportMode.Yaml"] = "Export the shader as a yaml asset. Experimental and only usable for viewing in the editor. The editor can randomly corrupt these files.",
		["desc.ShaderExportMode.Decompile"] = "Export as decompiled ShaderLab. This build fully decompiles via ShaderRipper (upstream removed the feature).",
		["desc.SpriteExportMode.Yaml"] = "Export as yaml assets viewable in the editor. The only mode that precisely recovers all sprite metadata. Sprite-atlas sprites are split into standalone textures by RipPatch, so they never end up as invisible .asset files.",
		["desc.SpriteExportMode.Native"] = "Export in Unity's native sprite format (mesh and outline written into the .meta). Not viewable outside Unity.",
		["desc.SpriteExportMode.Texture2D"] = "Export as an image of the sprite sheet. Viewable outside Unity, but slower to export.",
		["desc.AudioExportFormat.Default"] = "Export as the content type embedded inside the FSB. Most audio is WAV, some OGG.",
		["desc.AudioExportFormat.Yaml"] = "Export as a yaml asset and resS file. A safe option and the backup when things go wrong.",
		["desc.AudioExportFormat.Native"] = "Raw FSB audio. Cannot be imported into Unity, so only for advanced users.",
		["desc.AudioExportFormat.PreferWav"] = "Convert all audio files to WAV. Not recommended for Unity import — recompression may lose quality.",
		["desc.TextExportMode.Bytes"] = "Export the raw data of the text asset as a .bytes file.",
		["desc.TextExportMode.Txt"] = "Export as a plain text file (.txt).",
		["desc.TextExportMode.Parse"] = "Export as plain text but guess the correct extension (e.g. .json).",
		["desc.ScriptExportMode.Decompiled"] = "Use the ILSpy decompiler to generate C# scripts. Reliable but time-consuming, with many compile errors.",
		["desc.ScriptExportMode.Hybrid"] = "Special assemblies like Assembly-CSharp are decompiled; others are exported as compiled DLLs.",
		["desc.ScriptExportMode.DllExportWithRenaming"] = "Not implemented yet.",
		["desc.ScriptExportMode.DllExportWithoutRenaming"] = "Assemblies are exported as compiled DLLs. Unity will likely overwrite special assemblies like Assembly-CSharp.",
		["desc.ScriptContentLevel.Level0"] = "Scripts are not exported.",
		["desc.ScriptContentLevel.Level1"] = "Method bodies are stripped from the decompiled export.",
		["desc.ScriptContentLevel.Level2"] = "Default. Full methods for Mono games, dummy methods for IL2Cpp games.",
		["desc.ScriptContentLevel.Level3"] = "IL2Cpp methods are safely recovered where possible.",
		["desc.BundledAssetsExportMode.GroupByAssetType"] = "Bundled assets are treated the same as assets from other files.",
		["desc.BundledAssetsExportMode.GroupByBundleName"] = "Bundled assets are grouped by their asset bundle name.",
		["desc.BundledAssetsExportMode.DirectExport"] = "Bundled assets are exported without grouping.",
		["desc.StreamingAssetsMode.Ignore"] = "Skip the StreamingAssets directory. Some games fail to export, but it is faster and smaller.",
		["desc.StreamingAssetsMode.Extract"] = "Extract the StreamingAssets directory as-is.",
		["desc.Export.ImageExportFormat"] = "This affects all exported images.",
		["desc.Export.LightmapTextureExportFormat"] = "This affects all exported lightmap textures.",
		["desc.Export.ScriptLanguageVersion"] = "The C# language version used when decompiling scripts.",

		["log.filter"] = "Filter log…",
		["log.autoscroll"] = "Auto-scroll",
		["log.clear"] = "Clear view",
		["log.empty"] = "No log yet. Import or export to see live output.",

		["dialog.pickGameFolder"] = "Choose game folder",
		["dialog.pickGameFile"] = "Choose game file",
		["dialog.pickOutput"] = "Choose output folder",
		["dialog.allFiles"] = "All files (*.*)",
		["dialog.pathPlaceholder"] = "Enter a path",
		["dialog.pathRequired"] = "Path cannot be empty.",
	};
}