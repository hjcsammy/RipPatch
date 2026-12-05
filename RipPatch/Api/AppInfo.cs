namespace RipPatch.Api;

/// <summary>
/// 应用自身的身份信息（关于弹窗、检查更新共用一份）。
///
/// <para><b>为什么集中在这里。</b>作者、仓库、许可这些只要有一处是硬编码的，
/// fork 出去的人就会改漏一半：界面还指着原来的仓库，检查更新也会去问原作者的版本。
/// 全部收在这一个文件里，改完界面和更新目标一起跟着变。</para>
/// </summary>
internal static class AppInfo
{
	public const string App = "RipPatch";

	public const string Author = "hjcsammy";

	public const string AuthorUrl = "https://github.com/hjcsammy";

	/// <summary>仓库所有者和仓库名。fork 之后改这两个，下面的地址会一起变。</summary>
	public const string RepoOwner = "hjcsammy";

	public const string RepoName = "RipPatch";

	public const string RepoUrl = $"https://github.com/{RepoOwner}/{RepoName}";

	public const string ReleasesUrl = $"{RepoUrl}/releases/latest";

	public const string IssuesUrl = $"{RepoUrl}/issues";

	public const string License = "GPL-3.0";

	/// <summary>
	/// GitHub 上「最新正式版」的接口。未登录请求有 60 次/小时的限额，
	/// 手动检查加启动时一次，远远够用。
	/// </summary>
	public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

#if DEBUG
	/// <summary>调试构建下版本号来自源码、可能领先线上，界面要标出来，别让人以为更新检查坏了。</summary>
	public const bool IsDebugBuild = true;
#else
	public const bool IsDebugBuild = false;
#endif

	/// <summary>对外显示的版本号（例如 1.1.2）。</summary>
	public static string Version { get; } = GetProductVersion();

	/// <summary>许可文件目录（发布包里 exe 旁边的 licenses\）。找不到返回 null。</summary>
	public static string? LicensesDirectory { get; } = FindLicensesDirectory();

	/// <summary>
	/// 版本号：优先取 csproj 的 <c>&lt;Version&gt;</c>（写进 InformationalVersion），
	/// 去掉可能存在的 "+commit" 构建元数据；取不到再退回 AssemblyVersion。
	/// </summary>
	private static string GetProductVersion()
	{
		try
		{
			System.Reflection.Assembly assembly = typeof(AppInfo).Assembly;
			string? informational = assembly
				.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
				.OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
				.FirstOrDefault()?.InformationalVersion;

			if (!string.IsNullOrWhiteSpace(informational))
			{
				// 1.1.0+abcdef → 1.1.0
				int plus = informational.IndexOf('+');
				return plus >= 0 ? informational[..plus] : informational;
			}

			return assembly.GetName().Version?.ToString(3) ?? "1.0.0";
		}
		catch (Exception)
		{
			return "1.0.0";
		}
	}

	/// <summary>
	/// 许可目录有两种布局：平铺在 exe 旁边，或 exe 在外、其余文件在 bin\ 下
	/// （和 WebHost 找 wwwroot 的两条路一致）。
	/// </summary>
	private static string? FindLicensesDirectory()
	{
		string[] roots =
		[
			AppContext.BaseDirectory,
			Path.Combine(AppContext.BaseDirectory, "bin"),
		];

		foreach (string root in roots)
		{
			try
			{
				string candidate = Path.Combine(root, "licenses");
				if (Directory.Exists(candidate))
				{
					return candidate;
				}
			}
			catch (Exception)
			{
				// 路径非法就当没有，关于弹窗会把按钮藏起来
			}
		}

		return null;
	}
}
