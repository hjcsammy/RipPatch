using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using RipPatch.Api;
using RipPatch.Desktop.Views;

namespace RipPatch.Desktop;

public partial class MainWindow : Window
{
	private readonly WelcomeView _welcome;
	private readonly BrowseView _browse;
	private readonly TreePageView _tree;
	private readonly ExportView _export;
	private readonly LogsView _logs;
	private readonly SettingsView _settings;
	private readonly AboutView _about;
	private readonly DispatcherTimer _timer;
	private readonly DispatcherTimer _updateTimer;
	private readonly DispatcherTimer _toastTimer;
	private readonly Dictionary<string, (Button Button, Control View, Func<Task> Activate)> _pages;
	private string _active = "welcome";
	private bool _polling;
	private bool _changingLanguage;
	private bool _languageReady;
	private bool _updateAvailable;
	private string _navAboutBase = "ⓘ  关于";
	private StatsDto? _statsCache;
	private bool _statusLoaded;
	private string? _statusUnityVersion;
	private string _statusVersion = "";
	private string _statusSettingsPath = "";

	public MainWindow()
	{
		InitializeComponent();
		LoadBrandAssets();
		_welcome = new WelcomeView(this);
		_browse = new BrowseView(this);
		_tree = new TreePageView(this);
		_export = new ExportView(this);
		_logs = new LogsView(this);
		_settings = new SettingsView(this);
		_about = new AboutView(this);
		_pages = new()
		{
			["welcome"] = (NavWelcome, _welcome, _welcome.ActivateAsync),
			["browse"] = (NavBrowse, _browse, _browse.ActivateAsync),
			["tree"] = (NavTree, _tree, _tree.ActivateAsync),
			["export"] = (NavExport, _export, _export.ActivateAsync),
			["logs"] = (NavLogs, _logs, _logs.ActivateAsync),
			["settings"] = (NavSettings, _settings, _settings.ActivateAsync),
			["about"] = (NavAbout, _about, _about.ActivateAsync),
		};
		foreach ((string key, (Button button, Control _, Func<Task> _)) in _pages)
		{
			string pageKey = key;
			button.Click += async (_, _) => await ShowAsync(pageKey);
		}
		SideResetButton.Click += async (_, _) => await _welcome.ResetAsync();

		BuildThemeMenu();
		LanguageCombo.SelectionChanged += OnLanguageChanged;
		NavBrowse.IsEnabled = false;
		NavTree.IsEnabled = false;
		NavExport.IsEnabled = false;

		_timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
		_timer.Tick += async (_, _) => await PollAsync();
		_toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
		_toastTimer.Tick += (_, _) =>
		{
			_toastTimer.Stop();
			ToastBorder.IsVisible = false;
		};
		_updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
		_updateTimer.Tick += async (_, _) =>
		{
			_updateTimer.Stop();
			await _about.AutoCheckAsync();
		};
		Opened += async (_, _) =>
		{
			ApplyAppearance();
			try
			{
				await UiTextState.ReloadAsync();
				if (!string.IsNullOrWhiteSpace(Prefs.Language)
					&& !string.Equals(Prefs.Language, UiTextState.Current?.Language, StringComparison.OrdinalIgnoreCase))
				{
					await UiTextState.ChangeLanguageAsync(Prefs.Language);
				}
				ApplyUiText();
				PopulateLanguages();
			}
			catch (Exception ex)
			{
				Console.WriteLine("[desktop] ui text unavailable: " + ex.Message);
			}
			string start = "welcome";
			try
			{
				StatusDto status = await DesktopServices.Api.GetStatusAsync();
				start = status.Loaded ? "browse" : "welcome";
			}
			catch (Exception)
			{
				// RefreshChromeAsync reports backend errors.
			}
			await ShowAsync(start);
			await RefreshChromeAsync();
			_timer.Start();
			if (PreferencesStore.Current.AutoCheck)
			{
				_updateTimer.Start();
			}
		};
		Closed += (_, _) =>
		{
			_timer.Stop();
			_updateTimer.Stop();
			_toastTimer.Stop();
			_browse.Shutdown();
		};
		KeyDown += OnWindowKeyDown;
	}

	private void LoadBrandAssets()
	{
		string baseDir = AppContext.BaseDirectory;
		string iconPath = Path.Combine(baseDir, "icon.ico");
		if (File.Exists(iconPath))
		{
			Icon = new WindowIcon(iconPath);
		}
		string brandPath = Path.Combine(baseDir, "brand-icon.png");
		if (File.Exists(brandPath))
		{
			BrandIcon.Source = new Bitmap(brandPath);
		}
	}

