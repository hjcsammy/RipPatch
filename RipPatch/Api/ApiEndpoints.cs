using AssetRipper.Assets;
using AssetRipper.Export.Configuration;
using AssetRipper.GUI.Web;
using AssetRipper.GUI.Web.Paths;
using AssetRipper.IO.Files;
using AssetRipper.Import.Logging;
using AssetRipper.Processing;
using AssetRipper.SourceGenerated.Classes.ClassID_189;
using AssetRipper.SourceGenerated.Extensions;
using RipPatch;
using RipPatch.WebUi;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RipPatch.Api;

/// <summary>
/// 新 Web UI 的 JSON 端点。全部挂在 <c>/api</c> 下，与 AssetRipper 原有的 HTML 页面完全隔离，
/// 所以两边可以同时存在：老 UI 出问题时只需把 Photino 外壳摘掉，Kestrel 还在。
/// </summary>
internal static class ApiEndpoints
{
	private const int MaxLimit = 2000;

	public static void Map(WebApplication app)
	{
		RouteGroupBuilder api = app.MapGroup("/api");

		// ---- 状态 ----
		api.MapGet("/status", () => Results.Json(GetStatus()));
		api.MapGet("/stats", () => Results.Json(AssetCatalog.GetStats()));

		// ---- 资源 ----
		api.MapGet("/assets", GetAssets);
		api.MapGet("/assets/detail", GetAssetDetail);
		api.MapGet("/classes", () => Results.Json(
					AssetCatalog.GetClassHistogram().Select(x => new ClassCountDto(x.ClassName, x.Count)).ToArray()));
		api.MapGet("/tree", () => Results.Json(AssetCatalog.GetTree().ToArray()));

		// ---- 预览 / 文本 ----
		api.MapGet("/assets/image", (HttpRequest request) => ServeAssetBytes(request, AssetKind.Image));
		api.MapGet("/assets/audio", (HttpRequest request) => ServeAssetBytes(request, AssetKind.Audio));
		api.MapGet("/assets/model", (HttpRequest request) => ServeAssetBytes(request, AssetKind.Model));
		api.MapGet("/assets/font", (HttpRequest request) => ServeAssetBytes(request, AssetKind.Font));
		api.MapGet("/assets/video", (HttpRequest request) => ServeAssetBytes(request, AssetKind.Video));
		api.MapGet("/assets/binary", (HttpRequest request) => ServeAssetBytes(request, AssetKind.Binary));
		api.MapGet("/assets/text", GetAssetText);
		api.MapGet("/assets/json", GetAssetJson);
		api.MapGet("/assets/yaml", GetAssetYaml);

		// ---- 脚本字段解码（把 MonoBehaviour 的字段值列成表，不用读 YAML）----
		api.MapGet("/assets/fields", GetAssetFields);

		// ---- 组件树（还原 Prefab / 场景层级）----
		api.MapGet("/assets/tree", GetAssetTree);

		// ---- 反向引用：这个资源被谁用了 ----
		api.MapGet("/assets/referrers", GetAssetReferrers);

		// ---- 文本内容搜索（策划找「这个 ID 在哪些表里」）----
		api.MapGet("/search/text", GetTextSearch);

		// ---- 按岗位的导出预设（美术 / 策划一键筛类型）----
		api.MapGet("/presets", () => Results.Json(
			ArtPresets.All.Select(p => new PresetDto(p.Id, p.Only, p.Strict)).ToArray()));

		// ---- 工程健康检查（导出前评估能不能用）----
		api.MapGet("/health", GetHealth);

		// ---- 打开目录（给「打开输出目录」按钮用）----
		// 为什么走 HTTP 而不是窗口 IPC：Photino 的 SendWebMessage 在部分 WebView2 版本上
		// 会走到 WebView2 的页面「调试接收端」，回执不触发 window message 事件；
		// 表现就是按钮点了没反应、连日志都没有（IPC 根本没到原生侧）。HTTP 这条路
		// 前端一定能拿到结果，失败原因也能直接显示在界面上。
		api.MapPost("/shell/open-folder", OpenFolder);

		// ---- 关于 / 检查更新 ----
		// 检查更新放在后端：前端直接 fetch api.github.com 要赌对方 CORS，
		// 也没法统一控制超时和日志。这里还能顺手缓存，挡住用户连点。
		api.MapGet("/about", () => Results.Json(GetAbout()));
		api.MapGet("/update/check", async (CancellationToken cancellationToken) =>
			Results.Json(await UpdateService.CheckAsync(cancellationToken).ConfigureAwait(false)));

		// ---- 用系统浏览器打开外部链接（关于弹窗里的仓库地址、下载页）----
		api.MapPost("/shell/open-url", OpenUrl);

		// ---- 单资源导出（右键菜单 / 批量导出用）----
		api.MapPost("/assets/export", ExportSingleAsset);

		// ---- 语言 ----
		api.MapGet("/text", GetUiText);
		api.MapPost("/language", SetLanguage);

		// ---- 原生对话框 ----
		api.MapGet("/dialog/folder", (HttpRequest request) =>
			Results.Json(DialogService.OpenFolder(
				request.Query["title"].ToString() is { Length: > 0 } title ? title : LocalizedText.Get("dialog.pickGameFolder"),
				request.Query["basePath"])));
		api.MapGet("/dialog/file", (HttpRequest request) =>
			Results.Json(DialogService.OpenFile(
				request.Query["title"].ToString() is { Length: > 0 } title ? title : LocalizedText.Get("dialog.pickGameFile"),
				request.Query["basePath"],
				request.Query["multi"] == "true")));

		// ---- 设置 ----
		api.MapGet("/settings", () => Results.Json(SettingsService.Get()));
		api.MapPost("/settings", UpdateSettings);

		// ---- 导入 / 导出 ----
		api.MapPost("/load", StartLoad);
		api.MapPost("/export", StartExport);
		api.MapGet("/export/summary", GetExportSummary);
		api.MapPost("/reset", () =>
		{
			GameFileLoader.Reset();
			AssetCatalog.Invalidate();
			return Results.NoContent();
		});
		api.MapGet("/operation", () => Results.Json(OperationService.Instance.Current));

		// ---- 日志 ----
		api.MapGet("/log", GetLog);
	}

