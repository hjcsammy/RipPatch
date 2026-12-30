using System.Text.RegularExpressions;

namespace RipPatch.Desktop;

internal static partial class DesktopLocalizer
{
	private static readonly (Regex Chinese, Regex English, string ChineseTemplate, string EnglishTemplate)[] DynamicPatterns =
	{
		(new(@"^文本 / 数据$"), new(@"^Text / data$"), "文本 / 数据", "Text / data"),
		(new(@"^文本 / 数据 · 原文$"), new(@"^Text / data · (Original text|Source)$"), "文本 / 数据 · 原文", "Text / data · Original text"),
		(new(@"^文本 / 数据 · JSON$"), new(@"^Text / data · JSON$"), "文本 / 数据 · JSON", "Text / data · JSON"),
		(new(@"^文本 / 数据 · YAML$"), new(@"^Text / data · YAML$"), "文本 / 数据 · YAML", "Text / data · YAML"),
		(new(@"^文本 / 数据 · 脚本字段$"), new(@"^Text / data · Script fields$"), "文本 / 数据 · 脚本字段", "Text / data · Script fields"),
		(new(@"^文本 / 数据 · 组件树$"), new(@"^Text / data · Component tree$"), "文本 / 数据 · 组件树", "Text / data · Component tree"),
		(new(@"^文本 / 数据 · 反向引用$"), new(@"^Text / data · Referrers$"), "文本 / 数据 · 反向引用", "Text / data · Referrers"),
		(new(@"^● 已加载(?<suffix> · Unity .+)?$"), new(@"^● Loaded(?<suffix> · Unity .+)?$"), "● 已加载{suffix}", "● Loaded{suffix}"),
		(new(@"^已加载资源 · 后端运行于 (?<address>.+)$"), new(@"^Assets loaded · Backend at (?<address>.+)$"), "已加载资源 · 后端运行于 {address}", "Assets loaded · Backend at {address}"),
		(new(@"^就绪 · 后端运行于 (?<address>.+)$"), new(@"^Ready · Backend at (?<address>.+)$"), "就绪 · 后端运行于 {address}", "Ready · Backend at {address}"),
		(new(@"^共 (?<total>[\d,]+) 条 · 已加载 (?<loaded>[\d,]+) 条$"), new(@"^(?<total>[\d,]+) total · (?<loaded>[\d,]+) loaded$"), "共 {total} 条 · 已加载 {loaded} 条", "{total} total · {loaded} loaded"),
		(new(@"^已显示 (?<shown>[\d,]+) / (?<total>[\d,]+) 条$"), new(@"^Showing (?<shown>[\d,]+) / (?<total>[\d,]+)$"), "已显示 {shown} / {total} 条", "Showing {shown} / {total}"),
		(new(@"^已显示全部 (?<total>[\d,]+) 条$"), new(@"^All (?<total>[\d,]+) shown$"), "已显示全部 {total} 条", "All {total} shown"),
		(new(@"^已选 (?<count>[\d,]+) 个(?<rest>.*)$"), new(@"^(?<count>[\d,]+) selected(?<rest>.*)$"), "已选 {count} 个{rest}", "{count} selected{rest}"),
		(new(@"^顶层 (?<count>[\d,]+) 项$"), new(@"^(?<count>[\d,]+) top-level items$"), "顶层 {count} 项", "{count} top-level items"),
		(new(@"^(?<filtered>[\d,]+) / (?<total>[\d,]+) 条记录 · 每 0\.9 秒自动刷新$"), new(@"^(?<filtered>[\d,]+) / (?<total>[\d,]+) records · refreshes every 0\.9 s$"), "{filtered} / {total} 条记录 · 每 0.9 秒自动刷新", "{filtered} / {total} records · refreshes every 0.9 s"),
		(new(@"^Unity (?<version>.+?) · (?<assets>[\d,]+) 个资源 · (?<collections>[\d,]+) 个集合 · (?<scenes>[\d,]+) 个场景(?<failed> · [\d,]+ 个文件读取失败)?$"), new(@"^Unity (?<version>.+?) · (?<assets>[\d,]+) assets · (?<collections>[\d,]+) collections · (?<scenes>[\d,]+) scenes(?<failed> · [\d,]+ failed files)?$"), "Unity {version} · {assets} 个资源 · {collections} 个集合 · {scenes} 个场景{failed}", "Unity {version} · {assets} assets · {collections} collections · {scenes} scenes{failed}"),
		(new(@"^已是最新版本（(?<version>.+?)）。$"), new(@"^Up to date \((?<version>.+?)\)\.$"), "已是最新版本（{version}）。", "Up to date ({version})."),
		(new(@"^发现新版本 (?<latest>.+?)（当前 (?<current>.+?)）。$"), new(@"^New version (?<latest>.+?) available \(current (?<current>.+?)\)\.$"), "发现新版本 {latest}（当前 {current}）。", "New version {latest} available (current {current})."),
		(new(@"^(?<width>\d+) × (?<height>\d+) 像素 · (?<size>.+)$"), new(@"^(?<width>\d+) × (?<height>\d+) px · (?<size>.+)$"), "{width} × {height} 像素 · {size}", "{width} × {height} px · {size}"),
		(new(@"^(?<vertex>[\d,]+) 个顶点 · (?<triangles>[\d,]+) 个三角形 · (?<size>.+)$"), new(@"^(?<vertex>[\d,]+) vertices · (?<triangles>[\d,]+) triangles · (?<size>.+)$"), "{vertex} 个顶点 · {triangles} 个三角形 · {size}", "{vertex} vertices · {triangles} triangles · {size}"),
		(new(@"^(?<name>.+?) · (?<lines>[\d,]+) 行 · (?<hits>[\d,]+) 处命中$"), new(@"^(?<name>.+?) · (?<lines>[\d,]+) lines · (?<hits>[\d,]+) matches$"), "{name} · {lines} 行 · {hits} 处命中", "{name} · {lines} lines · {hits} matches"),
		(new(@"^扫描 (?<scanned>[\d,]+) 个文本资源 · 命中 (?<matched>[\d,]+) 个资源 · 共 (?<total>[\d,]+) 处$"), new(@"^Scanned (?<scanned>[\d,]+) text assets · (?<matched>[\d,]+) matched · (?<total>[\d,]+) matches total$"), "扫描 {scanned} 个文本资源 · 命中 {matched} 个资源 · 共 {total} 处", "Scanned {scanned} text assets · {matched} matched · {total} matches total"),
		(new(@"^（结果已截断，还有 (?<skipped>[\d,]+) 个资源未扫描）$"), new(@"^\(Results truncated; (?<skipped>[\d,]+) assets were not scanned\)$"), "（结果已截断，还有 {skipped} 个资源未扫描）", "(Results truncated; {skipped} assets were not scanned)"),
		(new(@"^(?<prefix>LibVLC .+? · )正在播放$"), new(@"^(?<prefix>LibVLC .+? · )Now playing$"), "{prefix}正在播放", "{prefix}Now playing"),
		(new(@"^正在导出 (?<index>\d+)/(?<count>\d+) · 成功 (?<ok>\d+) · 失败 (?<failed>\d+)(?<eta>.*)$"), new(@"^Exporting (?<index>\d+)/(?<count>\d+) · (?<ok>\d+) succeeded · (?<failed>\d+) failed(?<eta>.*)$"), "正在导出 {index}/{count} · 成功 {ok} · 失败 {failed}{eta}", "Exporting {index}/{count} · {ok} succeeded · {failed} failed{eta}"),
		(new(@"^扫描 (?<count>[\d,]+) 个资源(?<sampled>（抽样，非全量）)?$"), new(@"^Scanned (?<count>[\d,]+) assets(?<sampled> \(sampled, not full\))?$"), "扫描 {count} 个资源{sampled}", "Scanned {count} assets{sampled}"),
		(new(@"^脚本 (?<resolved>\d+)/(?<total>\d+) 可解析$"), new(@"^scripts (?<resolved>\d+)/(?<total>\d+) resolved$"), "脚本 {resolved}/{total} 可解析", "scripts {resolved}/{total} resolved"),
		(new(@"^材质 (?<total>\d+) 个（(?<missing>\d+) 个缺 Shader）$"), new(@"^materials (?<total>\d+) \((?<missing>\d+) missing shader\)$"), "材质 {total} 个（{missing} 个缺 Shader）", "materials {total} ({missing} missing shader)"),
		(new(@"^材质用到的 Shader (?<degraded>\d+)/(?<total>\d+) 降级$"), new(@"^shaders used by materials: (?<degraded>\d+)/(?<total>\d+) degraded$"), "材质用到的 Shader {degraded}/{total} 降级", "shaders used by materials: {degraded}/{total} degraded"),
		(new(@"^Prefab (?<count>[\d,]+) 个$"), new(@"^prefabs (?<count>[\d,]+)$"), "Prefab {count} 个", "prefabs {count}"),
		(new(@"^断引用 (?<count>[\d,]+) 个$"), new(@"^broken references (?<count>[\d,]+)$"), "断引用 {count} 个", "broken references {count}"),
	};

