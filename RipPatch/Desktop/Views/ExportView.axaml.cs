using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using RipPatch.Api;

namespace RipPatch.Desktop.Views;

public partial class ExportView : UserControl
{
	private readonly MainWindow _owner;
	private bool _busy;
	private bool _presetsLoaded;
	private bool _healthBusy;
	private readonly List<(Button Button, string Token)> _chips = new();
	private readonly List<Button> _presetButtons = new();
	private string? _activePresetId;

	private static readonly (string Token, string Label)[] QuickTypes =
	{
		("Sprite", "Sprite"), ("Texture2D", "Texture2D"), ("Mesh", "Mesh"), ("Material", "Material"),
		("AnimationClip", "AnimationClip"), ("AnimatorController", "AnimatorController"), ("AudioClip", "AudioClip"),
		("Font", "Font"), ("TextAsset", "TextAsset"), ("Shader", "Shader"), ("VideoClip", "VideoClip"), ("MonoBehaviour", "MonoBehaviour"),
	};

	public ExportView(MainWindow owner)
	{
		InitializeComponent();
		_owner = owner;
		BuildQuickChips();
		OnlyBox.TextChanged += (_, _) => UpdateChipStates();
		OutputBox.TextChanged += (_, _) => OutputErrorText.IsVisible = false;
		PickOutputButton.Click += async (_, _) => await PickOutputAsync();
		OpenOutputButton.Click += async (_, _) => await OpenOutputAsync();
		StartButton.Click += async (_, _) => await StartExportAsync();
		ClearOnlyButton.Click += (_, _) => OnlyBox.Text = "";
		ModeProjectRadio.IsCheckedChanged += (_, _) => OnExportModeChanged();
		ModeRawRadio.IsCheckedChanged += (_, _) => OnExportModeChanged();
		HealthButton.Click += async (_, _) => await RunHealthAsync(false);
		HealthShadersButton.Click += async (_, _) => await RunHealthAsync(true);
		CloseHealthButton.Click += (_, _) => CloseHealth();
		UpdateModeHint();
	}

	public async Task ActivateAsync()
	{
		try
		{
			StatusDto status = await DesktopServices.Api.GetStatusAsync();
			if (string.IsNullOrWhiteSpace(OutputBox.Text))
			{
				string? remembered = _owner.Prefs.LastOutputPath;
				string? fallback = remembered ?? status.LastExportPath;
				if (!string.IsNullOrWhiteSpace(fallback))
				{
					OutputBox.Text = fallback;
				}
			}
			bool raw = string.Equals(_owner.Prefs.ExportMode, "raw", StringComparison.OrdinalIgnoreCase);
			ModeRawRadio.IsChecked = raw;
			ModeProjectRadio.IsChecked = !raw;
			UpdateModeHint();
			await LoadPresetsAsync();
			_ = LoadPresetCountsAsync();
			OperationDto? op = await DesktopServices.Api.GetOperationAsync();
			if (op is { Kind: "export", State: "running" })
			{
				_busy = true;
				SetBusy(true);
				ApplyOperation(op);
			}
			else if (op is { Kind: "export", State: "done" })
			{
				await ShowSummaryAsync();
			}
		}
		catch (Exception ex)
		{
			StatusText.Text = "读取状态失败：" + ex.Message;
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
			if (op is null || op.Kind != "export")
			{
				return;
			}
			ApplyOperation(op);
			if (op.State != "running")
			{
				_busy = false;
				SetBusy(false);
				if (op.State == "done")
				{
					StatusText.Text = "导出完成。";
					_owner.Notify("导出完成。");
					await ShowSummaryAsync();
					await _owner.ShowAsync("export");
				}
				else
				{
					StatusText.Text = "导出失败：" + (op.Error ?? op.Message ?? "未知错误");
					_owner.Notify("导出失败。", error: true);
					await ShowSummaryAsync();
				}
				await _owner.RefreshChromeAsync();
			}
		}
		catch (Exception ex)
		{
			StatusText.Text = "读取进度失败：" + ex.Message;
		}
	}

	private void BuildQuickChips()
	{
		foreach ((string token, string label) in QuickTypes)
		{
			Button button = new()
			{
				Content = label,
				Margin = new Thickness(0, 0, 6, 6),
			};
			button.Classes.Add("ghost");
			button.Classes.Add("small");
			button.Click += (_, _) => ToggleQuickToken(token);
			QuickChipPanel.Children.Add(button);
			_chips.Add((button, token));
		}
		UpdateChipStates();
	}