	#region 状态

	private static StatusDto GetStatus()
	{
		string? unityVersion = null;
		if (GameFileLoader.IsLoaded)
		{
			try
			{
				unityVersion = GameFileLoader.GameBundle.GetMaxUnityVersion().ToString();
			}
			catch (Exception)
			{
				unityVersion = null;
			}
		}

		return new StatusDto(
			App: "RipPatch",
			// 用 InformationalVersion 而不是 AssemblyVersion：后者为了兼容性固定在 1.0.0.0
			// 上不随版本号变，界面上永远显示 1.0.0，和 releases 里的版本对不上。
			Version: AppInfo.Version,
			UnityVersion: unityVersion,
			Loaded: GameFileLoader.IsLoaded,
			Exporting: OperationService.Instance.IsBusy,
			WebView2: HostEnvironment.WebView2Version,
			Shell: HostEnvironment.ShellName,
			SettingsPath: AppSettings.SettingsFilePath,
			LastExportPath: OperationService.Instance.LastExportPath);
	}

	/// <summary>
	/// 关于弹窗用的应用信息。版本号和作者/仓库全部来自 <see cref="AppInfo"/>，
	/// 前端不硬编码，换仓库只改那一处。
	/// </summary>
	private static AboutDto GetAbout() => new(
		App: AppInfo.App,
		Version: AppInfo.Version,
		IsDebug: AppInfo.IsDebugBuild,
		Author: AppInfo.Author,
		AuthorUrl: AppInfo.AuthorUrl,
		RepoUrl: AppInfo.RepoUrl,
		ReleasesUrl: AppInfo.ReleasesUrl,
		IssuesUrl: AppInfo.IssuesUrl,
		License: AppInfo.License,
		LicensesDir: AppInfo.LicensesDirectory,
		Os: RuntimeInformation.OSDescription.Trim(),
		Arch: RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
		Runtime: RuntimeInformation.FrameworkDescription,
		WebView2: HostEnvironment.WebView2Version);
	#endregion

	#region 资源

