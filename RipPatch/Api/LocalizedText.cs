using System.Globalization;
using System.Text.Json;
using AssetRipper.Import.Logging;

namespace RipPatch.Api;

/// <summary>
/// 界面文案的加载与查找。
///
/// <para><b>文案存在哪。</b>每种语言一个 JSON 文件，放在
/// <c>RipPatch/Localizations/&lt;语言代码&gt;.json</c>（构建时复制到 exe 旁边）。
/// 文件名去掉扩展名就是 IANA 语言代码，<c>_</c> 与 <c>-</c> 视为等价，
/// 加一种语言只需往目录里放一个文件，不用改代码。</para>
///
/// <para><b>为什么不用 AssetRipper 的 Localization。</b>那套是源生成器从
/// <c>Localizations/*.json</c> 生成的编译期常量，拿不到「某个枚举值对应哪段说明」
/// 这样的结构化查询，也没法把文案随 API 一起发给前端；而且改文案要重新编译。
/// 这里在运行时读文件并缓存，改完文案重启 exe 即可生效。</para>
///
/// <para><b>找不到文件时。</b>回退到英文表，再回退到 key 本身，界面不会因为
/// 少一个翻译文件而白屏。</para>
/// </summary>
internal static class LocalizedText
{
	/// <summary>加载不到时用的保底语言。</summary>
	internal const string FallbackLanguage = "en";

	/// <summary>语言文件的扩展名；目录里其它的文件一律忽略。</summary>
	private const string FileExtension = ".json";

	/// <summary>文案表缓存：语言代码 -> (文案, 指令键)。</summary>
	private static readonly Dictionary<string, Entry> Tables = new(StringComparer.OrdinalIgnoreCase);

	private static readonly object LoadLock = new();

	public static string CurrentLanguage { get; private set; } = DetectSystemLanguage();

	public static void SetLanguage(string? code)
	{
		CurrentLanguage = Normalize(code);
	}

	/// <summary>
	/// 语言选项：<c>Code</c> 等于语言文件名，<c>Name</c> 是完整显示名（tooltip 用），
	/// <c>Short</c> 是切换按钮上的短名。两个名字都可以在语言文件里声明：
	/// <c>"@name": "简体中文"</c>、<c>"@short": "中文"</c>，不写就按语言代码生成。
	/// </summary>
	public static IReadOnlyList<(string Code, string Name, string Short)> Languages { get; } = BuildLanguageList();

	/// <summary>当前语言的完整文案表，随 /api/text 一次性发给前端。</summary>
	public static Dictionary<string, string> Export() => new(EntryOf(CurrentLanguage).Strings, StringComparer.Ordinal);

	/// <summary>
	/// 把语言代码归一到「目录里真实存在的那份文案」。
	///
	/// <para><b>为什么用前缀而不是固定两种。</b>各平台标签写法不统一：
	/// .NET 给 <c>zh-Hans-CN</c>、浏览器给 <c>zh-CN</c>、环境变量常见 <c>zh_CN</c>。
	/// 这里统一做小写化 + 下划线转连字符，先找完全匹配，再按前缀把
	/// <c>zh-CN</c>/<c>zh-SG</c> 归到 <c>zh-Hans</c>、<c>zh-TW</c>/<c>zh-HK</c> 归到
	/// <c>zh-Hant</c>（有繁体文案时），最后回退英文。以后补了别的语言文件，
	/// 用户系统里的长标签也能自动对上，不用再来改这里。</para>
	/// </summary>
	public static string Normalize(string? code)
	{
		string tag = code?.Trim().Replace('_', '-').ToLowerInvariant() ?? string.Empty;
		if (tag.Length == 0)
		{
			return FallbackLanguage;
		}

		if (ExistingCode(tag) is { } exact)
		{
			return exact;
		}

		// 前缀判断要带分隔符：避免 zh 之后直接跟字母的伪标签（例如 "zhxx"）被误判。
		int dash = tag.IndexOf('-');
		string primary = dash < 0 ? tag : tag[..dash];
		if (primary == "zh")
		{
			bool traditional = tag.Contains("hant", StringComparison.Ordinal)
				|| tag.StartsWith("zh-tw", StringComparison.Ordinal)
				|| tag.StartsWith("zh-hk", StringComparison.Ordinal)
				|| tag.StartsWith("zh-mo", StringComparison.Ordinal);
			// 没有繁体文案时，把繁体用户放到简体界面比塞进英文界面更可用。
			if (traditional && ExistingCode("zh-hant") is { } traditionalCode)
			{
				return traditionalCode;
			}
			if (ExistingCode("zh-hans") is { } simplifiedCode)
			{
				return simplifiedCode;
			}
		}

		if (ExistingCode(primary) is { } languageOnly)
		{
			return languageOnly;
		}

		// 找不到这个语言的文案文件就回退英文，不猜。
		return FallbackLanguage;
	}

