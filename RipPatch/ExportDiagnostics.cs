using RipPatch.Patches;
using RipPatch.Shader.AssetRipper.Export.Modules.Shaders.Exporters;

namespace RipPatch;

/// <summary>一次导出结束时抓取的诊断快照。数值只服务于导出后的简短反馈。</summary>
internal sealed record ExportDiagnosticsSnapshot(
	string? OutputPath,
	DateTimeOffset? FinishedAt,
	ShaderRipperExporter.ShaderExportStats Shader,
	int MonoAttempts,
	int MonoSucceeded,
	int MonoFailed,
	int TypeTreeAttempts,
	int TypeTreeRecovered,
	int TypeTreeFailed,
	int DedupGroups,
	int DedupRemoved,
	int FallbackMaterials,
	int ScriptStubsWithFields,
	int ScriptStubsTotal,
	int PackagedDllsRemoved,
	int PackagedDllsKept,
	IReadOnlyList<string> PackagedDependencies);

/// <summary>
/// 导出诊断的进程内暂存。导出结束后由 <see cref="ExportDiagnosticsPatch"/> 填写，
/// 前端通过 /api/export/summary 读取最后一份，避免每次导出都要翻日志。
/// </summary>
internal static class ExportDiagnostics
{
	private static readonly object Lock = new();
	private static ExportDiagnosticsSnapshot _last = Empty(null);

	public static ExportDiagnosticsSnapshot Last
	{
		get
		{
			lock (Lock)
			{
				return _last;
			}
		}
	}

	public static void Begin(string? outputPath)
	{
		// 这些计数器是进程级的；每次导出前清空，避免上一次导出的数字混进来。
		ShaderRipperExporter.ResetStats();
		MonoBehaviourReadPatch.ResetLenientStats();
		TypeTreeReadPatch.ResetLenientStats();
		AssetDeduplicationPatch.ResetStats();
		NativePluginsPatch.ResetForExport();
		lock (Lock)
		{
			_last = Empty(outputPath);
		}
	}

	public static void Finish(
		string? outputPath,
		int fallbackMaterials = 0,
		int scriptStubsWithFields = 0,
		int scriptStubsTotal = 0)
	{
		ShaderRipperExporter.ShaderExportStats shader = ShaderRipperExporter.GetStats();
		(int monoAttempts, int monoSucceeded, int monoFailed) = MonoBehaviourReadPatch.LenientStats;
		(int treeAttempts, int treeRecovered, int treeFailed) = TypeTreeReadPatch.LenientStats;
		(int dedupGroups, int dedupRemoved) = AssetDeduplicationPatch.Stats;
		string[] packages = NativePluginsPatch.PendingPackages
			.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
			.Select(pair => string.IsNullOrEmpty(pair.Value) ? pair.Key : $"{pair.Key}@{pair.Value}")
			.ToArray();

		lock (Lock)
		{
			_last = new ExportDiagnosticsSnapshot(
				outputPath,
				DateTimeOffset.Now,
				shader,
				monoAttempts,
				monoSucceeded,
				monoFailed,
				treeAttempts,
				treeRecovered,
				treeFailed,
				dedupGroups,
				dedupRemoved,
				fallbackMaterials,
				scriptStubsWithFields,
				scriptStubsTotal,
				NativePluginsPatch.LastDllsRemoved,
				NativePluginsPatch.LastDllsKept,
				packages);
		}
	}

	private static ExportDiagnosticsSnapshot Empty(string? outputPath) => new(
		outputPath,
		null,
		new ShaderRipperExporter.ShaderExportStats(0, 0, 0, 0, 0, 0),
		0, 0, 0,
		0, 0, 0,
		0, 0,
		0,
		0, 0,
		0, 0,
		[]);
}
