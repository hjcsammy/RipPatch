using System;
using System.Collections.Generic;
using System.Linq;
using AssetRipper.Assets;
using AssetRipper.Import.Structure.Assembly;
using AssetRipper.Import.Structure.Assembly.Serializable;
using AssetRipper.IO.Files;
using AssetRipper.Processing.Prefabs;
using AssetRipper.SourceGenerated.Classes.ClassID_1;
using AssetRipper.SourceGenerated.Classes.ClassID_21;
using AssetRipper.SourceGenerated.Classes.ClassID_114;
using AssetRipper.SourceGenerated.Classes.ClassID_48;
using AssetRipper.SourceGenerated.Extensions;
using RipPatch.Shader.AssetRipper.Export.Modules.Shaders.Exporters;

namespace RipPatch.Api;

/// <summary>
/// 导出前的工程健康检查。
///
/// <para><b>为什么需要它。</b>导出完成不等于能用。常见情况是：工程能在 Unity 里打开，
/// 但 Prefab 里一堆 Missing（脚本类解析不出来）、UI 显示空白、材质是粉红。
/// 用户导完 15 分钟才发现问题，却不知道坏在哪、坏多少。这里在导出前就把问题量化出来。</para>
///
/// <para><b>检查什么。</b>只做能确定判断的，不猜：</para>
/// <list type="bullet">
/// <item>MonoBehaviour 的脚本类能否解析（解析不出来 = Unity 里变 Missing）</item>
/// <item>脚本字段是否为空（元数据加密的典型表现）</item>
/// <item>GameObject 是否缺少组件（结构损坏）</item>
/// </list>
/// </summary>
internal static class ProjectHealth
{
	/// <summary>扫描上限。几万个资源逐个反射很慢，抽样足够反映整体状况。</summary>
	private const int MaxScan = 20000;

	private static readonly object CacheLock = new();
	private static int _cacheVersion = -1;
	private static HealthReportDto? _cacheQuick;
	private static HealthReportDto? _cacheFull;

	/// <param name="includeShaderQuality">
	/// 是否调用 ShaderRipper 反编译材质用到的 Shader。这个过程在大工程上较慢，
	/// 所以默认只做脚本/结构/缺 Shader/断引用的快速检查。
	/// </param>
	public static HealthReportDto Check(bool includeShaderQuality = false)
	{
		int version = AssetCatalog.Version;
		lock (CacheLock)
		{
			if (_cacheVersion == version)
			{
				if (_cacheFull is not null)
				{
					return _cacheFull;
				}
				if (!includeShaderQuality && _cacheQuick is not null)
				{
					return _cacheQuick;
				}
			}
		}

		HealthReportDto report = Compute(includeShaderQuality);
		lock (CacheLock)
		{
			if (_cacheVersion != version)
			{
				_cacheVersion = version;
				_cacheQuick = null;
				_cacheFull = null;
			}
			if (includeShaderQuality)
			{
				_cacheFull = report;
			}
			else
			{
				_cacheQuick = report;
			}
		}
		return report;
	}