	/// <summary>取文案。当前语言缺这个 key 时回退英文，再回退 key 本身。</summary>
	public static string Get(string key)
	{
		Dictionary<string, string> table = EntryOf(CurrentLanguage).Strings;
		if (table.TryGetValue(key, out string? value))
		{
			return value;
		}
		Dictionary<string, string> fallback = EntryOf(FallbackLanguage).Strings;
		if (!ReferenceEquals(fallback, table) && fallback.TryGetValue(key, out string? fallbackValue))
		{
			return fallbackValue;
		}
		return key;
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
			return FallbackLanguage;
		}
	}

	/// <summary>
	/// 每种语言的显示名：语言文件里可以写 <c>"@name": "简体中文"</c>（完整名）
	/// 和 <c>"@short": "中文"</c>（按钮上的短名）；不写就按语言代码生成。
	/// </summary>
	private static IReadOnlyList<(string Code, string Name, string Short)> BuildLanguageList()
	{
		List<(string, string, string)> list = new();
		foreach (string code in LoadedCodes())
		{
			Dictionary<string, string> directives = EntryOf(code).Directives;
			string? declaredName = directives.GetValueOrDefault("@name");
			string name = string.IsNullOrEmpty(declaredName) ? DisplayName(code) : declaredName;
			string? shortName = directives.GetValueOrDefault("@short");
			list.Add((code, name, string.IsNullOrEmpty(shortName) ? code : shortName));
		}
		return list;
	}

	/// <summary>
	/// 语言文件所在的目录：随程序分发的 <c>Localizations\</c>。
	///
	/// <para><b>为什么开发期也读输出目录。</b>文案是运行时读的，改 JSON 后重启 exe
	/// 就能看到，不需要「刷新界面即可见」的体验，所以不必像 wwwroot 那样回指源码目录。
	/// 发布包有两种布局（同 <see cref="WebUi.WebHost"/>）：文件平铺在 exe 旁边，
	/// 或 exe 单独在外、其余运行文件在 <c>bin\</c> 下。</para>
	/// </summary>
	private static string ResolveLocalizationDirectory()
	{
		string local = Path.Combine(AppContext.BaseDirectory, "Localizations");
		if (Directory.Exists(local))
		{
			return local;
		}
		return Path.Combine(AppContext.BaseDirectory, "bin", "Localizations");
	}

	/// <summary>
	/// 目录里实际存在的语言代码，英文在前、其余按字母序。
	///
	/// <para>每次都重新扫目录而不是在静态构造里缓存：这样「多拷一个 json 进来」
	/// 之后即使不重启也能被新的语言列表看到，代价只是几个文件名的列举。</para>
	/// </summary>
	private static List<string> LoadedCodes()
	{
		string directory = ResolveLocalizationDirectory();
		List<string> codes = new();
		if (Directory.Exists(directory))
		{
			foreach (string file in Directory.EnumerateFiles(directory, "*" + FileExtension))
			{
				string code = Path.GetFileNameWithoutExtension(file);
				if (code.Length > 0)
				{
					codes.Add(code);
				}
			}
		}
		codes.Sort(StringComparer.OrdinalIgnoreCase);
		// 英文是回退语言，固定排第一个：切换器从它出发能轮遍所有语言。
		codes.RemoveAll(static code => string.Equals(code, FallbackLanguage, StringComparison.OrdinalIgnoreCase));
		codes.Insert(0, FallbackLanguage);
		// 去重：zh-Hans.json 与 zh_hans.json 不该算两种语言。
		List<string> unique = new();
		foreach (string code in codes)
		{
			if (!unique.Exists(existing => string.Equals(existing, code, StringComparison.OrdinalIgnoreCase)))
			{
				unique.Add(code);
			}
		}
		return unique;
	}

	/// <summary>把标签归一到一个「目录里真实存在的文件名」；不存在返回 null。</summary>
	private static string? ExistingCode(string tag)
	{
		foreach (string code in LoadedCodes())
		{
			if (string.Equals(code, tag, StringComparison.OrdinalIgnoreCase))
			{
				return code;
			}
		}
		return null;
	}

	/// <summary>取某语言的表；没缓存就加载并缓存。</summary>
	private static Entry EntryOf(string code)
	{
		lock (LoadLock)
		{
			if (!Tables.TryGetValue(code, out Entry? entry))
			{
				entry = Load(code);
				Tables[code] = entry;
			}
			return entry;
		}
	}

	private static Entry Load(string code)
	{
		Dictionary<string, string> strings = new(StringComparer.Ordinal);
		Dictionary<string, string> directives = new(StringComparer.Ordinal);
		string path = Path.Combine(ResolveLocalizationDirectory(), code + FileExtension);
		if (!File.Exists(path))
		{
			return new Entry(strings, directives);
		}
		try
		{
			using FileStream stream = File.OpenRead(path);
			Dictionary<string, string>? parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
			if (parsed is not null)
			{
				foreach (KeyValuePair<string, string> pair in parsed)
				{
					if (pair.Value is null)
					{
						continue;
					}
					// "@name" 之类的指令键是给程序看的，不进界面文案表。
					if (pair.Key.StartsWith('@'))
					{
						directives[pair.Key] = pair.Value;
					}
					else
					{
						strings[pair.Key] = pair.Value;
					}
				}
			}
		}
		catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
		{
			// 用户手改文案改坏了不该让界面起不来：记一条日志，其余照常回退英文。
			// 注意：文案是静态状态，这里绝不能调用 LocalizedText 自身（例如 Logger 的中文提示），
			// 否则静态初始化时会重入，绕到 Logger 还没准备好的路径上。
			Logger.Warning(LogCategory.General, $"Failed to load localization '{code}': {ex.Message}");
		}
		return new Entry(strings, directives);
	}

	/// <summary>语言代码的显示名，例如 zh-Hant -> 繁體中文。</summary>
	private static string DisplayName(string code)
	{
		try
		{
			return new CultureInfo(code).NativeName;
		}
		catch (CultureNotFoundException)
		{
			return code;
		}
	}

	/// <summary>一份语言文件的解析结果：文案 + 给程序用的指令键。</summary>
	private sealed record Entry(Dictionary<string, string> Strings, Dictionary<string, string> Directives);
}