	internal Preferences Prefs => PreferencesStore.Current;

	public async Task ShowAsync(string key)
	{
		if (!_pages.TryGetValue(key, out (Button Button, Control View, Func<Task> Activate) page))
		{
			return;
		}
		if (!page.Button.IsEnabled && key != "about")
		{
			Notify(UiTextState.T("nav.needsImport", "请先导入游戏文件"));
			return;
		}
		_active = key;
		foreach ((string _, (Button button, Control _, Func<Task> _)) in _pages)
		{
			button.Classes.Remove("active");
		}
		page.Button.Classes.Add("active");
		ContentHost.Content = page.View;
		if (AppearanceSettings.MotionEnabled(Prefs))
		{
			ContentHost.Opacity = 0;
			await Task.Delay(10);
			ContentHost.Opacity = 1;
		}
		else
		{
			ContentHost.Opacity = 1;
		}
		UpdateSidePanel();
		try
		{
			await page.Activate();
		}
		catch (Exception ex)
		{
			FooterStatus.Text = "页面加载失败：" + ex.Message;
		}
		DesktopLocalizer.Localize(page.View);
	}

	public async Task ShowBrowseAsync(string search, string? className = null)
	{
		_browse.RequestSearch(search, className);
		await ShowAsync("browse");
	}

	public void Notify(string message, bool error = false)
	{
		ToastText.Text = message;
		ToastBorder.BorderBrush = Application.Current?.FindResource(error ? "RpRed" : "RpGreen") as IBrush ?? Brushes.Transparent;
		ToastBorder.IsVisible = true;
		_toastTimer.Stop();
		_toastTimer.Start();
	}

	public void SetUpdateAvailable(bool available)
	{
		_updateAvailable = available;
		NavAbout.Content = available ? _navAboutBase + "  ●" : _navAboutBase;
	}

	public async Task RefreshChromeAsync()
	{
		try
		{
			StatusDto status = await DesktopServices.Api.GetStatusAsync();
			OperationDto? op = null;
			try
			{
				op = await DesktopServices.Api.GetOperationAsync();
			}
			catch (Exception)
			{
				// Older/mocked servers may not expose operations; status still works.
			}
			bool running = op is { State: "running" };
			bool loaded = status.Loaded;
			_statusLoaded = loaded;
			_statusUnityVersion = status.UnityVersion;
			_statusVersion = status.Version;
			_statusSettingsPath = status.SettingsPath ?? "";
			if (!loaded)
			{
				_statsCache = null;
			}
			else if (_statsCache is null)
			{
				try
				{
					_statsCache = await DesktopServices.Api.GetStatsAsync();
				}
				catch (Exception)
				{
					// Side panel stats are best-effort; the main chrome still updates.
				}
			}
			NavBrowse.IsEnabled = loaded;
			NavTree.IsEnabled = loaded;
			NavExport.IsEnabled = loaded;
			SideVersion.Text = $"{status.App} v{status.Version}";
			SideHint.Text = $"Unity {status.UnityVersion ?? "—"} · Avalonia";
			string state = running
				? (op!.Kind == "export" ? "● 正在导出…" : "● 正在导入…")
				: loaded
					? $"● 已加载{(string.IsNullOrEmpty(status.UnityVersion) ? "" : " · Unity " + status.UnityVersion)}"
					: "● 尚未导入";
			HeaderStatus.Text = state;
			GlobalProgress.IsVisible = running;
			if (running)
			{
				GlobalProgress.Value = Math.Clamp(op!.Percent, 0, 100);
			}
			FooterStatus.Text = loaded
				? $"已加载资源 · 后端运行于 {DesktopServices.Address}"
				: $"就绪 · 后端运行于 {DesktopServices.Address}";
			FooterRight.Text = string.IsNullOrEmpty(status.SettingsPath) ? "" : "设置：" + status.SettingsPath;
			UpdateSidePanel();
		}
		catch (Exception ex)
		{
			HeaderStatus.Text = "● 后端未响应";
			FooterStatus.Text = "后端未响应：" + ex.Message;
		}
		DesktopLocalizer.Localize(this);
	}

	/// <summary>Drops cached catalog-dependent state after a reset or a fresh import.</summary>
	public void InvalidateData()
	{
		_statsCache = null;
		_browse.Invalidate();
	}

