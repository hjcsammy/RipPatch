using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using RipPatch.Api;
using RipPatch.Desktop;

namespace RipPatch.Desktop.Views;

public partial class SettingsView : UserControl
{
	private readonly MainWindow _owner;
	private readonly List<(SettingDto Item, Control Control, Func<string?> GetValue)> _controls = new();
	private SettingsDto? _settings;
	private bool _loadingAppearance;

	public SettingsView(MainWindow owner)
	{
		InitializeComponent();
		_owner = owner;
		ReloadButton.Click += async (_, _) => await RefreshAsync(clearStatus: true);
		SaveButton.Click += async (_, _) => await SaveAsync();
		SetupAppearance();
	}

	private void SetupAppearance()
	{
		_loadingAppearance = true;
		MotionCombo.ItemsSource = new[] { "跟随系统", "始终播放", "关闭" };
		DensityCombo.ItemsSource = new[] { "紧凑", "标准", "舒适" };
		FontSizeCombo.ItemsSource = new[] { "标准", "大", "特大" };
		Preferences p = _owner.Prefs;
		MotionCombo.SelectedIndex = p.Motion switch { "full" => 1, "off" => 2, _ => 0 };
		DensityCombo.SelectedIndex = p.Density switch { "compact" => 0, "comfortable" => 2, _ => 1 };
		FontSizeCombo.SelectedIndex = p.FontSize switch { "large" => 1, "xlarge" => 2, _ => 0 };
		_loadingAppearance = false;

		MotionCombo.SelectionChanged += (_, _) => OnAppearanceChanged();
		DensityCombo.SelectionChanged += (_, _) => OnAppearanceChanged();
		FontSizeCombo.SelectionChanged += (_, _) => OnAppearanceChanged();
	}

	public void ApplyAppearanceLanguage()
	{
		_loadingAppearance = true;
		int motion = MotionCombo.SelectedIndex;
		int density = DensityCombo.SelectedIndex;
		int fontSize = FontSizeCombo.SelectedIndex;
		MotionCombo.ItemsSource = new[]
		{
			UiTextState.T("motion.auto", "跟随系统"),
			UiTextState.T("motion.full", "始终播放"),
			UiTextState.T("motion.off", "关闭"),
		};
		DensityCombo.ItemsSource = new[]
		{
			UiTextState.T("density.compact", "紧凑"),
			UiTextState.T("density.standard", "标准"),
			UiTextState.T("density.comfortable", "舒适"),
		};
		FontSizeCombo.ItemsSource = new[]
		{
			UiTextState.T("fontSize.standard", "标准"),
			UiTextState.T("fontSize.large", "大"),
			UiTextState.T("fontSize.xlarge", "特大"),
		};
		MotionCombo.SelectedIndex = motion;
		DensityCombo.SelectedIndex = density;
		FontSizeCombo.SelectedIndex = fontSize;
		_loadingAppearance = false;
	}

	private void OnAppearanceChanged()
	{
		if (_loadingAppearance || _owner.Prefs is not { } p)
		{
			return;
		}
		p.Motion = MotionCombo.SelectedIndex switch { 1 => "full", 2 => "off", _ => "auto" };
		p.Density = DensityCombo.SelectedIndex switch { 0 => "compact", 2 => "comfortable", _ => "standard" };
		p.FontSize = FontSizeCombo.SelectedIndex switch { 1 => "large", 2 => "xlarge", _ => "standard" };
		PreferencesStore.Save();
		_owner.ApplyAppearance();
		_owner.Notify("外观已更新");
	}

	public async Task ActivateAsync()
	{
		await RefreshAsync(clearStatus: true);
	}

	private async Task RefreshAsync(bool clearStatus)
	{
		try
		{
			_settings = await DesktopServices.Api.GetSettingsAsync();
			Build();
			if (clearStatus)
			{
				StatusText.Text = "";
			}
		}
		catch (Exception ex)
		{
			StatusText.Text = "读取设置失败：" + ex.Message;
		}
	}