	private static List<string> SplitTokens(string? text)
		=> (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

	private void ToggleQuickToken(string token)
	{
		List<string> tokens = SplitTokens(OnlyBox.Text);
		if (!tokens.RemoveAll(t => string.Equals(t, token, StringComparison.OrdinalIgnoreCase)).Equals(0))
		{
			// Removed an existing token; nothing else to add.
		}
		else
		{
			tokens.Add(token);
		}
		OnlyBox.Text = string.Join(", ", tokens);
		UpdateChipStates();
	}

	private void UpdateChipStates()
	{
		HashSet<string> active = new(SplitTokens(OnlyBox.Text), StringComparer.OrdinalIgnoreCase);
		foreach ((Button button, string token) in _chips)
		{
			bool on = active.Contains(token);
			if (on && !button.Classes.Contains("primary"))
			{
				button.Classes.Add("cta");
			}
			else if (!on && button.Classes.Contains("primary"))
			{
				button.Classes.Remove("cta");
			}
		}
	}

	private void UpdateModeHint()
	{
		bool raw = ModeRawRadio.IsChecked == true;
		ExportTitleText.Text = raw ? "导出纯资源文件" : "导出工程";
		ExportLeadText.Text = raw
			? "按类型分目录，只导出图片、模型、音频、文本等零散文件，不生成 Unity 工程。"
			: "把当前已载入的资源导出为 Unity 可打开的项目，或仅导出零散资源文件。";
		ModeHint.Text = raw
			? "只产出图片 / 模型 / 音频 / 文本等原始文件，按类型分目录，不生成 Unity 工程。"
			: "带 Assets / ProjectSettings / Packages，可以用 Unity 打开继续改。";
	}

	private void OnExportModeChanged()
	{
		UpdateModeHint();
		_owner.Prefs.ExportMode = ModeRawRadio.IsChecked == true ? "raw" : "project";
		PreferencesStore.Save();
	}

	private async Task LoadPresetsAsync()
	{
		if (_presetsLoaded)
		{
			return;
		}
		try
		{
			IReadOnlyList<PresetDto> presets = await DesktopServices.Api.GetPresetsAsync();
			foreach (PresetDto preset in presets)
			{
				string label = UiTextState.T("preset." + preset.Id, preset.Id);
				string desc = UiTextState.T("preset." + preset.Id + ".desc", "");
				TextBlock title = new()
				{
					Text = label,
					FontWeight = FontWeight.SemiBold,
					FontSize = 14,
					TextWrapping = TextWrapping.Wrap,
				};
				TextBlock description = new()
				{
					Text = desc,
					Classes = { "muted" },
					FontSize = 12,
					TextWrapping = TextWrapping.Wrap,
					MaxWidth = 235,
				};
				TextBlock count = new()
				{
					Text = "",
					Classes = { "muted" },
					FontSize = 11,
					TextWrapping = TextWrapping.Wrap,
				};
				StackPanel content = new() { Spacing = 3 };
				content.Children.Add(title);
				content.Children.Add(description);
				content.Children.Add(count);

				Button button = new()
				{
					Content = content,
					Width = 258,
					Margin = new Thickness(0, 0, 10, 10),
					Padding = new Thickness(14, 11),
					HorizontalContentAlignment = HorizontalAlignment.Stretch,
					Tag = (preset, count, label),
				};
				button.Classes.Add("ghost");
				button.Click += (_, _) => ApplyPreset(preset);
				PresetsHost.Children.Add(button);
				_presetButtons.Add(button);
			}
			_presetsLoaded = true;
			_ = LoadPresetCountsAsync();
		}
		catch (Exception ex)
		{
			TextBlock error = new()
			{
				Text = "读取预设失败：" + ex.Message,
				Classes = { "muted" },
				TextWrapping = TextWrapping.Wrap,
			};
			PresetsHost.Children.Add(error);
		}
	}

	private async Task LoadPresetCountsAsync()
	{
		bool loaded;
		try
		{
			loaded = (await DesktopServices.Api.GetStatusAsync()).Loaded;
		}
		catch (Exception)
		{
			loaded = false;
		}
		foreach (Button button in _presetButtons.ToList())
		{
			if (button.Tag is not ValueTuple<PresetDto, TextBlock, string> tag)
			{
				continue;
			}
			if (!loaded)
			{
				tag.Item2.Text = "—";
				continue;
			}
			try
			{
				PageDto<AssetRowDto> page = await DesktopServices.Api.GetAssetsAsync(null, tag.Item1.Only, 0, 1);
				if (page.Total == 0)
				{
					tag.Item2.Text = "这个包里没有这类资源。";
				}
				else
				{
					tag.Item2.Text = UiTextState.F("preset.estimated", "预计约 {count} 个文件", ("count", page.Total.ToString("N0")));
				}
			}
			catch
			{
				// A count is a convenience only; never let it break the preset card.
			}
		}
	}

	private void ApplyPreset(PresetDto preset)
	{
		OnlyBox.Text = preset.Only;
		_activePresetId = preset.Id;
		foreach (Button button in _presetButtons)
		{
			bool active = button.Tag is ValueTuple<PresetDto, TextBlock, string> tag && tag.Item1.Id == preset.Id;
			button.Classes.Set("primary", active);
		}
		StatusText.Text = UiTextState.F("preset.filled", "已填入筛选：{only}", ("only", preset.Only));
		_owner.Notify(StatusText.Text);
		UpdateChipStates();
	}

	private async Task PickOutputAsync()
	{
		try
		{
			IReadOnlyList<IStorageFolder> picked = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
			{
				Title = "选择导出目录",
				AllowMultiple = false,
			});
			string? path = picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
			if (!string.IsNullOrWhiteSpace(path))
			{
				OutputBox.Text = path;
			}
		}
		catch (Exception ex)
		{
			StatusText.Text = "无法打开选择窗口：" + ex.Message;
		}
	}

