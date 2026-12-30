using RipPatch.Api;

namespace RipPatch.Desktop;

/// <summary>Shared copy fetched from the backend /api/text endpoint.</summary>
internal static class UiTextState
{
	public static UiTextDto? Current { get; private set; }

	public static async Task ReloadAsync()
	{
		Current = await DesktopServices.Api.GetUiTextAsync();
	}

	public static async Task ReloadLanguagesAsync()
	{
		Current = await DesktopServices.Api.GetUiTextAsync();
	}

	public static async Task ChangeLanguageAsync(string? code)
	{
		Current = await DesktopServices.Api.SetLanguageAsync(code);
	}

	public static string T(string key, string fallback)
		=> Current is not null && Current.Strings.TryGetValue(key, out string? value) && !string.IsNullOrEmpty(value)
			? value
			: fallback;

	public static string F(string key, string fallback, params (string Name, object? Value)[] args)
	{
		string text = T(key, fallback);
		foreach ((string name, object? value) in args)
		{
			text = text.Replace("{" + name + "}", value?.ToString() ?? "", StringComparison.Ordinal);
		}
		return text;
	}
}

/// <summary>Applies user appearance preferences to the Avalonia application.</summary>
internal static class AppearanceSettings
{
	public static void ApplyTheme(Preferences p)
	{
		if (Avalonia.Application.Current is not { } app)
		{
			return;
		}
		app.RequestedThemeVariant = p.Theme switch
		{
			"light" => Avalonia.Styling.ThemeVariant.Light,
			"dark" => Avalonia.Styling.ThemeVariant.Dark,
			_ => Avalonia.Styling.ThemeVariant.Default,
		};
	}

	public static double FontSize(Preferences p) => p.FontSize switch
	{
		"large" => 16,
		"xlarge" => 18,
		_ => 14,
	};

	public static double DensityRowPadding(Preferences p) => p.Density switch
	{
		"compact" => 4,
		"comfortable" => 10,
		_ => 7,
	};

	public static bool MotionEnabled(Preferences p) => p.Motion != "off";
}
