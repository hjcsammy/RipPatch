using AssetRipper.Export.UnityProjects;
using AssetRipper.Import.Logging;
using AssetRipper.IO.Files;
using AssetRipper.Processing;
using RipPatch.Patching;

namespace RipPatch.Patches;

/// <summary>
/// 每次 Unity 工程导出前后抓一份简短诊断；同时是回退材质、TypeTree 脚本桩的
/// 统一后处理入口。所有增强都只写导出结果，失败时记录日志，不改变导出本身的成败。
/// </summary>
internal static class ExportDiagnosticsPatch
{
	[PatchMethod(typeof(ExportHandler), nameof(ExportHandler.Export),
		PatchType = PatchType.Prefix, Priority = HarmonyLib.Priority.High)]
	public static void BeginExport(GameData gameData, string outputPath, FileSystem fileSystem)
	{
		ExportDiagnostics.Begin(outputPath);
	}

	[PatchMethod(typeof(ExportHandler), nameof(ExportHandler.Export),
		PatchType = PatchType.Postfix, Priority = HarmonyLib.Priority.Low)]
	public static void FinishExport(GameData gameData, string outputPath, FileSystem fileSystem)
	{
		int fallbackMaterials = 0;
		int stubTotal = 0;
		int stubsWithFields = 0;

		try
		{
			fallbackMaterials = MaterialFallbackPostProcessor.Run(outputPath);
		}
		catch (Exception ex)
		{
			Logger.Warning(LogCategory.Export, $"[Fallback] post-export failed: {ex.GetType().Name}: {ex.Message}");
		}

		try
		{
			(stubTotal, stubsWithFields) = TypeTreeStubPostProcessor.Run(gameData, outputPath);
		}
		catch (Exception ex)
		{
			Logger.Warning(LogCategory.Export, $"[TypeTreeStub] post-export failed: {ex.GetType().Name}: {ex.Message}");
		}

		string projectRoot = Path.Combine(outputPath, "ExportedProject");
		string finishedPath = Directory.Exists(projectRoot) ? projectRoot : outputPath;
		ExportDiagnostics.Finish(finishedPath, fallbackMaterials, stubsWithFields, stubTotal);
	}
}
