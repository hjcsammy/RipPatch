using AssetRipper.Export.Configuration;
using AssetRipper.Export.PrimaryContent;
using AssetRipper.SourceGenerated.Classes.ClassID_115;
using AssetRipper.GUI.Web;
using AssetRipper.Import.Logging;
using AssetRipper.IO.Files;
using AssetRipper.Processing;
using RipPatch;
using System.Globalization;
using System.Text.RegularExpressions;

namespace RipPatch.Api;

/// <summary>
/// 长任务（导入 / 导出）的后台执行器。
///
/// <para><b>为什么要自己管线程。</b>AssetRipper 的导出是同步阻塞调用，且进度只通过
/// <see cref="LogCategory.ExportProgress"/> 的日志行体现（形如 <c>(12/340) Exporting 'xxx'</c>）。
/// 这里把调用放到后台任务，同时解析那些日志行折算成百分比，前端就能画出真正的进度条，
/// 而不是一个转圈。</para>
/// </summary>
internal sealed partial class OperationService : ILogger
{
	public static OperationService Instance { get; } = new();

	private readonly object _lock = new();
	private OperationDto? _current;
	private CancellationTokenSource? _cts;

	[GeneratedRegex(@"\((\d+)/(\d+)\)", RegexOptions.CultureInvariant)]
	private static partial Regex ProgressPattern();

	public void Attach() => Logger.Add(this);
	public void Detach() => Logger.Remove(this);

	public OperationDto? Current
	{
		get
		{
			lock (_lock)
			{
				return _current;
			}
		}
	}

	public bool IsBusy => Current is { State: "running" };

	/// <summary>
	/// 最近一次导出实际写出的目录；从没导出过为 null。
	///
	/// <para>「打开输出目录」按钮的目标不能只存在前端内存里：界面刷新或状态重建后
	/// 那个值就没了，按钮会变成静默无操作。这里留一份后端状态，随 /api/status 下发。</para>
	/// </summary>
	public string? LastExportPath { get; private set; }

	/// <summary>启动导入。返回 false 表示已有任务在跑。</summary>
	public bool StartLoad(string[] paths, out string? error)
		=> StartLoad(paths, dummyAssemblyDirectory: null, out error);

	/// <summary>启动导入；<paramref name="dummyAssemblyDirectory"/> 为可选的用户脚本程序集目录。</summary>
	public bool StartLoad(string[] paths, string? dummyAssemblyDirectory, out string? error)
	{
		error = null;
		if (paths.Length == 0)
		{
			error = "没有提供路径。";
			return false;
		}
		foreach (string path in paths)
		{
			if (!Directory.Exists(path) && !File.Exists(path))
			{
				error = $"路径不存在：{path}";
				return false;
			}
		}
		if (!string.IsNullOrWhiteSpace(dummyAssemblyDirectory))
		{
			try
			{
				dummyAssemblyDirectory = Path.GetFullPath(dummyAssemblyDirectory);
			}
			catch (Exception)
			{
				error = $"脚本程序集目录无效：{dummyAssemblyDirectory}";
				return false;
			}
			if (!Directory.Exists(dummyAssemblyDirectory))
			{
				error = $"脚本程序集目录不存在：{dummyAssemblyDirectory}";
				return false;
			}
			if (!Directory.EnumerateFiles(dummyAssemblyDirectory, "*.dll", SearchOption.TopDirectoryOnly).Any())
			{
				error = $"脚本程序集目录顶层没有 DLL 文件：{dummyAssemblyDirectory}";
				return false;
			}
		}
		else
		{
			dummyAssemblyDirectory = null;
		}

		return Start("load", "正在导入", () =>
		{
			string? previousDummyDirectory = AppState.DummyAssemblyDirectory;
			AppState.DummyAssemblyDirectory = dummyAssemblyDirectory;
			try
			{
				GameFileLoader.Headless = false;
				GameFileLoader.LoadAndProcess(paths);
				AssetCatalog.Invalidate();
				return null;
			}
			finally
			{
				AppState.DummyAssemblyDirectory = previousDummyDirectory;
			}
		});
	}

	public bool StartExport(string outputPath, bool createSubfolder, out string? error)
		=> StartExport(outputPath, createSubfolder, only: null, strict: false, out error);

	/// <summary>
	/// 整包导出，可选按类名筛选。
	/// </summary>
	/// <param name="only">类名筛选（逗号分隔、支持 <c>*</c>）；null/空 = 导出全部。</param>
	/// <param name="strict">配合 <paramref name="only"/>：不跟依赖。</param>
	public bool StartExport(string outputPath, bool createSubfolder, string? only, bool strict, out string? error)
		=> StartExport(outputPath, createSubfolder, only, strict, rawContent: false, out error);

