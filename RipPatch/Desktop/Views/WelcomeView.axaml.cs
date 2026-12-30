using System.Globalization;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using RipPatch.Api;

namespace RipPatch.Desktop.Views;

public partial class WelcomeView : UserControl
{
	private readonly MainWindow _owner;
	private bool _busy;
	private DateTimeOffset? _startedAt;

	public WelcomeView(MainWindow owner)
	{
		InitializeComponent();
		_owner = owner;
		ApplyUiText();
		PickFolderButton.Click += async (_, _) => await PickAndLoadAsync(folder: true);
		PickFileButton.Click += async (_, _) => await PickAndLoadAsync(folder: false);
		PickDummyButton.Click += async (_, _) => await PickDummyAsync();
		LoadButton.Click += async (_, _) => await StartLoadAsync();
		ResetButton.Click += async (_, _) => await ResetAsync();
	}

	/// <summary>Refresh static labels after the backend language changes.</summary>
	public void ApplyUiText()
	{
		EyebrowText.Text = UiTextState.T("desktop.welcome.eyebrow", "RipPatch · 本地资源工作台");
		Title1Text.Text = UiTextState.T("desktop.welcome.title1", "拆开游戏包");
		Title2Text.Text = UiTextState.T("desktop.welcome.title2", "把素材带回工程");
		LeadText.Text = UiTextState.T("desktop.welcome.lead", LeadText.Text ?? "");
		PathLabelText.Text = UiTextState.T("desktop.welcome.pathLabel", "游戏来源");
		PathBox.PlaceholderText = UiTextState.T("desktop.welcome.pathPlaceholder", "可直接粘贴路径，每行一条；支持游戏目录、APK 或 Unity 数据文件");
		PathHintText.Text = UiTextState.T("desktop.welcome.pathHint", "选择目录或文件后会立即开始读取；也可以先粘贴多条路径，再点「开始读取」。");
		PickFolderButton.Content = UiTextState.T("desktop.welcome.pickFolder", "浏览游戏文件夹");
		PickFileButton.Content = UiTextState.T("desktop.welcome.pickFile", "添加游戏文件");
		LoadButton.Content = UiTextState.T("desktop.welcome.loadButton", "开始读取");
		ResetButton.Content = UiTextState.T("desktop.welcome.resetButton", "重置");
		DummyLabelText.Text = UiTextState.T("desktop.welcome.dummyLabel", "脚本符号文件夹（可选）");
		DummyBox.PlaceholderText = UiTextState.T("desktop.welcome.dummyPlaceholder", "Il2CppDumper 生成的 dummy DLL 所在文件夹");
		DummyHintText.Text = UiTextState.T("desktop.welcome.dummyHint", DummyHintText.Text ?? "");
		PickDummyButton.Content = UiTextState.T("desktop.welcome.pickDummy", "浏览文件夹");
		FactAssetsLabel.Text = UiTextState.T("desktop.welcome.fact.assets", "资源数");
		FactCollectionsLabel.Text = UiTextState.T("desktop.welcome.fact.collections", "集合数");
		FactScenesLabel.Text = UiTextState.T("desktop.welcome.fact.scenes", "场景数");
		FactFailedLabel.Text = UiTextState.T("desktop.welcome.fact.failed", "读取失败");
		FactsTitleText.Text = UiTextState.T("desktop.welcome.factsTitle", "本次数据");
		StatsText.Text = UiTextState.T("desktop.welcome.statsIdle", "还没有载入资源，先选择一个游戏目录或文件开始吧。");
		WorkflowTitleText.Text = UiTextState.T("desktop.welcome.workflow.title", "三步整理");
		WorkflowImportTitle.Text = UiTextState.T("desktop.welcome.workflow.importTitle", "打开来源");
		WorkflowImportHint.Text = UiTextState.T("desktop.welcome.workflow.importHint", "选择游戏目录、APK、压缩包或单个数据文件");
		WorkflowInspectTitle.Text = UiTextState.T("desktop.welcome.workflow.inspectTitle", "挑选内容");
		WorkflowInspectHint.Text = UiTextState.T("desktop.welcome.workflow.inspectHint", "按类型、来源或关键字查找，支持全文搜索和即时预览");
		WorkflowExportTitle.Text = UiTextState.T("desktop.welcome.workflow.exportTitle", "保存结果");
		WorkflowExportHint.Text = UiTextState.T("desktop.welcome.workflow.exportHint", "导出可编辑的 Unity 工程，或直接可用的原始文件");
		WorkflowLocalText.Text = UiTextState.T("desktop.welcome.workflow.local", "处理全程只在本机进行，文件不会上传");
		ProgressTitleText.Text = UiTextState.T("desktop.welcome.progressTitle", "正在读取资源");
		if (!_busy)
		{
			_ = RefreshStatsAsync();
		}
	}

