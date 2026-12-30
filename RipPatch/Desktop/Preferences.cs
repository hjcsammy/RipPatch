using System.Text.Json;

namespace RipPatch.Desktop;

/// <summary>Desktop-only preferences that used to live in browser localStorage.</summary>
internal sealed class Preferences
{
	public string Theme { get; set; } = "system";
	public string Motion { get; set; } = "auto";
	public string Density { get; set; } = "standard";
	public string FontSize { get; set; } = "standard";
	public string ViewMode { get; set; } = "list";
	public string GridSize { get; set; } = "m";
	public string BatchFolder { get; set; } = "";
	public bool BatchOpenAfter { get; set; } = true;
	public bool BatchSubfolder { get; set; }
	public double PerItemMs { get; set; }
	public string DummyDir { get; set; } = "";
	public string LastInputPath { get; set; } = "";
	public string ExportMode { get; set; } = "project";
	public double DetailWidth { get; set; } = 440;
	public bool AutoCheck { get; set; } = true;
	public string LastOutputPath { get; set; } = "";
	public string Language { get; set; } = "";
}

internal static class PreferencesStore
{
	private static readonly string DirectoryPath = Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RipPatch");
	private static readonly string FilePath = Path.Combine(DirectoryPath, "desktop-preferences.json");
	private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

	public static Preferences Current { get; private set; } = Load();

	private static Preferences Load()
	{
		try
		{
			if (File.Exists(FilePath))
			{
				return JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FilePath), Options) ?? new Preferences();
			}
		}
		catch (Exception)
		{
			// Corrupt preferences should never prevent the application from starting.
		}
		return new Preferences();
	}

	public static void Save()
	{
		try
		{
			Directory.CreateDirectory(DirectoryPath);
			File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, Options));
		}
		catch (Exception ex)
		{
			Console.WriteLine("[desktop] failed to save preferences: " + ex.Message);
		}
	}
}
