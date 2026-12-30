using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.LogicalTree;

namespace RipPatch.Desktop;

/// <summary>
/// Applies the localization dictionary to the static literals created in XAML and code.
/// Most desktop labels predate the shared UiTextState helpers, so translating them from
/// their source text keeps language switches working without a second set of bindings.
/// </summary>
internal static partial class DesktopLocalizer
{
	private static Dictionary<string, Dictionary<string, string>>? _vocabulary;
	private static Dictionary<string, string>? _valueToKey;

	[GeneratedRegex(@"^(?<prefix>[^\p{L}\p{N}]+)(?<body>.+)$")]
	private static partial Regex IconPrefix();

	private static void EnsureLoaded()
	{
		if (_vocabulary is not null)
		{
			return;
		}

		Dictionary<string, Dictionary<string, string>> vocabulary = new(StringComparer.OrdinalIgnoreCase);
		string directory = Path.Combine(AppContext.BaseDirectory, "Localizations");
		if (Directory.Exists(directory))
		{
			foreach (string file in Directory.EnumerateFiles(directory, "*.json"))
			{
				try
				{
					using FileStream stream = File.OpenRead(file);
					Dictionary<string, string>? entries =
						JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
					if (entries is not null)
					{
						vocabulary[Path.GetFileNameWithoutExtension(file)] = entries;
					}
				}
				catch (IOException)
				{
				}
				catch (JsonException)
				{
				}
			}
		}

		Dictionary<string, string> valueToKey = new(StringComparer.Ordinal);
		foreach ((string _, Dictionary<string, string> entries) in vocabulary)
		{
			foreach ((string key, string value) in entries)
			{
				if (!key.StartsWith('@') && !string.IsNullOrWhiteSpace(value))
				{
					valueToKey.TryAdd(value, key);
				}
			}
		}

		_vocabulary = vocabulary;
		_valueToKey = valueToKey;
	}

	private static string Translate(string text)
	{
		if (string.IsNullOrWhiteSpace(text) || UiTextState.Current is not { } current)
		{
			return text;
		}

		EnsureLoaded();
		if (_vocabulary is null || _valueToKey is null
			|| !_vocabulary.TryGetValue(current.Language, out Dictionary<string, string>? target))
		{
			return text;
		}

		if (TryTranslateExact(text, target, out string translated))
		{
			return translated;
		}

		if (TryTranslateSupplemental(text, current.Language, out translated))
		{
			return TranslateFragments(translated, current.Language);
		}

		if (TryTranslateDynamic(text, current.Language, out translated))
		{
			return TranslateFragments(translated, current.Language);
		}

		Match prefix = IconPrefix().Match(text);
		if (prefix.Success)
		{
			string bodyText = prefix.Groups["body"].Value;
			if (TryTranslateExact(bodyText, target, out string body)
				|| TryTranslateSupplemental(bodyText, current.Language, out body)
				|| TryTranslateDynamic(bodyText, current.Language, out body))
			{
				return prefix.Groups["prefix"].Value + TranslateFragments(body, current.Language);
			}
		}

		// Dynamic labels such as the footer are assembled from translated fragments.
		string fragments = TranslateFragments(text, current.Language);
		if (fragments != text)
		{
			return fragments;
		}

		// Composite labels (health checks, summaries) are translated a line at a time.
		if (text.Contains('\n'))
		{
			string[] lines = text.Split('\n');
			bool changed = false;
			for (int i = 0; i < lines.Length; i++)
			{
				string line = Translate(lines[i]);
				if (line != lines[i])
				{
					lines[i] = line;
					changed = true;
				}
			}
			if (changed)
			{
				return string.Join('\n', lines);
			}
		}

		return text;
	}

	private static bool TryTranslateExact(string text, Dictionary<string, string> target, out string translated)
	{
		translated = text;
		if (_valueToKey is null || !_valueToKey.TryGetValue(text, out string? key))
		{
			return false;
		}
		if (!target.TryGetValue(key, out string? value) || string.IsNullOrWhiteSpace(value))
		{
			return false;
		}
		translated = value;
		return true;
	}

	private static bool TryTranslateSupplemental(string text, string language, out string translated)
	{
		if (language.StartsWith("en", StringComparison.OrdinalIgnoreCase)
			&& EnglishOverrides.TryGetValue(text, out string? english))
		{
			translated = english;
			return true;
		}
		if (language.StartsWith("en", StringComparison.OrdinalIgnoreCase))
		{
			// A few dictionary entries are intentionally open-ended prefixes
			// (for example "Elapsed " or "Settings: ").
			string? bestKey = null;
			string? bestValue = null;
			foreach ((string key, string value) in EnglishOverrides)
			{
				if (key.Length > (bestKey?.Length ?? 0) && text.StartsWith(key, StringComparison.Ordinal))
				{
					bestKey = key;
					bestValue = value;
				}
			}
			if (bestKey is not null)
			{
				translated = bestValue + Translate(text[bestKey.Length..]);
				return true;
			}
		}
		if (language.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
			&& ChineseOverrides.TryGetValue(text, out string? chinese))
		{
			translated = chinese;
			return true;
		}
		translated = text;
		return false;
	}

	public static string TranslateText(string text) => Translate(text);

	/// <summary>Translates literal labels of a view (and its logical descendants).</summary>
	public static void Localize(ILogical root)
	{
		foreach (ILogical item in root.GetLogicalDescendants().Prepend(root))
		{
			switch (item)
			{
				case TextBlock { Text: { Length: > 0 } text } block:
					block.Text = Translate(text);
					break;
				case Window { Title.Length: > 0 } window:
					window.Title = Translate(window.Title);
					break;
				case TextBox { PlaceholderText: { Length: > 0 } placeholder } box:
					box.PlaceholderText = Translate(placeholder);
					break;
				case ComboBox { PlaceholderText: { Length: > 0 } placeholder } combo:
					combo.PlaceholderText = Translate(placeholder);
					break;
				case ContentControl { Content: string content } contentControl:
					contentControl.Content = Translate(content);
					break;
			}
		}
	}
}