	public async Task ActivateAsync()
	{
		if (string.IsNullOrWhiteSpace(PathBox.Text))
		{
			PathBox.Text = _owner.Prefs.LastInputPath;
		}
		if (string.IsNullOrWhiteSpace(DummyBox.Text))
		{
			DummyBox.Text = _owner.Prefs.DummyDir;
		}
		await RefreshStatsAsync();
		try
		{
			OperationDto? op = await DesktopServices.Api.GetOperationAsync();
			if (op is { Kind: "load", State: "running" })
			{
				_busy = true;
				SetBusy(true);
				ImportProgressCard.IsVisible = true;
				ApplyOperation(op);
			}
		}
		catch (Exception)
		{
			// Chrome polling reports backend errors.
		}
	}

	public async Task PollAsync()
	{
		if (!_busy)
		{
			return;
		}
		try
		{
			OperationDto? op = await DesktopServices.Api.GetOperationAsync();
			if (op is null || op.Kind != "load")
			{
				return;
			}
			ApplyOperation(op);
			if (op.State == "running")
			{
				return;
			}
			_busy = false;
			SetBusy(false);
			ImportProgressCard.IsVisible = false;
			if (op.State == "done")
			{
				StatusText.Text = UiTextState.T("import.done", "导入完成");
				_owner.InvalidateData();
				await RefreshStatsAsync();
				await _owner.RefreshChromeAsync();
				_owner.Notify(UiTextState.T("import.done", "导入完成"));
				await _owner.ShowAsync("browse");
			}
			else
			{
				string error = op.Error ?? op.Message ?? "未知错误";
				StatusText.Text = "导入失败：" + error;
				_owner.Notify("导入失败：" + error, error: true);
				await RefreshStatsAsync();
				await _owner.RefreshChromeAsync();
			}
		}
		catch (Exception ex)
		{
			StatusText.Text = "读取进度失败：" + ex.Message;
		}
	}

	private void ApplyOperation(OperationDto op)
	{
		double percent = Math.Clamp(op.Percent, 0, 100);
		Progress.Value = percent;
		PercentText.Text = $"{Math.Round(percent):0}%";
		ProgressTitleText.Text = op.State == "running" ? UiTextState.T("desktop.welcome.progressTitle", "正在读取资源") : (op.State == "done" ? UiTextState.T("import.done", "导入完成") : "导入失败");
		string stage = op.Stage ?? "";
		StageText.Text = stage.Length > 0
			? UiTextState.T("import.stage." + stage, stage)
			: (op.Message ?? (op.State == "running" ? "正在导入…" : op.State == "done" ? "导入完成" : "导入失败"));
		DetailText.IsVisible = !string.IsNullOrWhiteSpace(op.Message) && stage != "starting" && op.State == "running";
		DetailText.Text = op.Message ?? "";
		if (DateTimeOffset.TryParse(op.StartedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset started))
		{
			_startedAt = started;
		}
		if (op.State == "running" && _startedAt is { } first)
		{
			TimeSpan elapsed = DateTimeOffset.UtcNow - first;
			if (elapsed < TimeSpan.Zero)
			{
				elapsed = TimeSpan.Zero;
			}
			string timing = "已用 " + FormatDuration(elapsed);
			if (percent >= 3 && percent < 100)
			{
				double seconds = elapsed.TotalSeconds * (100 - percent) / percent;
				timing += " · 预计剩余 " + FormatDuration(TimeSpan.FromSeconds(seconds));
			}
			TimeText.Text = timing;
		}
		else
		{
			TimeText.Text = "";
		}
	}