	private static IResult GetAssets(HttpRequest request)
	{
		if (!GameFileLoader.IsLoaded)
		{
			return Results.Json(new PageDto<AssetRowDto>([], 0, 0, 0));
		}

		string? search = request.Query["q"];
		string? className = request.Query["class"];
		string? collection = request.Query["collection"];
		string? sort = request.Query["sort"];
		bool descending = request.Query["desc"] == "true";
		int offset = ParseInt(request.Query["offset"], 0);
		int limit = Math.Clamp(ParseInt(request.Query["limit"], 200), 1, MaxLimit);

		// 按 pathId 精确取一个资源。组件树里点节点时用：树节点只知道 pathId，
		// 用它换回完整的 AssetRowDto 才能在列表里选中并打开详情。
		// pathId 用 string 接，避免 long 在 JSON 里的精度问题传导到 URL 上。
		string? pathIdText = request.Query["pathId"];
		if (!string.IsNullOrEmpty(pathIdText) && long.TryParse(pathIdText, out long wantedPathId))
		{
			IUnityObjectBase? found = FindAssetByPathId(wantedPathId, request.Query["path"]);
			return Results.Json(found is null
				? new PageDto<AssetRowDto>([], 0, 0, 0)
				: new PageDto<AssetRowDto>(new[] { AssetProbe.ToRow(found) }, 1, 0, 1));
		}

		IReadOnlyList<IUnityObjectBase> assets = AssetCatalog.Query(search, className, collection, sort, descending, offset, limit, out int total);
		List<AssetRowDto> rows = new(assets.Count);
		foreach (IUnityObjectBase asset in assets)
		{
			rows.Add(AssetProbe.ToRow(asset));
		}

		return Results.Json(new PageDto<AssetRowDto>(rows, total, offset, limit));
	}

	private static IResult GetAssetDetail(HttpRequest request)
	{
		if (!TryGetAsset(request, out IUnityObjectBase? asset))
		{
			return Results.NotFound("找不到资源。");
		}

		List<PropertyDto> properties = new();
		void Add(string name, string? value)
		{
			if (!string.IsNullOrEmpty(value))
			{
				properties.Add(new PropertyDto(name, value));
			}
		}

		Add("类名", asset.ClassName);
		Add("ClassID", asset.ClassID.ToString());
		Add("PathID", asset.PathID.ToString());
		Add("集合", asset.Collection.Name);
		Add("集合路径", asset.Collection.FilePath);
		Add("原始路径", asset.OriginalPath ?? asset.OverridePath);
		Add("原始文件名", asset.OriginalName);
		Add("扩展名", asset.GetBestExtension());
		Add("主资源", asset.MainAsset?.GetBestName());
		Add("AssetBundle", asset.AssetBundleName);

		if (asset is IImageTexture texture)
				{
					try
					{
						Add("尺寸", $"{texture.Width_C189} × {texture.Height_C189}");
					}
			catch (Exception)
			{
				// 有些版本的 Texture 缺少这些字段，跳过即可。
			}
		}

		List<string> previews = new();
		if (AssetProbe.HasImage(asset)) previews.Add("image");
		if (AssetProbe.HasAudio(asset)) previews.Add("audio");
		if (AssetProbe.HasModel(asset)) previews.Add("model");
		if (AssetProbe.HasFont(asset)) previews.Add("font");
		if (AssetProbe.HasVideo(asset)) previews.Add("video");
		if (AssetProbe.HasText(asset)) previews.Add("text");
		if (AssetProbe.GetJson(asset) is not null) previews.Add("json");
		if (AssetProbe.GetYaml(asset) is not null) previews.Add("yaml");

		return Results.Json(
			new AssetDetailDto(
				PathId: asset.PathID.ToString(System.Globalization.CultureInfo.InvariantCulture),
				ClassId: asset.ClassID,
				ClassName: asset.ClassName,
				Name: asset.GetBestName(),
				Collection: asset.Collection.Name,
				CollectionPath: asset.Collection.GetPath().ToJson(),
				OriginalPath: asset.OriginalPath ?? asset.OverridePath,
				Properties: properties,
								Previews: previews));
	}