	private async Task PollAsync()
	{
		if (_polling)
		{
			return;
		}
		_polling = true;
		try
		{
			await RefreshChromeAsync();
			await _logs.PollAsync();
			// Long-running imports and exports finish in the backend regardless of
			// which page is visible, so completion handling must keep polling.
			await _welcome.PollAsync();
			await _export.PollAsync();
			DesktopLocalizer.Localize(this);
		}
		finally
		{
			_polling = false;
		}
	}

	private void UpdateSidePanel()
	{
		SideResetButton.Content = "↻  " + UiTextState.T("nav.reset", "重置");
		string statsLine = _statsCache is { } s
			? $"{UiTextState.T("side.assets", "资源")}: {s.Assets:N0} · {UiTextState.T("side.collections", "集合文件")}: {s.Collections:N0}\n"
				+ $"{UiTextState.T("side.bundles", "bundle 数")}: {s.Bundles:N0} · {UiTextState.T("side.failedFiles", "失败文件")}: {s.FailedFiles:N0}"
			: UiTextState.T("common.loading", "读取中…");
		switch (_active)
		{
			case "welcome":
				SidePanelTitle.Text = UiTextState.T("panel.import", "导入游戏");
				SidePanelHint.Text = UiTextState.T("side.importNote", "支持整个游戏目录，也支持单个 .assets / .bundle / .apk / .xapk 文件。");
				SidePanelFact.Text = _statusLoaded ? UiTextState.T("side.loaded", "已导入") + " · Unity " + (_statusUnityVersion ?? "—") : "";
				break;
			case "browse":
				SidePanelTitle.Text = UiTextState.T("panel.classes", "资源类型");
				SidePanelHint.Text = UiTextState.T("browse.search", "搜索名称、类名、路径…");
				SidePanelFact.Text = _statusLoaded ? statsLine : "";
				break;
			case "tree":
				SidePanelTitle.Text = UiTextState.T("panel.tree", "文件与集合");
				SidePanelHint.Text = UiTextState.T("panel.treeHint", "在右侧展开 bundle 与集合，点集合可跳转到资源列表。");
				SidePanelFact.Text = _statusLoaded ? statsLine : "";
				break;
			case "export":
				SidePanelTitle.Text = UiTextState.T("panel.export", "导出选项");
				SidePanelHint.Text = UiTextState.T("panel.exportHint", "导出会把全部资源写成 Unity 工程，并应用已注册的补丁。");
				SidePanelFact.Text = UiTextState.T("side.outputDir", "输出目录") + ": "
					+ (string.IsNullOrWhiteSpace(Prefs.LastOutputPath) ? "—" : Prefs.LastOutputPath);
				break;
			case "settings":
				SidePanelTitle.Text = UiTextState.T("panel.settings", "配置说明");
				SidePanelHint.Text = UiTextState.T("panel.settingsHint", "改动会立即写入设置文件；导入资源后设置会被锁定。");
				SidePanelFact.Text = (_statusLoaded ? UiTextState.T("side.settingsLocked", "已锁定 · 需先重置") : UiTextState.T("side.settingsEditable", "可编辑"))
					+ (string.IsNullOrEmpty(_statusSettingsPath) ? "" : "\n" + UiTextState.T("side.settingsFile", "设置文件") + ": " + _statusSettingsPath);
				break;
			case "logs":
				SidePanelTitle.Text = UiTextState.T("panel.log", "日志来源");
				SidePanelHint.Text = UiTextState.T("panel.logHint", "包含导入、处理、导出与补丁的诊断信息。");
				SidePanelFact.Text = UiTextState.T("side.logSource", "来源") + ": " + UiTextState.T("side.logSourceGeneral", "General");
				break;
			case "about":
				SidePanelTitle.Text = UiTextState.T("nav.about", "关于");
				SidePanelHint.Text = "RipPatch · Unity asset restoration workbench";
				SidePanelFact.Text = string.IsNullOrEmpty(_statusVersion) ? "" : "v" + _statusVersion + (_statusUnityVersion is { Length: > 0 } u ? " · Unity " + u : "");
				break;
		}
	}

	private void BuildThemeMenu()
	{
		MenuFlyout flyout = new();
		void Add(string label, string value)
		{
			MenuItem item = new() { Header = label };
			item.Click += (_, _) =>
			{
				Preferences p = PreferencesStore.Current;
				p.Theme = value;
				PreferencesStore.Save();
				ApplyAppearance();
				Notify($"主题：{label}");
			};
			flyout.Items.Add(item);
		}
		Add(UiTextState.T("theme.mode.system", "跟随系统"), "system");
		Add(UiTextState.T("theme.mode.dark", "深色"), "dark");
		Add(UiTextState.T("theme.mode.light", "浅色"), "light");
		ThemeButton.Flyout = flyout;
	}

