using Avalonia;
using Avalonia.Controls;
using RipPatch.Api;

namespace RipPatch.Desktop.Views;

public partial class AboutView : UserControl
{
	private readonly MainWindow _owner;
	private AboutDto? _about;
	private UpdateCheckDto? _lastUpdate;
	private bool _checking;

	public AboutView(MainWindow owner)
	{
		InitializeComponent();
		_owner = owner;
		OpenRepoButton.Click += async (_, _) => await OpenAsync(_about?.RepoUrl);
		OpenReleasesButton.Click += async (_, _) => await OpenAsync(_about?.ReleasesUrl);
		OpenIssuesButton.Click += async (_, _) => await OpenAsync(_about?.IssuesUrl);
		OpenAuthorButton.Click += async (_, _) => await OpenAsync(_about?.AuthorUrl);
		OpenLatestButton.Click += async (_, _) => await OpenAsync(_lastUpdate?.Url ?? _about?.ReleasesUrl);
		CheckUpdateButton.Click += async (_, _) => await RunUpdateCheckAsync(manual: true);
		AutoCheckCheck.IsCheckedChanged += (_, _) =>
		{
			if (_initializingAutoCheck)
			{
				return;
			}
			_owner.Prefs.AutoCheck = AutoCheckCheck.IsChecked == true;
			PreferencesStore.Save();
		};
		CopyDiagnosticsButton.Click += async (_, _) => await CopyDiagnosticsAsync();
		LicensesButton.Click += async (_, _) => await OpenLicensesAsync();
	}

	private bool _initializingAutoCheck;

	public async Task ActivateAsync()
	{
		try
		{
			_about = await DesktopServices.Api.GetAboutAsync();
			VersionText.Text = _about.Version + (_about.IsDebug ? "（Debug）" : "");
			AuthorText.Text = _about.Author;
			RuntimeText.Text = _about.Runtime ?? "—";
			OsText.Text = $"{_about.Os ?? "—"} · {_about.Arch ?? "—"}";
			LicenseText.Text = _about.License;
			ShellText.Text = "Avalonia 桌面壳 · 后端 " + _about.App;
			RepoText.Text = _about.RepoUrl;
			_initializingAutoCheck = true;
			AutoCheckCheck.IsChecked = _owner.Prefs.AutoCheck;
			_initializingAutoCheck = false;
			StatusText.Text = "";
			DiagnosticsStatusText.Text = "";
		}
		catch (Exception ex)
		{
			StatusText.Text = "读取关于信息失败：" + ex.Message;
		}
	}

	/// <summary>Called once after startup when automatic update checking is enabled.</summary>
	public async Task AutoCheckAsync()
	{
		if (!_owner.Prefs.AutoCheck)
		{
			return;
		}
		await RunUpdateCheckAsync(manual: false);
	}

	private async Task RunUpdateCheckAsync(bool manual)
	{
		if (_checking)
		{
			return;
		}
		_checking = true;
		CheckUpdateButton.IsEnabled = false;
		UpdateStatusText.Text = "正在检查更新…";
		try
		{
			UpdateCheckDto result = await DesktopServices.Api.CheckUpdateAsync();
			_lastUpdate = result;
			ApplyUpdateResult(result);
			if (manual)
			{
				_owner.Notify("更新检查完成。");
			}
		}
		catch (Exception ex)
		{
			UpdateStatusText.Text = "检查更新失败：" + ex.Message;
		}
		finally
		{
			_checking = false;
			CheckUpdateButton.IsEnabled = true;
		}
	}

	private void ApplyUpdateResult(UpdateCheckDto result)
	{
		bool hasUpdate = string.Equals(result.Status, "update", StringComparison.OrdinalIgnoreCase);
		UpdateStatusText.Text = result.Status.ToLowerInvariant() switch
		{
			"update" => $"发现新版本 {result.Latest}（当前 {result.Current}）。",
			"current" => $"已是最新版本（{result.Current}）。",
			"norelease" => "没有找到可用的发布版本。",
			"ratelimited" => "GitHub 请求过于频繁，请稍后再试。",
			"offline" => "无法连接更新服务器，请检查网络后重试。",
			"failed" => "检查更新失败。",
			_ => result.Status,
		};
		UpdateNotesText.Text = result.Notes ?? "";
		UpdateNotesText.IsVisible = !string.IsNullOrWhiteSpace(result.Notes);
		string? target = result.Url ?? _about?.ReleasesUrl;
		OpenLatestButton.IsEnabled = !string.IsNullOrWhiteSpace(target);
		_owner.SetUpdateAvailable(hasUpdate);
	}

	private async Task CopyDiagnosticsAsync()
	{
		try
		{
			StatusDto status = await DesktopServices.Api.GetStatusAsync();
			string text = string.Join(Environment.NewLine, new[]
			{
				$"App: {status.App}",
				$"Version: {status.Version}",
				$"OS: {_about?.Os ?? "—"} ({_about?.Arch ?? "—"})",
				$"Runtime: {_about?.Runtime ?? "—"}",
				$"Unity: {status.UnityVersion ?? "—"}",
				$"Settings: {status.SettingsPath ?? "—"}",
			});
			bool ok = await DesktopDialogs.CopyTextAsync(TopLevel.GetTopLevel(this), text);
			DiagnosticsStatusText.Text = ok ? "诊断信息已复制到剪贴板。" : "复制诊断信息失败。";
		}
		catch (Exception ex)
		{
			DiagnosticsStatusText.Text = "收集诊断信息失败：" + ex.Message;
		}
	}

	private async Task OpenLicensesAsync()
	{
		if (string.IsNullOrWhiteSpace(_about?.LicensesDir))
		{
			DiagnosticsStatusText.Text = "没有找到许可证目录。";
			return;
		}
		try
		{
			OpenFolderResultDto result = await DesktopServices.Api.OpenFolderAsync(_about.LicensesDir);
			DiagnosticsStatusText.Text = result.Opened ? "已打开许可证目录：" + (result.Path ?? _about.LicensesDir) : (result.Error ?? "无法打开许可证目录。");
		}
		catch (Exception ex)
		{
			DiagnosticsStatusText.Text = "无法打开许可证目录：" + ex.Message;
		}
	}

	private async Task OpenAsync(string? url)
	{
		if (string.IsNullOrWhiteSpace(url))
		{
			return;
		}
		try
		{
			OpenUrlResult result = await DesktopServices.Api.OpenUrlAsync(url);
			StatusText.Text = result.Opened ? "已在浏览器打开：" + result.Url : (result.Error ?? "无法打开链接。");
		}
		catch (Exception ex)
		{
			StatusText.Text = "无法打开链接：" + ex.Message;
		}
	}
}