	private static bool TryTranslateDynamic(string text, string language, out string translated)
	{
		bool english = language.StartsWith("en", StringComparison.OrdinalIgnoreCase);
		foreach ((Regex chinese, Regex target, string chineseTemplate, string englishTemplate) in DynamicPatterns)
		{
			Match match = (english ? target : chinese).Match(text);
			// Labels can still be in the source language while switching from Chinese to English,
			// and vice versa when switching back. Accept either spelling of a template.
			if (!match.Success)
			{
				match = (english ? chinese : target).Match(text);
			}
			if (!match.Success)
			{
				continue;
			}
			string template = english ? englishTemplate : chineseTemplate;
			translated = Regex.Replace(template, @"\{(?<name>\w+)\}", m => match.Groups[m.Groups["name"].Value].Value);
			return true;
		}
		translated = text;
		return false;
	}

	private static string TranslateFragments(string text, string language)
	{
		if (language.StartsWith("en", StringComparison.OrdinalIgnoreCase))
		{
			text = text.Replace(" · 预计 ", " · est. ", StringComparison.Ordinal)
				.Replace(" · 剩余约 ", " · about ", StringComparison.Ordinal)
				.Replace(" · 预计剩余 ", " · remaining ", StringComparison.Ordinal)
				.Replace(" · 正在初始化 OpenGL…", " · Initializing OpenGL…", StringComparison.Ordinal)
				.Replace("（Debug）", " (Debug)", StringComparison.Ordinal);
			text = Regex.Replace(text, @"(?<minutes>\d+) 分 (?<seconds>\d+) 秒", m => $"{m.Groups["minutes"].Value}m {m.Groups["seconds"].Value}s");
			text = Regex.Replace(text, @"(?<seconds>\d+(?:\.\d+)?) 秒", m => $"{m.Groups["seconds"].Value}s");
		}
		else if (language.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
		{
			text = text.Replace(" · est. ", " · 预计 ", StringComparison.Ordinal)
				.Replace(" · about ", " · 剩余约 ", StringComparison.Ordinal)
				.Replace(" · remaining ", " · 预计剩余 ", StringComparison.Ordinal)
				.Replace(" · Initializing OpenGL…", " · 正在初始化 OpenGL…", StringComparison.Ordinal)
				.Replace(" (Debug)", "（Debug）", StringComparison.Ordinal);
		}
		return text;
	}
}