	/// <summary>
	/// 按 pathId 找一个资源。给了 collectionPath 就直接定位（O(1)）；
	/// 没给就扫一遍索引（几万资源也就几十毫秒，作为兜底足够）。
	/// </summary>
	private static IUnityObjectBase? FindAssetByPathId(long pathId, string? collectionPathJson)
	{
		if (!string.IsNullOrEmpty(collectionPathJson))
		{
			IUnityObjectBase? direct = AssetProbe.FindAsset(collectionPathJson, pathId);
			if (direct is not null)
			{
				return direct;
			}
		}

		foreach (IUnityObjectBase asset in AssetCatalog.Query(null, null, null, null, false, 0, MaxLimit, out _))
		{
			if (asset.PathID == pathId)
			{
				return asset;
			}
		}
		return null;
	}

	private static IResult GetAssetText(HttpRequest request)
	{
		if (!TryGetAsset(request, out IUnityObjectBase? asset))
		{
			return Results.NotFound("找不到资源。");
		}
		string? text = AssetProbe.GetText(asset);
		return text is null ? Results.NotFound("该资源没有文本内容。") : Results.Text(text, "text/plain; charset=utf-8");
	}

	private static IResult GetAssetJson(HttpRequest request)
	{
		if (!TryGetAsset(request, out IUnityObjectBase? asset))
		{
			return Results.NotFound("找不到资源。");
		}
		string? json = AssetProbe.GetJson(asset);
		return json is null ? Results.NotFound() : Results.Text(json, "application/json; charset=utf-8");
	}

	private static IResult GetAssetYaml(HttpRequest request)
	{
		if (!TryGetAsset(request, out IUnityObjectBase? asset))
		{
			return Results.NotFound("找不到资源。");
		}
		string? yaml = AssetProbe.GetYaml(asset);
		return yaml is null ? Results.NotFound() : Results.Text(yaml, "application/yaml; charset=utf-8");
	}

	/// <summary>工程健康检查：脚本能否解析、字段是否为空、层级是否完整。</summary>
	private static IResult GetHealth(HttpRequest request)
	{
		string? shaders = request.Query["shaders"];
		bool includeShaderQuality = string.Equals(shaders, "true", StringComparison.OrdinalIgnoreCase)
			|| shaders == "1";
		return Results.Json(ProjectHealth.Check(includeShaderQuality));
	}

	/// <summary>
	/// 在文本资源里搜索关键词。浏览页的搜索框只匹配资源名，这里匹配资源<b>内容</b>。
	/// 只搜 TextAsset（策划数据的主体）；传 <c>class</c> 可以扩大到别的类型。
	/// </summary>
	private static IResult GetTextSearch(HttpRequest request)
	{
		if (!GameFileLoader.IsLoaded)
		{
			return Results.Json(new TextSearchResultDto(0, 0, 0, false, 0, []));
		}

		string query = request.Query["q"].ToString();
		string? className = request.Query["class"].ToString() is { Length: > 0 } value ? value : null;
		return Results.Json(TextSearch.Search(query, className));
	}

	/// <summary>
	/// 还原资源所在的组件层级树。只有 GameObject / 组件类资源有树，
	/// 其它类型返回 204（前端据此不显示「层级」标签）。
	/// </summary>
	private static IResult GetAssetTree(HttpRequest request)
	{
		if (!TryGetAsset(request, out IUnityObjectBase? asset))
		{
			return Results.NotFound("找不到资源。");
		}
		ComponentTreeDto? tree = ComponentTreeBuilder.Build(asset);
		return tree is null ? Results.NoContent() : Results.Json(tree);
	}

	/// <summary>查询有哪些资源直接引用了这个资源；索引未建好时返回进度。</summary>
	private static IResult GetAssetReferrers(HttpRequest request)
	{
		if (!TryGetAsset(request, out IUnityObjectBase? asset))
		{
			return Results.NotFound(new { error = "找不到资源。" });
		}
		int limit = Math.Clamp(ParseInt(request.Query["limit"], 200), 1, 1000);
		return Results.Json(ReferenceIndex.GetReferrers(asset, limit));
	}

	/// <summary>
	/// 把 MonoBehaviour 的字段值解码成结构化列表。不是 MonoBehaviour 时返回
	/// IsAvailable=false 而不是 404——前端据此显示「这里没有脚本字段」比报错友好。
	/// </summary>
	private static IResult GetAssetFields(HttpRequest request)
	{
		if (!TryGetAsset(request, out IUnityObjectBase? asset))
		{
			return Results.NotFound("找不到资源。");
		}
		return Results.Json(MonoBehaviourFields.Decode(asset));
	}

