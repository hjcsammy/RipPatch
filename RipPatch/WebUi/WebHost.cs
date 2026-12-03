using AssetRipper.GUI.Web;
using AssetRipper.Import.Logging;
using RipPatch.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Photino.NET;
using System.Diagnostics;
using System.Text.Json;

namespace RipPatch.WebUi;

/// <summary>
/// 新 Web UI 的宿主：Kestrel 提供 <c>/api</c> + 静态资源，Photino 只是套在外面的原生窗口。
///
/// <para><b>为什么 Kestrel 不做成可选。</b>窗口和浏览器共用同一套 HTTP 端点后，
/// 「在浏览器里调试界面」和「在原生窗口里跑」是同一份代码路径。
/// 出问题时用 <c>--web</c> 打到浏览器里开 DevTools 即可，不需要另外一套调试入口。</para>
/// </summary>
internal static class WebHost
{
	private const string WindowTitle = "RipPatch";

	public static int Run(string[] args, bool browserOnly)
	{
		HostEnvironment.BrowserOnly = browserOnly;

		LogService.Instance.Attach();
		OperationService.Instance.Attach();

		WebApplication app = BuildApplication();
		app.Start();

		string address = app.Services.GetRequiredService<IServer>()
			.Features.Get<IServerAddressesFeature>()!
			.Addresses.First();
		Logger.Info(LogCategory.General, $"Web UI listening on {address}");

		string startUrl = $"{address}/";

			// 调试场景（--web --port N --no-open）下把地址打到 stdout，脚本能直接抓。
			Console.WriteLine($"WEB_UI_URL={startUrl}");

			try
			{
				if (browserOnly)
				{
					if (!AppState.NoAutoOpen)
					{
						OpenInBrowser(startUrl);
					}
					Console.WriteLine($"Web UI: {startUrl}  (Ctrl+C 结束)");
					app.WaitForShutdown();
				}
				else if (AppState.NoAutoOpen)
				{
					Console.WriteLine($"Web UI: {startUrl}  (--no-open，窗口未启动)");
					app.WaitForShutdown();
				}
				else
				{
					RunWindow(app, startUrl);
				}
			}
		finally
		{
			app.StopAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
		}

		return 0;
	}