	private void Build()
	{
		GroupsHost.Children.Clear();
		_controls.Clear();
		if (_settings is null)
		{
			return;
		}
		bool readOnly = _settings.ReadOnly;
		ReadOnlyBanner.IsVisible = readOnly;
		ReadOnlyText.Text = "资源已载入，全部后端设置已锁定。请先到「导入游戏」重置，再修改设置。";
		SaveButton.IsEnabled = !readOnly;
		foreach (SettingGroupDto group in _settings.Groups)
		{
			Border card = new() { Padding = new Thickness(18) };
			card.Classes.Add("card");
			StackPanel stack = new() { Spacing = 14 };
			TextBlock title = new() { Text = GroupTitle(group.Id), FontSize = 18, FontWeight = FontWeight.SemiBold };
			stack.Children.Add(title);
			foreach (SettingDto item in group.Items)
			{
				Grid row = new() { ColumnDefinitions = new ColumnDefinitions("360,*"), ColumnSpacing = 18 };
				StackPanel labels = new() { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
				labels.Children.Add(new TextBlock { Text = item.Label, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
				if (!string.IsNullOrWhiteSpace(item.Description))
				{
					TextBlock description = new() { Text = item.Description, FontSize = 12, TextWrapping = TextWrapping.Wrap };
					description.Classes.Add("muted");
					labels.Children.Add(description);
				}
				TextBlock key = new() { Text = item.Key, FontSize = 11, Opacity = 0.7 };
				key.Classes.Add("muted");
				labels.Children.Add(key);
				row.Children.Add(labels);
				Control control = CreateControl(item);
				control.IsEnabled = !readOnly;
				control.HorizontalAlignment = HorizontalAlignment.Stretch;
				control.VerticalAlignment = VerticalAlignment.Center;
				Grid.SetColumn(control, 1);
				row.Children.Add(control);
				stack.Children.Add(row);
			}
			card.Child = stack;
			GroupsHost.Children.Add(card);
		}
	}

	private Control CreateControl(SettingDto item)
	{
		if (item.Type.Equals("bool", StringComparison.OrdinalIgnoreCase))
		{
			CheckBox box = new() { IsChecked = string.Equals(item.Value, "true", StringComparison.OrdinalIgnoreCase), Content = string.Equals(item.Value, "true", StringComparison.OrdinalIgnoreCase) ? "已启用" : "已关闭" };
			box.IsCheckedChanged += (_, _) => box.Content = box.IsChecked == true ? "已启用" : "已关闭";
			_controls.Add((item, box, () => box.IsChecked == true ? "true" : "false"));
			return box;
		}
		if (item.Type.Equals("enum", StringComparison.OrdinalIgnoreCase))
		{
			List<OptionView> options = (item.Options ?? Array.Empty<SettingOptionDto>()).Select(x => new OptionView(x)).ToList();
			ComboBox combo = new() { ItemsSource = options };
			combo.SelectedItem = options.FirstOrDefault(x => string.Equals(x.Value, item.Value, StringComparison.OrdinalIgnoreCase)) ?? options.FirstOrDefault();
			_controls.Add((item, combo, () => (combo.SelectedItem as OptionView)?.Value ?? item.Value ?? ""));
			return combo;
		}
		TextBox text = new() { Text = item.Value ?? "" };
		_controls.Add((item, text, () => text.Text ?? ""));
		return text;
	}

	private async Task SaveAsync()
	{
		if (_settings?.ReadOnly == true)
		{
			return;
		}
		SaveButton.IsEnabled = false;
		StatusText.Text = "正在保存…";
		try
		{
			Dictionary<string, string?> values = new();
			foreach ((SettingDto item, Control _, Func<string?> get) in _controls)
			{
				string? value = get();
				if (!string.Equals(value, item.Value, StringComparison.Ordinal))
				{
					values[item.Key] = value;
				}
			}
			if (values.Count == 0)
			{
				SaveButton.IsEnabled = true;
				StatusText.Text = "没有需要保存的更改。";
				_owner.Notify("没有需要保存的更改。");
				return;
			}
			_settings = await DesktopServices.Api.UpdateSettingsAsync(values);
			Build();
			StatusText.Text = "设置已保存。";
			await _owner.RefreshChromeAsync();
		}
		catch (Exception ex)
		{
			StatusText.Text = "保存设置失败：" + ex.Message;
			SaveButton.IsEnabled = true;
		}
	}

	private static string GroupTitle(string id) => id.ToLowerInvariant() switch
	{
		"import" => "导入",
		"export" => "导出",
		"processing" => "处理",
		"experimental" => "实验性功能",
		_ => id,
	};

	private sealed class OptionView
	{
		public OptionView(SettingOptionDto option)
		{
			Value = option.Value;
			Label = option.Label;
			Description = option.Description;
		}
		public string Value { get; }
		public string Label { get; }
		public string? Description { get; }
		public override string ToString() => string.IsNullOrWhiteSpace(Description) ? Label : $"{Label} — {Description}";
	}
}