	#endregion

	#region 二进制预览

	private enum AssetKind
	{
		Image,
		Audio,
		Model,
		Font,
		Video,
		Binary,
	}

	private static IResult ServeAssetBytes(HttpRequest request, AssetKind kind)
	{
		if (!TryGetAsset(request, out IUnityObjectBase? asset))
		{
			return Results.NotFound("找不到资源。");
		}

		switch (kind)
		{
			case AssetKind.Image:
				{
					ImageExportFormat format = ImageExportFormat.Png;
					string? extension = request.Query["ext"];
					if (extension is not null && ImageExportFormat.TryGetFromExtension(extension, out ImageExportFormat parsed))
					{
						format = parsed;
					}
					byte[]? bytes = AssetProbe.GetImageBytes(asset, format);
					return bytes is null
						? Results.NotFound("图片无法解码。")
						: Results.Bytes(bytes, $"image/{format.GetFileExtension()}");
				}

			case AssetKind.Audio:
				{
					(byte[] Data, string Mime)? result = AssetProbe.GetAudioBytes(asset, request.Query["ext"]);
					return result is null ? Results.NotFound("音频无法解码。") : Results.Bytes(result.Value.Data, result.Value.Mime);
				}

			case AssetKind.Model:
				{
					byte[]? bytes = AssetProbe.GetModelBytes(asset);
					return bytes is null
						? Results.NotFound("模型无法解码。")
						: Results.Bytes(bytes, "model/gltf-binary", "model.glb");
				}

			case AssetKind.Font:
				{
					(byte[] Data, string Mime)? result = AssetProbe.GetFontBytes(asset);
					return result is null
						? Results.NotFound("字体无法读取。")
						: Results.Bytes(result.Value.Data, result.Value.Mime, $"{asset.GetBestName()}");
				}

			case AssetKind.Video:
				{
					(byte[] Data, string Mime)? result = AssetProbe.GetVideoBytes(asset);
					return result is null ? Results.NotFound("视频无法读取。") : Results.Bytes(result.Value.Data, result.Value.Mime);
				}

			case AssetKind.Binary:
				{
					(byte[] Data, string Mime)? result = AssetProbe.GetRawBytes(asset);
					return result is null ? Results.NotFound("该资源没有原始数据。") : Results.Bytes(result.Value.Data, result.Value.Mime);
				}

			default:
				return Results.BadRequest();
		}
	}

	#endregion

	#region 单资源导出

	/// <summary>
	/// 右键「导出这一个」：把单个资源写成一个文件放进用户选的目录。
	///
	/// <para><b>不删除任何东西。</b>只新建一个文件；目录不存在才创建。
	/// 早期版本会 <c>Directory.Delete(target, true)</c> 清空目标目录——
	/// 用户选了桌面就清空了桌面，不可恢复。现在：目录已存在就原样用，
	/// 同名文件加序号后缀，危险目录（盘符根/桌面/用户主目录/系统目录）直接拒绝。</para>
	/// </summary>
	private static IResult ExportSingleAsset(ExportSingleRequest body)
	{
		GameData? gameData = AppState.LoadedGameData;
		if (gameData is null)
		{
			return Results.BadRequest(new { error = "还没有导入任何游戏。" });
		}

		IUnityObjectBase? asset = AssetProbe.FindAsset(body.Path, body.PathId);
		if (asset is null)
		{
			return Results.NotFound(new { error = "找不到这个资源。" });
		}

		string? output = body.OutputPath;
		if (string.IsNullOrWhiteSpace(output))
		{
			// 没给目录就让用户选：桌面窗口弹系统框，浏览器模式返回 unsupported。
			DialogResultDto dialog = DialogService.PickOutputFolder(LocalizedText.Get("dialog.pickOutput"));
			if (dialog.Canceled)
			{
				return Results.BadRequest(new { error = "已取消。" });
			}
			if (dialog.Unsupported || dialog.Paths.Count == 0)
			{
				return Results.BadRequest(new { error = "无法弹出目录选择框，请手动填写输出路径。" });
			}
			output = dialog.Paths[0];
		}

		try
		{
			ExportOptionsImage options = BuildImageOptions(body);
			string filePath = SingleAssetExporter.ExportFile(
				asset,
				output,
				options,
				AssetExportPlan.OriginalOnly,
				fileName: null,
				subfolder: body.Subfolder);
			return Results.Json(new ExportSingleResult(
				FilePath: filePath,
				Name: asset.GetBestName(),
				ClassName: asset.ClassName,
				Extension: Path.GetExtension(filePath).TrimStart('.')));
		}
		catch (Exception ex)
		{
			return Results.BadRequest(new { error = ex.Message });
		}
	}