	private static WebApplication BuildApplication()
	{
		WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
		builder.Logging.ClearProviders();
		// 0 = 随机空闲端口。端口只绑定 loopback，不对外暴露。
				builder.WebHost.UseUrls($"http://127.0.0.1:{AppState.UiPort}");
		builder.Services.ConfigureHttpJsonOptions(options =>
		{
			options.SerializerOptions.TypeInfoResolverChain.Insert(0, ApiJsonContext.Default);
			options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
		});

		WebApplication app = builder.Build();

		// 静态资源目录：开发时用源码里的 wwwroot，发布后用 exe 旁边的。
		string webRoot = ResolveWebRoot();
		if (Directory.Exists(webRoot))
		{
			PhysicalFileProvider provider = new(webRoot);
			app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = provider });
			app.UseStaticFiles(new StaticFileOptions
			{
				FileProvider = provider,
				// 界面资源改得勤，开发时绝不能被 WebView2 缓存住。
				OnPrepareResponse = static context =>
				{
					context.Context.Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
					context.Context.Response.Headers.Pragma = "no-cache";
				},
			});
		}
		else
		{
			Logger.Warning(LogCategory.General, $"Web UI assets not found: {webRoot}");
		}

		ApiEndpoints.Map(app);
		return app;
	}

	/// <summary>
	/// 查找随程序分发的资源目录（wwwroot、icon.ico 这类）。
	/// 发布包有两种布局：
	/// 1. 所有文件平铺在 exe 旁边（dotnet publish 的默认输出）
	/// 2. exe 单独在外，其余运行文件在 bin\ 下（arp.ps1 publish 的可选整理）
	/// 两种都要能找到，所以先看 exe 目录，再看 bin\。
	/// </summary>
	private static string? FindResourcePath(string relativePath)
	{
		string local = Path.Combine(AppContext.BaseDirectory, relativePath);
		if (File.Exists(local) || Directory.Exists(local))
		{
			return local;
		}

		string bundled = Path.Combine(AppContext.BaseDirectory, "bin", relativePath);
		if (File.Exists(bundled) || Directory.Exists(bundled))
		{
			return bundled;
		}

		return null;
	}

	private static string ResolveWebRoot()
	{
			// 开发期优先用源码里的 wwwroot：改 CSS/JS 后只需刷新界面，
			// 不用重新 build 让 MSBuild 把文件再拷一份到 bin。
			// Release/发布走输出目录，那里才是自包含的。
	#if DEBUG
			if (FindProjectDirectory() is { } project)
			{
				string source = Path.Combine(project, "WebUi", "wwwroot");
				if (Directory.Exists(source))
				{
					return source;
				}
			}
	#endif
			if (FindResourcePath("wwwroot") is { } published)
			{
				return published;
			}

			if (FindProjectDirectory() is { } fallback)
			{
				string source = Path.Combine(fallback, "WebUi", "wwwroot");
				if (Directory.Exists(source))
				{
					return source;
				}
			}
			return Path.Combine(AppContext.BaseDirectory, "wwwroot");
		}

	private static string? FindProjectDirectory()
	{
		DirectoryInfo? current = new(AppContext.BaseDirectory);
		while (current is not null)
		{
			if (File.Exists(Path.Combine(current.FullName, "RipPatch.csproj")))
			{
				return current.FullName;
			}
			current = current.Parent;
		}
		return null;
	}

	private static void RunWindow(WebApplication app, string startUrl)
	{
		// AssetRipper 的本地化是独立的一份；启动时就按系统语言同步一次，
		// 否则导出日志会停在它自己的默认语言，直到用户手动切换界面语言。
		// 放在 WebView2 检查之前：退回浏览器模式时同样需要。
		ApiEndpoints.SyncAssetRipperLanguage();

		if (!HostEnvironment.WebView2Available)
		{
			Logger.Warning(LogCategory.General, "WebView2 runtime not detected; falling back to the browser.");
			OpenInBrowser(startUrl);
			app.WaitForShutdown();
			return;
		}

		PhotinoWindow window = new();

		// 窗口标题栏 / 任务栏图标。用 exe 同目录或 bin\ 下的 icon.ico（发布时随程序一起拷）。
		// 找不到就跳过：没有图标不该阻止程序启动。
		string? iconPath = FindResourcePath("icon.ico");
		if (iconPath is not null)
		{
			try
			{
				window.SetIconFile(iconPath);
			}
			catch (Exception ex)
			{
				Logger.Warning(LogCategory.General, $"设置窗口图标失败：{ex.Message}");
			}
		}

		window.SetTitle(WindowTitle)
			.SetSize(1440, 920)
			.SetMinSize(960, 640)
			
			.SetResizable(true)
			.SetContextMenuEnabled(false)
			.SetDevToolsEnabled(true)
			// 0 = 安静。Photino 默认每调一个 Set* 都打一行，对最终用户是噪音。
			.SetLogVerbosity(0)
			.RegisterWebMessageReceivedHandler((sender, message) =>
			{
				try
				{
					HandleWebMessage((PhotinoWindow)sender!, message);
				}
				catch (Exception ex)
				{
					Logger.Error(LogCategory.General, $"UI 消息处理失败：{ex.Message}");
				}
			})
			.Load(startUrl);

		window.WindowCreated += (_, _) =>
			Logger.Info(LogCategory.General, "Native window created");

		window.WaitForClose();
		Logger.Info(LogCategory.General, "Window closed");
	}

	/// <summary>
	/// 前端 → 原生。用 <c>{id, action, args}</c> 协议做请求/响应，
	/// 这样 JS 可以 <c>await</c> 原生对话框的返回值，而不用猜哪个消息是回执。
	/// </summary>
	private static void HandleWebMessage(PhotinoWindow window, string message)
	{
		IpcRequest? request;
		try
		{
			request = JsonSerializer.Deserialize<IpcRequest>(message, ApiJsonContext.Default.IpcRequest);
		}
		catch (JsonException)
		{
			// 不是我们协议的报文（例如简单字符串），忽略即可。
			return;
		}

		if (request?.Action is null)
		{
			return;
		}

		switch (request.Action)
		{
			case "window.close":
				window.Close();
				break;

			case "window.minimize":
				window.SetMinimized(true);
				break;

			case "window.maximize":
				window.SetMaximized(!window.Maximized);
				break;

			case "dialog.openFolder":
							Respond(window, request.Id, DialogService.OpenFolder(LocalizedText.Get("dialog.pickGameFolder")));
				break;

			case "dialog.openFile":
							Respond(window, request.Id, DialogService.OpenFile(LocalizedText.Get("dialog.pickGameFile")));
				break;

			case "dialog.saveFile":
							Respond(window, request.Id, DialogService.PickOutputFolder(LocalizedText.Get("dialog.pickOutput")));
				break;

			case "shell.openFolder":
				// 打不开必须说清楚原因：这个按钮以前「点了没反应」而没有日志，
				// 排查时只能靠猜（路径写错？被拦？Explorer 拒绝？）。
				if (request.Args is not { Length: > 0 } || string.IsNullOrWhiteSpace(request.Args[0]))
				{
					Warn(LogCategory.General, "Open folder: no path given");
					break;
				}
				OpenFolderInExplorer(request.Args[0]);
				break;

			case "shell.openUrl":
				if (request.Args is { Length: > 0 })
				{
					OpenInBrowser(request.Args[0]);
				}
				break;
		}
	}

	/// <summary>
	/// 用资源管理器打开一个目录。
	///
	/// <para><b>目标路径可能还没被创建</b>（或者 operation 回报的路径与实际输出目录差了一层），
	/// 所以逐级上溯到最近一个存在的目录再打开，比什么都不做更符合预期。</para>
	///
	/// <para><b>Explorer 常返回非零退出码。</b><c>explorer.exe</c> 在“把请求转交给已运行的
	/// 实例”后经常返回 1 这类非零码，而窗口其实已经开了。所以非零退出码只记一条 INFO，
	/// 不能当成失败处理。真正打不开时（路径存在但被策略拦掉等）才会进 catch。</para>
	/// </summary>
	private static void OpenFolderInExplorer(string path)
	{
		string? existing = FindExistingDirectory(path);
		if (existing is null)
		{
			Warn(LogCategory.General, $"Open folder '{path}': no existing directory in its path");
			return;
		}

		// 直接用 explorer.exe 打开目录，而不是 Process.Start(directory)：
		// 后者走 shell 关联，关联被改成别的程序（编辑器、压缩工具）时用户会觉得“没打开资源管理器”。
		try
		{
			ProcessStartInfo info = new("explorer.exe") { UseShellExecute = true };
			if (!string.Equals(existing, path, StringComparison.OrdinalIgnoreCase))
			{
				// 目标目录还没创建：打开存在的父目录时顺带选中它，用户一眼能看到上下文。
				Warn(LogCategory.General, $"Open folder '{path}': not found, opening '{existing}' instead");
				info.ArgumentList.Add($"/select,{existing}");
			}
			else
			{
				info.ArgumentList.Add(existing);
			}

			using Process? process = Process.Start(info);
			if (process is null)
			{
				Warn(LogCategory.General, $"Open folder '{existing}': explorer.exe did not start");
				return;
			}
			// 不读 ExitCode：Explorer 常驻，未退出时读它会抛 InvalidOperationException
			// （同一个坑在 ApiEndpoints.OpenFolder 里踩过，界面会误报失败）。
			Logger.Info(LogCategory.General, $"Open folder '{existing}' (pid {process.Id})");
		}
		catch (Exception ex)
		{
			Warn(LogCategory.General, $"Open folder '{existing}' failed: {ex.GetType().Name}: {ex.Message}");
		}
	}

	/// <summary>
	/// 记一条会同时出现在界面「日志」页里的警告。
	///
	/// <para>只调 <see cref="Logger"/> 的话，这些诊断会停在控制台/日志文件里；
	/// 用户点按钮没反应时看不到任何提示。这里额外经 <see cref="LogService"/> 进界面日志。</para>
	/// </summary>
	private static void Warn(LogCategory category, string message)
	{
		Logger.Warning(category, message);
		LogService.Instance.Log(LogType.Warning, category, message);
	}

	/// <summary>
	/// 从给定路径逐级上溯，返回第一个真实存在的目录。
	/// </summary>
	private static string? FindExistingDirectory(string path)
	{
		try
		{
			string? current = Path.GetFullPath(path);
			while (!string.IsNullOrEmpty(current))
			{
				if (Directory.Exists(current))
				{
					return current;
				}

				string? parent = Path.GetDirectoryName(current);
				if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
				{
					return null;
				}
				current = parent;
			}
		}
		catch (Exception ex)
		{
			Warn(LogCategory.General, $"Cannot resolve directory '{path}': {ex.Message}");
		}
		return null;
	}

	/// <summary>原生对话框现在由 <see cref="DialogService"/> 统一提供，这里只负责把结果回传。</summary>
	private static void Respond(PhotinoWindow window, string? id, DialogResultDto result)
	{
		if (string.IsNullOrEmpty(id))
		{
			return;
		}
		window.SendWebMessage(JsonSerializer.Serialize(
			new IpcResponse(id, result.Unsupported, result.Canceled, result.Paths),
			ApiJsonContext.Default.IpcResponse));
	}

	private static void OpenInBrowser(string url)
	{
		try
		{
			Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
		}
		catch (Exception ex)
		{
			Logger.Warning(LogCategory.General, $"无法打开浏览器：{ex.Message}。请手动访问 {url}");
		}
	}
}