	/// <summary>
	/// 整包导出，可选按类名筛选。
	/// </summary>
	/// <param name="only">类名筛选（逗号分隔、支持 <c>*</c>）；null/空 = 导出全部。</param>
	/// <param name="strict">配合 <paramref name="only"/>：不跟依赖。</param>
	/// <param name="rawContent">
	/// true = <b>只导出资源文件</b>，不生成 Unity 工程。
	/// 走的是上游的 <c>PrimaryContentExporter</c>：图片 png、模型 glb、音频 wav、
	/// 脚本 cs、文本 txt，各按类型摆在输出目录下。没有 Assets/ ProjectSettings/
	/// Packages/ 这些工程结构，Unity 打不开，但可以直接拿去用。
	/// </param>
	public bool StartExport(string outputPath, bool createSubfolder, string? only, bool strict, bool rawContent, out string? error)
	{
		error = null;
		if (string.IsNullOrWhiteSpace(outputPath))
		{
			error = "没有提供输出目录。";
			return false;
		}
		if (!GameFileLoader.IsLoaded)
		{
			error = "还没有导入任何文件。";
			return false;
		}

		string trimmedOutput = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputPath));
		string target = createSubfolder
			? Path.Combine(trimmedOutput, $"{BuildSubfolderPrefix(trimmedOutput)}_{DateTime.Now:yyyyMMdd_HHmmss}")
			: trimmedOutput;

		// 整包导出会先清空目标目录，且删除不可恢复（不进回收站）。
		// 必须挡住「桌面 / 用户目录 / 盘符根」这类明显不该被清空的位置。
		// 勾了「时间戳子文件夹」时，真正被清空的是那个子目录，所以检查它也检查实际目标。
		if (ExportPathGuard.Check(target) is { } refusal)
		{
			error = refusal;
			return false;
		}
		if (createSubfolder && (ExportPathGuard.Check(trimmedOutput) is { } parentRefusal))
		{
			error = parentRefusal;
			return false;
		}

		// 按类名筛选：复用命令行的 AssetFilter + AssetTypeFilterPatch，
		// 两条路径共用同一套匹配与依赖展开逻辑。
		AppState.AssetFilter? filter = null;
		if (!string.IsNullOrWhiteSpace(only))
		{
			filter = AppState.AssetFilter.Parse(only);
			if (filter is null)
			{
				error = $"筛选条件无法解析：{only}";
				return false;
			}
		}

		string title = rawContent
			? (filter is null ? "正在导出资源" : $"正在导出资源（筛选：{only}）")
			: (filter is null ? "正在导出" : $"正在导出（筛选：{only}）");

		return Start("export", title, () =>
		{
			// 原始资源导出不会经过 ExportHandler.Export；先在这里重置一次，
			// 保证导出摘要不会残留上一次工程导出的数字。
			ExportDiagnostics.Begin(target);

			// 过滤器只在这次导出期间有效，导完（无论成败）都要还原，
			// 否则会影响下一次不带筛选的导出。
			AppState.AssetFilter? previousFilter = AppState.CommandLineFilter;
			bool previousStrict = AppState.StrictOnly;
			try
			{
				AppState.CommandLineFilter = filter;
				AppState.StrictOnly = strict;

				if (rawContent)
				{
					ExportRawContent(target, includeScripts: false);
					ExportDiagnostics.Finish(target);
				}
				else
				{
					GameFileLoader.ExportUnityProject(target).GetAwaiter().GetResult();
				}
			}
			finally
			{
				AppState.CommandLineFilter = previousFilter;
				AppState.StrictOnly = previousStrict;
			}

			if (rawContent)
			{
				// 资源直出没有 ExportedProject 一层，输出目录本身就是结果。
				return target;
			}

			// 上游真正的工程根是 <target>\ExportedProject（CoreConfiguration.ProjectRootPath）。
			// 「打开输出目录」要打开的是用户能直接看到 Assets 的那一层，所以优先返回它；
			// 若该层尚未创建（导出提前返回等），退回 target 本身。
			string projectRoot = Path.Join(target, "ExportedProject");
			return Directory.Exists(projectRoot) ? projectRoot : target;
		});
	}

	/// <summary>
	/// 只导出资源文件，不生成 Unity 工程。
	///
	/// <para>用的是上游的 <c>PrimaryContentExporter</c>：按 ContentExtractor 逐类产出
	/// png / glb / wav / txt 等裸文件。没有 ProjectSettings、Packages、.meta。</para>
	///
	/// <para><b>输出里的 Assets 是什么。</b>它不是 Unity 的工程目录，而是资源按类名
	/// 分的桶（<c>Assets/Texture2D/</c>、<c>Assets/Mesh/</c>…），这就是「按类型分目录」。
	/// 名字沿用上游的 <c>GetBestDirectory()</c>，不另造一套。</para>
	///
	/// <param name="includeScripts">
	/// 是否连脚本一起导。脚本会额外产出 <c>Scripts/</c>（反编译出的 .cs，动辄上万个）
	/// 和 <c>Assemblies/</c>（原始 dll）。只要美术/策划素材时关掉它，
	/// 输出就只有图片、模型、音频、文本，体积和时间都小一个量级。
	/// </param>
	/// </summary>
	private static void ExportRawContent(string target, bool includeScripts)
	{
		if (Directory.Exists(target))
		{
			Logger.Info(LogCategory.Export, $"Clearing export directory '{target}'...");
			Directory.Delete(target, true);
		}
		Directory.CreateDirectory(target);

		FullConfiguration settings = GameFileLoader.Settings;
		// PrimaryContentExporter 会用 ExportRootPath 决定落在哪儿；
		// 上游的 GUI 路径里也是先赋这个值再导出，行为保持一致。
		settings.ExportRootPath = target;

		GameData gameData = AppState.LoadedGameData
			?? throw new InvalidOperationException("还没有导入任何文件。");

		PrimaryContentExporter exporter = PrimaryContentExporter.CreateDefault(gameData, settings);
		if (!includeScripts)
		{
			// 覆盖掉默认的 ScriptContentExtractor：Monoscript 交给「空导出器」，
			// 既不反编译也不产出 Scripts/ 与 Assemblies/ 两个大目录。
			exporter.RegisterHandler<IMonoScript>(EmptyContentExtractor.Instance);
			Logger.Info(LogCategory.Export, "Skipping scripts (raw asset export without scripts).");
		}

		Logger.Info(LogCategory.Export, $"Exporting raw assets to '{target}'...");
		exporter.Export(GameFileLoader.GameBundle, settings, LocalFileSystem.Instance);
		Logger.Info(LogCategory.Export, "Finished exporting raw assets.");
	}

	/// <summary>
	/// 时间戳子文件夹的名字前缀。
	///
	/// <para><b>为什么要看父目录名。</b>以前固定叫 <c>AssetRipper_export_</c>，
	/// 用户填了一个已经叫 <c>ExportedProject</c> 的目录再勾上这一项，
	/// 就会变成 <c>ExportedProject\AssetRipper_export_20261130_194000\</c>；
	/// 更常见的是用户把工程目录本身填进来，结果导出套在自己里面
	/// （<c>ExportedProject\ExportedProject\</c>），Unity 打开时多一层，很难找。
	/// 这里让子目录沿用父目录的名字：<c>ExportedProject\ExportedProject_20261130_194000\</c>，
	/// 至少名字能对上。</para>
	/// </summary>
	private static string BuildSubfolderPrefix(string parentDirectory)
	{
		const string DefaultPrefix = "AssetRipper_export";

		string? parentName = Path.GetFileName(parentDirectory);
		if (string.IsNullOrWhiteSpace(parentName))
		{
			return DefaultPrefix; // 父目录是盘符根之类，没有名字可用
		}

		foreach (char invalid in Path.GetInvalidFileNameChars())
		{
			parentName = parentName.Replace(invalid, '_');
		}

		parentName = parentName.Trim().TrimEnd('.');
		if (parentName.Length == 0)
		{
			return DefaultPrefix;
		}
		if (parentName.Length > 80)
		{
			parentName = parentName[..80];
		}
		return parentName;
	}

	private bool Start(string kind, string title, Func<string?> body)
	{
		lock (_lock)
		{
			if (_current is { State: "running" })
			{
				return false;
			}

			_cts = new CancellationTokenSource();
			_current = new OperationDto(
				Id: Guid.NewGuid().ToString("N"),
				Kind: kind,
				State: "running",
				Percent: 0,
				Message: title,
				OutputPath: null,
				Error: null,
				StartedAt: DateTime.Now.ToString("O"),
				FinishedAt: null,
				Stage: "starting");
		}

		_ = Task.Run(() =>
		{
			try
			{
				string? output = body();
				SetFinished("done", null, output);
			}
			catch (Exception ex)
			{
				Logger.Error(LogCategory.General, $"{title}失败：{ex.Message}");
				SetFinished("failed", ex.ToString(), null);
			}
		});

		return true;
	}

	private void SetFinished(string state, string? error, string? outputPath)
	{
		if (state == "done" && !string.IsNullOrWhiteSpace(outputPath))
		{
			LastExportPath = outputPath;
		}
		lock (_lock)
		{
			if (_current is not null)
			{
				_current = _current with
				{
					State = state,
					Percent = state == "done" ? 100 : _current.Percent,
					Error = error,
					OutputPath = outputPath ?? _current.OutputPath,
					FinishedAt = DateTime.Now.ToString("O"),
					Stage = state == "done" ? "done" : _current.Stage,
				};
			}
		}
	}

	/// <summary>进度日志转百分比。只在有任务运行时才解析。</summary>
	public void Log(LogType type, LogCategory category, string message)
	{
			if (message is null)
		{
			return;
		}

			// 导出进度带 (done/total)，直接换算。
			if (category == LogCategory.ExportProgress)
		{
				Match match = ProgressPattern().Match(message);
				if (!match.Success)
				{
					return;
				}
				if (!int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int done)
					|| !int.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int total)
					|| total <= 0)
				{
					return;
				}

				lock (_lock)
				{
					if (_current is { Kind: "export", State: "running" })
					{
						_current = _current with
						{
							Percent = Math.Clamp(done * 100.0 / total, 0, 99),
							Message = message,
							Stage = "exporting",
						};
					}
				}
				return;
			}

			// 导入没有自带的百分比，只能按阶段折算：上游会按顺序打印
			// 「Collecting game files… → Finished reading files → Processing… →
			// Finished processing assets」这几行，各阶段的耗时分布很不均匀。
			if (category == LogCategory.Import || category == LogCategory.Processing)
			{
				(double Percent, string Stage)? stage = ImportProgress(category, message);
				if (stage is null)
				{
					return;
				}
				lock (_lock)
				{
					if (_current is { Kind: "load", State: "running" })
					{
						// 进度只增不减，避免某个阶段的日志顺序抖动让进度条倒退。
						double next = Math.Clamp(stage.Value.Percent, _current.Percent, 99);
						_current = _current with
						{
							Percent = next,
							Message = message,
							Stage = stage.Value.Stage,
						};
					}
				}
			}
		}

		/// <summary>
		/// 把导入阶段的日志行折算成百分比 + 一个稳定的阶段键（给界面翻成本地化文案）。
		///
		/// <para>权重来自实测：读取与解包通常占大头（尤其 IL2Cpp 游戏），处理阶段次之，
		/// 收尾很快。日志匹配不到就返回 null，让上一次的进度保持不变。</para>
		/// </summary>
		private static (double Percent, string Stage)? ImportProgress(LogCategory category, string message)
		{
			if (category == LogCategory.Import)
			{
				if (message.Contains("Collecting game files", StringComparison.Ordinal)
					|| message.Contains("Collecting Streaming Assets", StringComparison.Ordinal))
				{
					return (4, "scan");
				}
				if (message.Contains("Attempting to read files", StringComparison.Ordinal)
					|| message.Contains("game structure has been found", StringComparison.Ordinal))
				{
					return (10, "scan");
				}
				if (message.Contains("scripting backend", StringComparison.Ordinal)
					|| message.Contains("found Unity version", StringComparison.Ordinal)
					|| message.Contains("assemblies", StringComparison.Ordinal))
				{
					return (25, "assemblies");
				}
				if (message.Contains("Finished reading files", StringComparison.Ordinal))
				{
					return (55, "files");
				}
				return null;
			}

			// Processing：这些行是固定顺序的，逐个抬一档，阶段统一算「处理资源」。
			if (message.Contains("Processing loaded assets", StringComparison.Ordinal)) return (58, "processing");
			if (message.Contains("Main Asset Pairing", StringComparison.Ordinal)) return (66, "processing");
			if (message.Contains("Scene Definitions", StringComparison.Ordinal)) return (72, "processing");
			if (message.Contains("AnimatorController Assets", StringComparison.Ordinal)) return (78, "processing");
			if (message.Contains("AudioMixer Assets", StringComparison.Ordinal)) return (83, "processing");
			if (message.Contains("Scriptable Object Groups", StringComparison.Ordinal)) return (87, "processing");
			if (message.Contains("Editor Format Conversion", StringComparison.Ordinal)) return (91, "processing");
			if (message.Contains("Lighting Data Assets", StringComparison.Ordinal)) return (95, "processing");
			if (message.Contains("Finished processing assets", StringComparison.Ordinal)) return (99, "processing");
			return null;
		}

	public void BlankLine(int numLines)
	{
	}
}