	/// <summary>把请求里的格式 / 原尺寸 / 缩放翻译成导出选项。格式写错时直接报错，不静默回退。</summary>
	private static ExportOptionsImage BuildImageOptions(ExportSingleRequest body)
	{
		ImageExportFormat? format = null;
		if (!string.IsNullOrWhiteSpace(body.Format))
		{
			string raw = body.Format!.Trim().TrimStart('.').ToLowerInvariant();
			if (!ImageExportFormat.TryGetFromExtension(raw, out ImageExportFormat parsed))
			{
				throw new InvalidOperationException(
					$"不支持的图片格式：{body.Format}。可用：png / jpeg / bmp / tga / exr / hdr。");
			}
			format = parsed;
		}

		double? scale = ExportOptionsImage.ParseScale(body.Scale);
		if (!string.IsNullOrWhiteSpace(body.Scale) && scale is null)
		{
			throw new InvalidOperationException($"无法识别的缩放比例：{body.Scale}。示例：1.0、0.5、50%。");
		}

		return new ExportOptionsImage(
			Format: format,
			OriginalSize: body.OriginalSize,
			Scale: scale ?? 1.0);
	}

	#endregion

	#region 设置 / 操作 / 日志

	private static IResult GetUiText()
	{
		UiTextDto dto = new(
			Language: LocalizedText.CurrentLanguage,
			Languages: LocalizedText.Languages.Select(l => new LanguageOptionDto(l.Code, l.Name, l.Short)).ToList(),
			Strings: LocalizedText.Export());
		return Results.Json(dto);
	}

	private static IResult SetLanguage(LanguageRequest body)
	{
		LocalizedText.SetLanguage(body.Language);
		SyncAssetRipperLanguage();
		return Results.Json(new UiTextDto(
			Language: LocalizedText.CurrentLanguage,
			Languages: LocalizedText.Languages.Select(l => new LanguageOptionDto(l.Code, l.Name, l.Short)).ToList(),
			Strings: LocalizedText.Export()));
	}

	/// <summary>
	/// 在资源管理器里打开一个目录（「打开输出目录」按钮）。
	///
	/// <para><b>为什么不走窗口 IPC。</b>见注册处的注释：IPC 在某些 WebView2 上静默失联，
	/// 按钮表现为「点了没反应且没有任何日志」。HTTP 一定会有结果，失败原因能回到界面。</para>
	///
	/// <para>目标目录可能还没被创建（或 operation 回报的路径差一层），所以逐级上溯到
	/// 最近一个存在的目录，并用 <c>explorer.exe</c> 显式打开——路径里有空格或 "+"
	/// （例如 <c>Clue + Chase_3.7.1</c>）时，shell 关联那条路不可靠。</para>
	/// </summary>
	private static IResult OpenFolder(OpenFolderRequest body)
	{
		string requested = body.Path?.Trim() ?? string.Empty;
		if (requested.Length == 0)
		{
			string message = "Open folder: no path given";
			Logger.Warning(LogCategory.General, message);
			return Results.Json(new OpenFolderResultDto(false, null, message));
		}

		string? existing = FindExistingDirectory(requested);
		if (existing is null)
		{
			string message = $"Open folder '{requested}': no existing directory in its path";
			Logger.Warning(LogCategory.General, message);
			return Results.Json(new OpenFolderResultDto(false, null, message));
		}
		if (!string.Equals(existing, requested, StringComparison.OrdinalIgnoreCase))
		{
			Logger.Warning(LogCategory.General, $"Open folder '{requested}': not found, opening '{existing}' instead");
		}

		try
		{
			// 非 Windows（或策略限制）时退回 shell 关联；失败会在 catch 里变成可见的错误。
			ProcessStartInfo info = OperatingSystem.IsWindows()
				? new ProcessStartInfo("explorer.exe", $"\"{existing}\"") { UseShellExecute = true }
				: new ProcessStartInfo(existing) { UseShellExecute = true };
			using Process? process = Process.Start(info);
			if (process is null)
			{
				return Results.Json(new OpenFolderResultDto(false, existing, "explorer.exe did not start"));
			}

			// 绝不读 process.ExitCode：Explorer 是常驻进程，把请求转交给已运行的实例后
			// 新起的那个可能长时间不退出，读 ExitCode 会抛
			// InvalidOperationException("Process must exit before requested information can be determined")，
			// 于是目录明明已经打开了、界面却弹一条红色失败提示。
			// 这里只需要确认「进程起来了」——也就是窗口请求已发出。
			Logger.Info(LogCategory.General, $"Open folder '{existing}' (pid {process.Id})");
			return Results.Json(new OpenFolderResultDto(Opened: true, Path: existing, Error: null));
		}
		catch (Exception ex)
		{
			// 能走到这里才是真的失败（explorer.exe 缺失、被策略拦掉等）。
			string message = $"Open folder '{existing}' failed: {ex.GetType().Name}: {ex.Message}";
			Logger.Warning(LogCategory.General, message);
			return Results.Json(new OpenFolderResultDto(false, existing, message));
		}
	}