	private async Task PickAndLoadAsync(bool folder)
	{
		if (_busy)
		{
			return;
		}
		try
		{
			IStorageProvider storage = TopLevel.GetTopLevel(this)!.StorageProvider;
			List<string> paths = new();
			if (folder)
			{
				IReadOnlyList<IStorageFolder> picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
				{
					Title = "选择游戏数据文件夹",
					AllowMultiple = true,
				});
				foreach (IStorageFolder item in picked)
				{
					string? path = item.TryGetLocalPath();
					if (!string.IsNullOrWhiteSpace(path))
					{
						paths.Add(path);
					}
				}
			}
			else
			{
				IReadOnlyList<IStorageFile> picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
				{
					Title = "选择游戏数据文件",
					AllowMultiple = true,
					FileTypeFilter = new[]
					{
						new FilePickerFileType("Unity / 游戏数据") { Patterns = new[] { "*.apk", "*.zip", "*.unity3d", "*.assets", "*.bundle", "*.ab", "*.*" } },
						FilePickerFileTypes.All,
					},
				});
				foreach (IStorageFile item in picked)
				{
					string? path = item.TryGetLocalPath();
					if (!string.IsNullOrWhiteSpace(path))
					{
						paths.Add(path);
					}
				}
			}
			if (paths.Count == 0)
			{
				return;
			}
			PathBox.Text = string.Join(Environment.NewLine, paths);
			await StartLoadAsync(paths);
		}
		catch (Exception ex)
		{
			StatusText.Text = "无法打开选择窗口：" + ex.Message;
		}
	}

	private async Task PickDummyAsync()
	{
		try
		{
			IReadOnlyList<IStorageFolder> picked = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
			{
				Title = "选择 dummy DLL 目录",
				AllowMultiple = false,
			});
			string? path = picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
			if (!string.IsNullOrWhiteSpace(path))
			{
				DummyBox.Text = path;
				_owner.Prefs.DummyDir = path;
				PreferencesStore.Save();
			}
		}
		catch (Exception ex)
		{
			StatusText.Text = "无法打开选择窗口：" + ex.Message;
		}
	}

	private async Task StartLoadAsync(IReadOnlyList<string>? explicitPaths = null)
	{
		if (_busy)
		{
			return;
		}
		List<string> paths = explicitPaths is { Count: > 0 }
			? explicitPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
			: ParsePaths(PathBox.Text);
		if (paths.Count == 0)
		{
			StatusText.Text = "请先选择或填写游戏资源路径。";
			return;
		}
		string dummyDir = DummyBox.Text?.Trim() ?? "";
		_busy = true;
		SetBusy(true);
		_startedAt = DateTimeOffset.UtcNow;
		ImportProgressCard.IsVisible = true;
		Progress.Value = 0;
		PercentText.Text = "0%";
		TimeText.Text = "";
		DetailText.IsVisible = false;
		StageText.Text = UiTextState.T("import.stage.starting", "正在准备…");
		StatusText.Text = UiTextState.T("import.stage.starting", "正在准备…");
		Preferences p = _owner.Prefs;
		p.LastInputPath = string.Join(Environment.NewLine, paths);
		p.DummyDir = dummyDir;
		PreferencesStore.Save();
		try
		{
			OperationDto op = await DesktopServices.Api.StartLoadAsync(paths, dummyDir);
			ApplyOperation(op);
		}
		catch (Exception ex)
		{
			_busy = false;
			SetBusy(false);
			ImportProgressCard.IsVisible = false;
			StatusText.Text = "无法开始导入：" + ex.Message;
		}
	}

	private static List<string> ParsePaths(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return new List<string>();
		}
		List<string> result = new();
		foreach (string line in text.Replace(";", "\n").Split('\n'))
		{
			string path = line.Trim().Trim('"');
			if (path.Length > 0 && !result.Contains(path, StringComparer.OrdinalIgnoreCase))
			{
				result.Add(path);
			}
		}
		return result;
	}

	private static string FormatDuration(TimeSpan elapsed)
	{
		if (elapsed.TotalSeconds < 10)
		{
			return Math.Max(0, Math.Ceiling(elapsed.TotalSeconds)) + "s";
		}
		if (elapsed.TotalMinutes < 1)
		{
			return Math.Floor(elapsed.TotalSeconds) + "s";
		}
		return $"{(int)elapsed.TotalMinutes}m {elapsed.Seconds:00}s";
	}

	public async Task ResetAsync()
	{
		if (_busy)
		{
			return;
		}
		bool confirmed = await DesktopDialogs.ConfirmAsync(
			_owner,
			UiTextState.T("reset.title", "重置并释放资源"),
			UiTextState.T("reset.confirm", "这会断开当前导入的游戏文件、清空资源索引并删除导出记录。设置项会重新变为可编辑。确定继续吗？"));
		if (!confirmed)
		{
			return;
		}
		try
		{
			SetBusy(true);
			await DesktopServices.Api.ResetAsync();
			_owner.InvalidateData();
			Progress.Value = 0;
			ImportProgressCard.IsVisible = false;
			StatusText.Text = UiTextState.T("reset.done", "已重置");
			_owner.Notify(UiTextState.T("reset.done", "已重置"));
			await RefreshStatsAsync();
			await _owner.RefreshChromeAsync();
			await _owner.ShowAsync("welcome");
		}
		catch (Exception ex)
		{
			StatusText.Text = "重置失败：" + ex.Message;
		}
		finally
		{
			SetBusy(false);
		}
	}

	private async Task RefreshStatsAsync()
	{
		try
		{
			StatusDto status = await DesktopServices.Api.GetStatusAsync();
			if (!status.Loaded)
			{
				StatsText.Text = UiTextState.T("desktop.welcome.statsIdle", "还没有载入资源，先选择一个游戏目录或文件开始吧。");
				FactAssets.Text = FactCollections.Text = FactScenes.Text = FactFailed.Text = "—";
				return;
			}
			StatsDto stats = await DesktopServices.Api.GetStatsAsync();
			StatusText.Text = UiTextState.T("desktop.welcome.statusReady", "资源已就绪");
			StatsText.Text = UiTextState.F(
				"desktop.welcome.statsLoaded",
				"Unity {unity} · {assets} 项资源 · {collections} 个集合 · {scenes} 个场景",
				("unity", status.UnityVersion ?? "未知版本"),
				("assets", stats.Assets.ToString("N0")),
				("collections", stats.Collections.ToString("N0")),
				("scenes", stats.Scenes.ToString("N0")));
			if (stats.FailedFiles > 0)
			{
				StatsText.Text += UiTextState.F(
					"desktop.welcome.statsFailed",
					" · {failed} 个文件读取失败",
					("failed", stats.FailedFiles.ToString("N0")));
			}
			FactAssets.Text = stats.Assets.ToString("N0");
			FactCollections.Text = stats.Collections.ToString("N0");
			FactScenes.Text = stats.Scenes.ToString("N0");
			FactFailed.Text = stats.FailedFiles.ToString("N0");
		}
		catch (Exception ex)
		{
			StatsText.Text = "读取状态失败：" + ex.Message;
		}
	}

	private void SetBusy(bool busy)
	{
		LoadButton.IsEnabled = !busy;
		ResetButton.IsEnabled = !busy;
		PickFolderButton.IsEnabled = !busy;
		PickFileButton.IsEnabled = !busy;
		PickDummyButton.IsEnabled = !busy;
		PathBox.IsEnabled = !busy;
		DummyBox.IsEnabled = !busy;
	}
}