	private async Task OpenOutputAsync()
	{
		try
		{
			string? path = OutputBox.Text?.Trim();
			if (string.IsNullOrEmpty(path))
			{
				StatusDto status = await DesktopServices.Api.GetStatusAsync();
				path = status.LastExportPath;
			}
			if (string.IsNullOrWhiteSpace(path))
			{
				StatusText.Text = "还没有可打开的导出目录。";
				return;
			}
			OpenFolderResultDto result = await DesktopServices.Api.OpenFolderAsync(path);
			if (!result.Opened)
			{
				StatusText.Text = result.Error ?? "无法打开目录。";
			}
		}
		catch (Exception ex)
		{
			StatusText.Text = "无法打开目录：" + ex.Message;
		}
	}

	private async Task StartExportAsync()
	{
		if (_busy)
		{
			return;
		}
		string output = OutputBox.Text?.Trim() ?? "";
		if (output.Length == 0)
		{
			OutputErrorText.Text = "请先选择或填写输出目录。";
			OutputErrorText.IsVisible = true;
			OutputBox.Focus();
			return;
		}
		string? only = OnlyBox.Text?.Trim();
		if (only?.Length == 0)
		{
			only = null;
		}
		bool raw = ModeRawRadio.IsChecked == true;
		_owner.Prefs.LastOutputPath = output;
		_owner.Prefs.ExportMode = raw ? "raw" : "project";
		PreferencesStore.Save();
		SetBusy(true);
		_busy = true;
		Progress.Value = 0;
		StatusText.Text = "正在启动导出…";
		SummaryText.Text = "正在导出，请稍候…";
		try
		{
			OperationDto op = await DesktopServices.Api.StartExportAsync(new ExportRequest(
				output, CreateSubfolderCheck.IsChecked == true, only, StrictCheck.IsChecked == true, raw));
			ApplyOperation(op);
		}
		catch (Exception ex)
		{
			_busy = false;
			SetBusy(false);
			StatusText.Text = "无法开始导出：" + ex.Message;
			SummaryText.Text = "导出未启动。";
			_owner.Notify("无法开始导出：" + ex.Message, error: true);
		}
	}

	private void ApplyOperation(OperationDto op)
	{
		Progress.Value = Math.Clamp(op.Percent, 0, 100);
		StatusText.Text = op.State == "running" ? (op.Message ?? "正在导出…") : (op.State == "done" ? "导出完成。" : "导出停止。");
	}

	private async Task RunHealthAsync(bool shaders)
	{
		if (_healthBusy)
		{
			return;
		}
		_healthBusy = true;
		HealthButton.IsEnabled = false;
		HealthShadersButton.IsEnabled = false;
		HealthText.IsVisible = true;
		HealthIssuesHost.IsVisible = true;
		CloseHealthButton.IsVisible = true;
		HealthText.Text = shaders ? "正在检查 Shader，可能需要一会儿…" : "正在检查…";
		HealthIssuesHost.Children.Clear();
		try
		{
			HealthReportDto report = await DesktopServices.Api.GetHealthAsync(shaders);
			ShowHealth(report);
		}
		catch (Exception ex)
		{
			HealthText.Text = "健康检查失败：" + ex.Message;
		}
		finally
		{
			_healthBusy = false;
			HealthButton.IsEnabled = true;
			HealthShadersButton.IsEnabled = true;
		}
	}