	/// <summary>
	/// 用系统默认浏览器打开一个外部链接（关于弹窗里的仓库地址、更新下载页）。
	///
	/// <para><b>只放行 http/https。</b>这个端点吃的是前端传来的地址，
	/// 一旦被塞进 <c>file:</c> 或 <c>javascript:</c>，就变成「替调用方碰本机」而不是「打开网页」了。
	/// 校验放在这里而不是只放前端，因为前端那层是最容易被绕过的。</para>
	/// </summary>
	private static IResult OpenUrl(OpenUrlRequest body)
	{
		string raw = body.Url?.Trim() ?? string.Empty;
		if (!Uri.TryCreate(raw, UriKind.Absolute, out Uri? uri)
			|| (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
		{
			string message = $"Open URL: rejected '{raw}' (only http/https allowed)";
			Logger.Warning(LogCategory.General, message);
			return Results.Json(new OpenUrlResult(false, null, message));
		}

		try
		{
			using Process? process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
			if (process is null)
			{
				return Results.Json(new OpenUrlResult(false, uri.AbsoluteUri, "browser did not start"));
			}

			Logger.Info(LogCategory.General, $"Open URL '{uri.AbsoluteUri}' (pid {process.Id})");
			return Results.Json(new OpenUrlResult(Opened: true, Url: uri.AbsoluteUri, Error: null));
		}
		catch (Exception ex)
		{
			string message = $"Open URL '{uri.AbsoluteUri}' failed: {ex.GetType().Name}: {ex.Message}";
			Logger.Warning(LogCategory.General, message);
			return Results.Json(new OpenUrlResult(false, uri.AbsoluteUri, message));
		}
	}

	/// <summary>从给定路径逐级上溯，返回第一个真实存在的目录。</summary>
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
			Logger.Warning(LogCategory.General, $"Cannot resolve directory '{path}': {ex.Message}");
		}
		return null;
	}

	/// <summary>
	/// 把界面语言同步给 AssetRipper 自己的本地化，让导出日志也用同一种语言。
	/// 界面语言在启动时是按系统语言定的，所以初始值也要走这里，而不是等用户点切换。
	/// </summary>
	internal static void SyncAssetRipperLanguage()
	{
		AssetRipper.GUI.Localizations.Localization.LoadLanguage(LocalizedText.CurrentLanguage);
	}

	private static IResult UpdateSettings(SettingsUpdateRequest body)
	{
		string? error = SettingsService.Update(body.Values ?? new Dictionary<string, string?>());
			if (error is null)
			{
				return Results.Json(SettingsService.Get());
			}
			// 设置被锁是因为已经导入资源（状态冲突），不是请求格式有问题；
			// 409 让调用方能区分「改个值重试」和「先重置再改」。
			return SettingsService.IsLocked
				? Results.Conflict(new { error })
				: Results.BadRequest(new { error });
		}