	public void ApplyAppearance()
	{
		Preferences p = PreferencesStore.Current;
		AppearanceSettings.ApplyTheme(p);
		FontSize = AppearanceSettings.FontSize(p);
		Classes.Remove("DensityCompact");
		Classes.Remove("DensityComfortable");
		if (p.Density == "compact")
		{
			Classes.Add("DensityCompact");
		}
		else if (p.Density == "comfortable")
		{
			Classes.Add("DensityComfortable");
		}
		ContentHost.Transitions = AppearanceSettings.MotionEnabled(p)
			? new Transitions { new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(160) } }
			: null;
		if (!AppearanceSettings.MotionEnabled(p))
		{
			ContentHost.Opacity = 1;
		}
	}

	private void ApplyUiText()
	{
		HeaderTagline.Text = UiTextState.T("app.workbench", "资源工作台");
		SideWorkspaceTitle.Text = "工作区";
		SideConfigTitle.Text = "配置";
		NavWelcome.Content = "⌂  " + UiTextState.T("nav.import", "导入游戏");
		NavBrowse.Content = "▦  " + UiTextState.T("nav.browse", "资源浏览");
		NavTree.Content = "▤  " + UiTextState.T("nav.tree", "资源树");
		NavExport.Content = "⇩  " + UiTextState.T("nav.export", "导出工程");
		NavLogs.Content = "▤  " + UiTextState.T("nav.log", "运行日志");
		NavSettings.Content = "⚙  " + UiTextState.T("nav.settings", "导出设置");
		_navAboutBase = "ⓘ  " + UiTextState.T("nav.about", "关于");
		NavAbout.Content = _updateAvailable ? _navAboutBase + "  ●" : _navAboutBase;
		BuildThemeMenu();
		_welcome.ApplyUiText();
		_settings.ApplyAppearanceLanguage();
		_browse.ApplyLanguage();
		UpdateSidePanel();
		DesktopLocalizer.Localize(this);
		DesktopLocalizer.Localize(_welcome);
		DesktopLocalizer.Localize(_browse);
		DesktopLocalizer.Localize(_tree);
		DesktopLocalizer.Localize(_export);
		DesktopLocalizer.Localize(_logs);
		DesktopLocalizer.Localize(_settings);
		DesktopLocalizer.Localize(_about);
	}

	private void PopulateLanguages()
	{
		if (UiTextState.Current is not { } text)
		{
			return;
		}
		_languageReady = false;
		_changingLanguage = true;
		List<LanguageItem> items = text.Languages.Select(x => new LanguageItem(x)).ToList();
		LanguageCombo.ItemsSource = items;
		LanguageCombo.SelectedItem = items.FirstOrDefault(x => x.Code == text.Language) ?? items.FirstOrDefault();
		_changingLanguage = false;
		_languageReady = true;
	}

	private async void OnLanguageChanged(object? sender, SelectionChangedEventArgs e)
	{
		if (_changingLanguage || !_languageReady || LanguageCombo.SelectedItem is not LanguageItem item)
		{
			return;
		}
		if (string.Equals(UiTextState.Current?.Language, item.Code, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		_changingLanguage = true;
		try
		{
			await UiTextState.ChangeLanguageAsync(item.Code);
			Prefs.Language = item.Code;
			PreferencesStore.Save();
			ApplyUiText();
			Notify("Language: " + item.Short);
		}
		catch (Exception ex)
		{
			Notify("切换语言失败：" + ex.Message, error: true);
		}
		finally
		{
			PopulateLanguages();
		}
	}

	private async void OnWindowKeyDown(object? sender, KeyEventArgs e)
	{
		if (e.Key == Key.F1)
		{
			e.Handled = true;
			await ShowAsync("about");
			return;
		}
		if (e.Key == Key.Escape && _active == "browse")
		{
			e.Handled = _browse.HandleEscape();
			return;
		}
		if (e.Key == Key.A && e.KeyModifiers.HasFlag(KeyModifiers.Control) && _active == "browse")
		{
			if (FocusManager?.GetFocusedElement() is TextBox or ComboBox)
			{
				return;
			}
			e.Handled = true;
			_browse.SelectAllLoaded();
		}
	}

	private sealed class LanguageItem
	{
		public LanguageItem(LanguageOptionDto option)
		{
			Code = option.Code;
			Short = option.Short;
			Label = option.Name;
		}
		public string Code { get; }
		public string Short { get; }
		public string Label { get; }
		public override string ToString() => string.IsNullOrWhiteSpace(Short) ? Code : Short;
	}
}
