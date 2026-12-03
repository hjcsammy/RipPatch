using System.Text.Json;
using NUnit.Framework;

namespace RipPatch.Tests;

/// <summary>
/// 界面文案文件的检查。
///
/// 文案已经从代码挪进 <c>RipPatch/Localizations/*.json</c>，这些检查不再靠人肉对齐：
/// <list type="bullet">
/// <item>每个文件都能按「字符串 → 字符串」解析；</item>
/// <item>除英文外，没有任何语言缺 key（缺了界面上那一条会退回英文）；</item>
/// <item>占位符集合与英文一致——<c>{count}</c> 写成 <c>{cout}</c> 时，前端替换不出数字，
/// 这种错肉眼扫译文几乎发现不了。</item>
/// </list>
///
/// <para>用例直接读源码目录里的文件，不依赖先跑一次构建把文件拷到输出目录。</para>
/// </summary>
public class LocalizationTests
{
	private const string Fallback = "en";

	/// <summary>从测试程序集所在目录往上找仓库里的 <c>RipPatch/Localizations</c>。</summary>
	private static string LocaleDirectory()
	{
		DirectoryInfo? current = new(AppContext.BaseDirectory);
		while (current is not null)
		{
			string candidate = Path.Combine(current.FullName, "RipPatch", "Localizations");
			if (Directory.Exists(candidate))
			{
				return candidate;
			}
			current = current.Parent;
		}
		throw new DirectoryNotFoundException("RipPatch/Localizations not found above the test output directory.");
	}

	private static Dictionary<string, Dictionary<string, string>> LoadAll()
	{
		Dictionary<string, Dictionary<string, string>> result = new(StringComparer.OrdinalIgnoreCase);
		foreach (string file in Directory.EnumerateFiles(LocaleDirectory(), "*.json"))
		{
			using FileStream stream = File.OpenRead(file);
			Dictionary<string, string>? table = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
			Assert.That(table, Is.Not.Null, $"{Path.GetFileName(file)} is not a string->string JSON object");
			result[Path.GetFileNameWithoutExtension(file)] = table!;
		}
		return result;
	}

	private static HashSet<string> Keys(Dictionary<string, string> table) =>
		table.Keys.Where(static key => !key.StartsWith('@')).ToHashSet(StringComparer.Ordinal);

	private static HashSet<string> Placeholders(string text)
	{
		HashSet<string> names = new(StringComparer.Ordinal);
		int index = 0;
		while ((index = text.IndexOf('{', index)) >= 0)
		{
			int close = text.IndexOf('}', index + 1);
			if (close < 0)
			{
				break;
			}
			string name = text.Substring(index + 1, close - index - 1);
			if (name.Length > 0 && name.All(char.IsLetterOrDigit))
			{
				names.Add(name);
			}
			index = close + 1;
		}
		return names;
	}

	[Test]
	public void Every_language_has_the_same_keys()
	{
		Dictionary<string, Dictionary<string, string>> all = LoadAll();
		Assert.That(all.ContainsKey(Fallback), Is.True, $"missing fallback language file {Fallback}.json");
		HashSet<string> expected = Keys(all[Fallback]);

		foreach ((string code, Dictionary<string, string> table) in all)
		{
			if (string.Equals(code, Fallback, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			HashSet<string> actual = Keys(table);
			string[] missing = expected.Except(actual).OrderBy(static key => key, StringComparer.Ordinal).ToArray();
			string[] extra = actual.Except(expected).OrderBy(static key => key, StringComparer.Ordinal).ToArray();
			Assert.That(missing, Is.Empty, $"{code}.json is missing keys: {string.Join(", ", missing)}");
			Assert.That(extra, Is.Empty, $"{code}.json has keys absent from {Fallback}.json: {string.Join(", ", extra)}");
		}
	}

	[Test]
	public void Placeholders_match_the_fallback_language()
	{
		Dictionary<string, Dictionary<string, string>> all = LoadAll();
		Dictionary<string, string> pivot = all[Fallback];

		foreach ((string code, Dictionary<string, string> table) in all)
		{
			if (string.Equals(code, Fallback, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			foreach ((string key, string value) in table)
			{
				if (!pivot.TryGetValue(key, out string? reference))
				{
					continue;
				}
				// 只比较「出现过哪些占位符」，不比较顺序：语序不同是正常的翻译。
				HashSet<string> expected = Placeholders(reference);
				HashSet<string> actual = Placeholders(value);
				Assert.That(actual.SetEquals(expected), Is.True,
					$"{code}.json: placeholder mismatch in '{key}' (expected: {string.Join(",", expected.OrderBy(static p => p))}; actual: {string.Join(",", actual.OrderBy(static p => p))})");
			}
		}
	}

	[Test]
	public void Every_language_declares_a_display_name()
	{
		// 语言切换器直接显示 @name / @short，缺了就只能露语言代码。
		foreach ((string code, Dictionary<string, string> table) in LoadAll())
		{
			Assert.That(table.GetValueOrDefault("@name"), Is.Not.Null.And.Not.Empty, $"{code}.json has no @name");
			Assert.That(table.GetValueOrDefault("@short"), Is.Not.Null.And.Not.Empty, $"{code}.json has no @short");
		}
	}
}