	private static HealthReportDto Compute(bool includeShaderQuality)
	{
		List<IUnityObjectBase> assets;
		List<IUnityObjectBase> allAssets;
		bool sampled;
		try
		{
			allAssets = AssetProbe.EnumerateAssets().ToList();
			sampled = allAssets.Count > MaxScan;
			assets = sampled ? allAssets.Take(MaxScan).ToList() : allAssets;
		}
		catch (Exception ex)
		{
			return new HealthReportDto(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, false, false, new[]
			{
				new HealthIssueDto("error", "无法读取资源", ex.Message, 0),
			});
		}

		int monoCount = 0;
		int monoResolved = 0;
		int monoEmptyFields = 0;
		int prefabCount = 0;
		int goWithoutComponents = 0;
		int brokenReferences = 0;
		int materialCount = 0;
		int materialsMissingShader = 0;
		int materialsDegradedShader = 0;
		int shaderCount = 0;
		HashSet<IShader> referencedShaders = new(ReferenceEqualityComparer.Instance);
		Dictionary<IShader, bool> shaderQuality = new(ReferenceEqualityComparer.Instance);
		HashSet<IShader> degradedShaders = new(ReferenceEqualityComparer.Instance);

		bool IsFullyDecompiled(IShader shader)
		{
			if (shaderQuality.TryGetValue(shader, out bool cached))
			{
				return cached;
			}
			bool full = false;
			try
			{
				// 引擎内置 Shader（Default Resources / unity_builtin_extra）不需要也不可能
				// 按游戏资源反编译；它们本来就能被 Unity 识别。
				if (SpecialFileNames.IsDefaultResourceOrBuiltinExtra(shader.Collection.Name))
				{
					full = true;
				}
				else
				{
					full = ShaderRipperExporter.TryDecompileForHealth(shader, out bool fullDecompile)
						&& fullDecompile;
				}
			}
			catch
			{
				// 单个 Shader 反编译失败时按降级处理，不让健康检查中断。
			}
			shaderQuality[shader] = full;
			if (!full)
			{
				degradedShaders.Add(shader);
			}
			return full;
		}

		foreach (IUnityObjectBase asset in assets)
		{
			try
			{
				if (asset is IMonoBehaviour mono)
				{
					monoCount++;
					SerializableStructure? structure = mono.LoadStructure();
					if (structure is not null)
					{
						monoResolved++;
						if (structure.Fields is null or { Length: 0 })
						{
							monoEmptyFields++;
						}
					}
					// structure 为 null 时脚本类解析失败：Unity 里会显示成 Missing (Mono Script)
				}
				else if (asset is IGameObject gameObject)
				{
					// 一个正常的 GameObject 至少有 Transform
					if (!gameObject.GetComponentAccessList().Any())
					{
						goWithoutComponents++;
					}
				}
				else if (asset is PrefabHierarchyObject)
				{
					prefabCount++;
				}

				if (asset is IMaterial material)
				{
					materialCount++;
					IShader? shader = null;
					try
					{
						shader = material.Shader_C21P;
					}
					catch
					{
						// 坏掉的材质按缺少 Shader 处理。
					}
					if (shader is null)
					{
						materialsMissingShader++;
					}
					else
					{
						referencedShaders.Add(shader);
						if (includeShaderQuality && !IsFullyDecompiled(shader))
						{
							materialsDegradedShader++;
						}
					}
				}

				if (asset is IGameObject or IMonoBehaviour or IMaterial)
				{
					brokenReferences += PPtrCollector.CountUnresolvedReferences(asset);
				}
			}
			catch
			{
				// 单个资源异常不该中断整个检查
			}
		}

		int monoMissing = monoCount - monoResolved;
		shaderCount = referencedShaders.Count;
		if (sampled)
		{
			// Prefab 根是轻量的合成资源，计数不受脚本/字段抽样影响，单独从全量列表统计。
			prefabCount = allAssets.Count(a => a is PrefabHierarchyObject);
		}
		List<HealthIssueDto> issues = new();

		// 判定规则要保守：只有确实异常才报，避免「什么都报 red」让用户脱敏。
		if (monoCount > 0 && monoMissing > 0)
		{
			double ratio = (double)monoMissing / monoCount;
			string severity = ratio > 0.5 ? "error" : "warning";
			issues.Add(new HealthIssueDto(
				severity,
				"脚本类无法解析",
				ratio > 0.5
					? $"超过一半的 MonoBehaviour（{monoMissing}/{monoCount}）解析不出脚本类。最常见的原因是 IL2CPP 元数据被加密：导出后 Prefab 里的组件会全部变成 Missing，UI 显示不出来。"
					: $"有 {monoMissing}/{monoCount} 个 MonoBehaviour 解析不出脚本类，导出后这些组件会变成 Missing。",
				monoMissing));
		}

		if (monoEmptyFields > 0)
		{
			issues.Add(new HealthIssueDto(
				monoEmptyFields > monoResolved / 2 ? "error" : "warning",
				"脚本字段为空",
				$"{monoEmptyFields} 个 MonoBehaviour 虽然解析出了脚本类，但字段列表是空的。这通常说明 TypeTree 与脚本结构对不上，导出的组件参数（颜色、文本、Sprite 引用）会丢失。",
				monoEmptyFields));
		}

		if (goWithoutComponents > 0)
		{
			issues.Add(new HealthIssueDto(
				"warning",
				"GameObject 缺少组件",
				$"{goWithoutComponents} 个 GameObject 连 Transform 都没有。这类节点导出后层级关系会断开。",
				goWithoutComponents));
		}

		if (materialCount > 0 && materialsMissingShader > 0)
		{
			issues.Add(new HealthIssueDto(
				"error",
				"材质缺少 Shader",
				$"{materialsMissingShader}/{materialCount} 个材质找不到可解析的 Shader，导出后这些材质无法正常渲染。",
				materialsMissingShader));
		}

		if (includeShaderQuality && materialsDegradedShader > 0)
		{
			issues.Add(new HealthIssueDto(
				"warning",
				"Shader 反编译失败或降级",
				$"{materialsDegradedShader}/{materialCount} 个材质使用的 Shader 没能完整反编译（{degradedShaders.Count} 个 Shader）。导出时这些材质会生成回退材质，原材质与 Shader 仍保留。",
				materialsDegradedShader));
		}

		if (brokenReferences > 0)
		{
			issues.Add(new HealthIssueDto(
				"warning",
				"存在无法解析的引用",
				$"扫描范围内共有 {brokenReferences} 个非空 PPtr 指向不存在的资源，这些引用在导出后可能变成 Missing。",
				brokenReferences));
		}

		if (issues.Count == 0)
		{
			issues.Add(new HealthIssueDto(
				"ok",
				"未发现结构性问题",
				$"扫描了 {assets.Count} 个资源，脚本与层级结构看起来正常。",
				0));
		}

		return new HealthReportDto(
			assets.Count,
			monoCount,
			monoResolved,
			monoMissing,
			prefabCount,
			goWithoutComponents,
			brokenReferences,
			materialCount,
			materialsMissingShader,
			materialsDegradedShader,
			shaderCount,
			includeShaderQuality ? degradedShaders.Count : 0,
			sampled,
			includeShaderQuality,
			issues);
	}
}