	private static IResult StartLoad(LoadRequest body)
	{
		if (OperationService.Instance.IsBusy)
		{
			return Results.Conflict(new { error = "已有任务在运行。" });
		}
		if (!OperationService.Instance.StartLoad(
				body.Paths ?? [],
				body.DummyAssemblyDirectory,
				out string? error))
		{
			return Results.BadRequest(new { error });
		}
		return Results.Json(OperationService.Instance.Current);
	}

	private static IResult StartExport(ExportRequest body)
	{
		if (OperationService.Instance.IsBusy)
		{
			return Results.Conflict(new { error = "已有任务在运行。" });
		}
		if (!OperationService.Instance.StartExport(
				body.OutputPath ?? string.Empty,
				body.CreateSubfolder,
				body.Only,
				body.Strict,
				body.RawContent,
				out string? error))
		{
			return Results.BadRequest(new { error });
		}
		return Results.Json(OperationService.Instance.Current);
	}

	/// <summary>
	/// 导出后的精简诊断。健康检查在请求时计算，这样摘要始终反映当前加载的资源；
	/// 它只扫描一次并在界面上与导出统计一起展示，不生成额外报告文件。
	/// </summary>
	private static IResult GetExportSummary()
	{
		OperationDto? operation = OperationService.Instance.Current;
		if (operation is null || operation.Kind != "export")
		{
			return Results.NotFound(new { error = "还没有导出记录。" });
		}

		ExportDiagnosticsSnapshot snapshot = ExportDiagnostics.Last;
		HealthReportDto health = ProjectHealth.Check();
		StatsDto stats = AssetCatalog.GetStats();
		ExportSummaryDto summary = new(
			operation.State,
			operation.OutputPath,
			operation.Error,
			snapshot.FinishedAt,
			new ShaderExportSummaryDto(
				snapshot.Shader.Calls,
				snapshot.Shader.FullDecompiled,
				snapshot.Shader.GlslFallback,
				snapshot.Shader.DisassemblyFallback,
				snapshot.Shader.NullModel,
				snapshot.Shader.Threw),
			snapshot.FallbackMaterials,
			snapshot.ScriptStubsTotal,
			snapshot.ScriptStubsWithFields,
			snapshot.PackagedDllsRemoved,
			snapshot.PackagedDllsKept,
			snapshot.PackagedDependencies,
			new LenientReadSummaryDto(snapshot.MonoAttempts, snapshot.MonoSucceeded, snapshot.MonoFailed),
			new LenientReadSummaryDto(snapshot.TypeTreeAttempts, snapshot.TypeTreeRecovered, snapshot.TypeTreeFailed),
			snapshot.DedupGroups,
			snapshot.DedupRemoved,
			stats.FailedFiles,
			health);
		return Results.Json(summary);
	}

	private static IResult GetLog(HttpRequest request)
	{
		if (request.Query.ContainsKey("since"))
		{
			long since = ParseLong(request.Query["since"], 0);
			int limit = Math.Clamp(ParseInt(request.Query["limit"], 500), 1, 2000);
			(IReadOnlyList<LogEntryDto> items, long lastSeq) = LogService.Instance.Since(since, limit);
			return Results.Json(new { items, lastSeq });
		}
		else
		{
			int tail = Math.Clamp(ParseInt(request.Query["tail"], 300), 1, 2000);
			IReadOnlyList<LogEntryDto> items = LogService.Instance.Tail(tail);
			return Results.Json(new { items, lastSeq = LogService.Instance.Since(long.MaxValue, 0).LastSeq });
		}
	}

	#endregion

	#region 参数解析

	private static bool TryGetAsset(HttpRequest request, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IUnityObjectBase? asset)
	{
		asset = null;
		string? path = request.Query["path"];
		if (string.IsNullOrEmpty(path) || !long.TryParse(request.Query["pathId"], out long pathId))
		{
			return false;
		}
		asset = AssetProbe.FindAsset(path, pathId);
		return asset is not null;
	}

	private static int ParseInt(string? value, int fallback)
		=> int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsed) ? parsed : fallback;

	private static long ParseLong(string? value, long fallback)
		=> long.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long parsed) ? parsed : fallback;

	#endregion
}