	private void ShowHealth(HealthReportDto h)
	{
		HealthText.IsVisible = true;
		HealthIssuesHost.IsVisible = true;
		CloseHealthButton.IsVisible = true;
		List<string> lines = new()
		{
			$"扫描 {h.TotalAssets:N0} 个资源{(h.Sampled ? "（抽样，非全量）" : "")}",
			$"脚本 {h.ScriptsResolved}/{h.MonoBehaviourCount} 可解析",
			$"材质 {h.MaterialCount} 个（{h.MaterialsMissingShader} 个缺 Shader）",
			h.ShaderChecked ? $"材质用到的 Shader {h.ShadersDegraded}/{h.ShaderCount} 降级" : "Shader：未检查",
			$"Prefab {h.PrefabCount} 个",
			$"断引用 {h.BrokenReferences} 个",
		};
		HealthText.Text = string.Join(Environment.NewLine, lines);
		HealthIssuesHost.Children.Clear();
		IBrush? errorBrush = Application.Current?.FindResource("RpRed") as IBrush;
		IBrush? warningBrush = Application.Current?.FindResource("RpAccent") as IBrush;
		foreach (HealthIssueDto issue in h.Issues)
		{
			string count = issue.Count > 0 ? $" ×{issue.Count}" : "";
			string detail = string.IsNullOrWhiteSpace(issue.Detail) ? "" : " — " + issue.Detail;
			TextBlock row = new()
			{
				Text = $"{issue.Title}{count}{detail}",
				TextWrapping = TextWrapping.Wrap,
				FontSize = 13,
				Margin = new Thickness(0, 2, 0, 0),
			};
			if (issue.Severity == "warning")
			{
				row.Classes.Add("muted");
				if (warningBrush is not null)
				{
					row.Foreground = warningBrush;
				}
			}
			else if (issue.Severity == "ok")
			{
				row.Classes.Add("muted");
			}
			else if (errorBrush is not null)
			{
				row.Foreground = errorBrush;
			}
			HealthIssuesHost.Children.Add(row);
		}
	}

	private void CloseHealth()
	{
		HealthText.IsVisible = false;
		HealthIssuesHost.IsVisible = false;
		CloseHealthButton.IsVisible = false;
	}

	private async Task ShowSummaryAsync()
	{
		try
		{
			ExportSummaryDto s = await DesktopServices.Api.GetExportSummaryAsync();
			if (!string.IsNullOrWhiteSpace(s.OutputPath))
			{
				OutputBox.Text = s.OutputPath;
			}
			if (!string.Equals(s.State, "done", StringComparison.OrdinalIgnoreCase))
			{
				SummaryText.Text = "上次导出没有完成：" + (s.Error ?? s.State);
				return;
			}
			string dependencies = s.PackagedDependencies.Count == 0 ? "" : $"（{string.Join(", ", s.PackagedDependencies)}）";
			List<string> lines = new()
			{
				$"输出：{s.OutputPath}",
				$"完成时间：{s.FinishedAt:yyyy-MM-dd HH:mm:ss}",
				$"Shader 反编译：调用 {s.Shader.Calls} · 完整成功 {s.Shader.FullDecompiled} · GLSL 回退 {s.Shader.GlslFallback} · 反汇编回退 {s.Shader.DisassemblyFallback} · 空模型 {s.Shader.NullModel} · 异常 {s.Shader.Threw}",
				$"材质回退：{s.FallbackMaterials} 个",
				$"脚本占位：共 {s.ScriptStubsTotal} 个，其中带字段 {s.ScriptStubsWithFields} 个",
				$"随包 DLL：清理 {s.PackagedDllsRemoved} 个 · 保留 {s.PackagedDllsKept} 个 · UPM 依赖 {s.PackagedDependencies.Count} 个{dependencies}",
				$"容错读取：MonoBehaviour 尝试 {s.MonoRead.Attempts} · 成功 {s.MonoRead.Recovered}；TypeTree 尝试 {s.TypeTreeRead.Attempts} · 成功 {s.TypeTreeRead.Recovered}",
				$"资源去重：{s.DedupGroups} 组 · 移除 {s.DedupRemoved} 个重复文件",
				$"失败文件：{s.FailedFiles} 个",
			};
			SummaryText.Text = string.Join(Environment.NewLine, lines);
		}
		catch (Exception ex)
		{
			SummaryText.Text = "读取导出摘要失败：" + ex.Message;
		}
	}

	private void SetBusy(bool busy)
	{
		StartButton.IsEnabled = !busy;
		OutputBox.IsEnabled = !busy;
		PickOutputButton.IsEnabled = !busy;
		OpenOutputButton.IsEnabled = !busy;
		OnlyBox.IsEnabled = !busy;
		ClearOnlyButton.IsEnabled = !busy;
		CreateSubfolderCheck.IsEnabled = !busy;
		StrictCheck.IsEnabled = !busy;
		ModeProjectRadio.IsEnabled = !busy;
		ModeRawRadio.IsEnabled = !busy;
		HealthButton.IsEnabled = !busy;
		HealthShadersButton.IsEnabled = !busy;
	}
}
