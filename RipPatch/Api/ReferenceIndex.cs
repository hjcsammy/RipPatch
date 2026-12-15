using System.Globalization;
using AssetRipper.Assets;
using AssetRipper.Assets.Collections;
using AssetRipper.GUI.Web;
using AssetRipper.GUI.Web.Paths;
using AssetRipper.Processing;
using AssetRipper.SourceGenerated.Extensions;

namespace RipPatch.Api;

/// <summary>
/// 反向引用索引：给每个资源记下「有哪些资源直接引用了它」。
///
/// <para><b>为什么单独建索引。</b>正向引用是从一个资源顺着 PPtr 往下走，可以按需计算；
/// 反向引用如果每次查询都扫全量资源，打开一个贴图详情都要遍历整个游戏。所以导入完成后
/// 后台扫一遍，把「目标 → 引用方列表」倒排好，查询就只是一次字典查找。</para>
///
/// <para><b>索引在后台建，不阻塞导入完成。</b>大游戏可能有几十万资源，全部走一遍 PPtr
/// 需要时间；界面先显示「正在建立索引（已扫/总数）」，建好后再展示列表。</para>
///
/// <para><b>排除处理阶段生成的辅助资源。</b>AssetRipper 的 <c>PrefabProcessor</c>、
/// SpriteProcessor 等会生成 <see cref="AssetGroup"/> 和配套的合成资源
/// （SceneHierarchyObject、PrefabHierarchyObject、SpriteInformationObject…），
/// 它们会引用大量原始资源。如果算进反查，界面会被
/// 「Generated Hierarchy Assets 引用了我」这类噪声淹没，所以在建立索引时跳过。</para>
/// </summary>
internal static class ReferenceIndex
{
	private static readonly object _lock = new();
	private static Dictionary<AssetKey, List<ReferrerEntry>>? _index;
	private static string _state = "idle";
	private static int _generation;
	private static int _indexed;
	private static int _totalAssets;
	private static string? _error;

	private readonly record struct AssetKey(AssetCollection Collection, long PathId)
	{
		public static AssetKey From(IUnityObjectBase asset) => new(asset.Collection, asset.PathID);
	}

	private sealed record ReferrerEntry(IUnityObjectBase Asset, int Count, IReadOnlyList<string> Fields);

	/// <summary>导入/重置后调用：丢掉旧索引，并让正在建的那一轮作废。</summary>
	public static void Invalidate()
	{
		lock (_lock)
		{
			_generation++;
			_index = null;
			_state = "idle";
			_indexed = 0;
			_totalAssets = 0;
			_error = null;
		}
	}

	/// <summary>
	/// 显式开始建立索引；当前界面路径不调用它，首次打开「被引用」标签时由
	/// <see cref="GetReferrers"/> 懒启动，避免导入后无谓扫描大工程。
	/// 已经在建或已建好时不重复启动。
	/// </summary>
	public static void StartBuild()
	{
		lock (_lock)
		{
			if (_state is "building" or "ready")
			{
				return;
			}
			StartBuildLocked();
		}
	}

	private static void StartBuildLocked()
	{
		_generation++;
		int generation = _generation;
		_index = null;
		_state = "building";
		_indexed = 0;
		_totalAssets = 0;
		_error = null;
		Task.Run(() => Build(generation));
	}

	private static void Build(int generation)
	{
		try
		{
			List<IUnityObjectBase> assets = AssetProbe.EnumerateAssets().ToList();
			lock (_lock)
			{
				if (generation != _generation)
				{
					return;
				}
				_totalAssets = assets.Count;
			}

			Dictionary<AssetKey, List<ReferrerEntry>> index = new();
			int indexed = 0;
			foreach (IUnityObjectBase asset in assets)
			{
				if ((indexed & 63) == 0)
				{
					lock (_lock)
					{
						if (generation != _generation)
						{
							return;
						}
						_indexed = indexed;
					}
				}

				try
				{
					if (!IsSyntheticAsset(asset))
					{
						Dictionary<AssetKey, (int Count, HashSet<string> Fields)> counts = new();
						AssetKey sourceKey = AssetKey.From(asset);
						foreach ((IUnityObjectBase target, string field) in PPtrCollector.DirectReferencesWithFields(asset))
						{
							AssetKey targetKey = AssetKey.From(target);
							if (targetKey == sourceKey)
							{
								continue;
							}
							if (counts.TryGetValue(targetKey, out (int Count, HashSet<string> Fields) existing))
							{
								existing.Count++;
								if (!string.IsNullOrEmpty(field))
								{
									existing.Fields.Add(field);
								}
								counts[targetKey] = existing;
							}
							else
							{
								HashSet<string> fields = new(StringComparer.Ordinal);
								if (!string.IsNullOrEmpty(field))
								{
									fields.Add(field);
								}
								counts[targetKey] = (1, fields);
							}
						}

						foreach ((AssetKey targetKey, (int count, HashSet<string> fields)) in counts)
						{
							if (!index.TryGetValue(targetKey, out List<ReferrerEntry>? referrers))
							{
								referrers = new List<ReferrerEntry>();
								index[targetKey] = referrers;
							}
							referrers.Add(new ReferrerEntry(
								asset,
								count,
								fields.OrderBy(f => f, StringComparer.Ordinal).ToList()));
						}
					}
				}
				catch (Exception)
				{
					// 单个损坏资源的 TypeTree 可能让 WalkStandard 抛异常；跳过它，
					// 不能让整张索引因此失败。
				}

				indexed++;
			}

			lock (_lock)
			{
				if (generation != _generation)
				{
					return;
				}
				_index = index;
				_indexed = indexed;
				_totalAssets = assets.Count;
				_state = "ready";
			}
		}
		catch (Exception ex)
		{
			lock (_lock)
			{
				if (generation == _generation)
				{
					_state = "failed";
					_error = ex.Message;
				}
			}
		}
	}

	/// <summary>
	/// 查询 source 的直接引用方。索引没开始时这里会触发后台构建，
	/// 并立即返回当前进度；前端轮询直到 State=ready。
	/// </summary>
	public static AssetReferrersDto GetReferrers(IUnityObjectBase source, int limit)
	{
		Dictionary<AssetKey, List<ReferrerEntry>>? index;
		string state;
		int indexed;
		int totalAssets;
		string? error;

		lock (_lock)
		{
			if (_state == "idle")
			{
				StartBuildLocked();
			}
			state = _state;
			indexed = _indexed;
			totalAssets = _totalAssets;
			error = _error;
			index = _index;
		}

		string sourceDisplayId = source.PathID.ToString(CultureInfo.InvariantCulture);
		if (state != "ready" || index is null)
		{
			return new AssetReferrersDto(sourceDisplayId, state, indexed, totalAssets, 0, 0, false, error, []);
		}

		if (!index.TryGetValue(AssetKey.From(source), out List<ReferrerEntry>? referrers) || referrers.Count == 0)
		{
			return new AssetReferrersDto(sourceDisplayId, "ready", indexed, totalAssets, 0, 0, false, null, []);
		}

		int totalReferences = 0;
		foreach (ReferrerEntry referrer in referrers)
		{
			totalReferences += referrer.Count;
		}

		List<AssetReferrerDto> items = referrers
			.OrderBy(r => r.Asset.ClassName, StringComparer.OrdinalIgnoreCase)
			.ThenBy(r => r.Asset.GetBestName(), StringComparer.OrdinalIgnoreCase)
			.ThenBy(r => r.Asset.Collection.Name, StringComparer.OrdinalIgnoreCase)
			.Take(limit)
			.Select(r => new AssetReferrerDto(
				r.Asset.PathID.ToString(CultureInfo.InvariantCulture),
				r.Asset.ClassID,
				r.Asset.ClassName,
				r.Asset.GetBestName(),
				r.Asset.Collection.Name,
				r.Asset.Collection.GetPath().ToJson(),
				r.Asset.OriginalPath ?? r.Asset.OverridePath,
				r.Count,
				r.Fields))
			.ToList();

		return new AssetReferrersDto(
			sourceDisplayId,
			"ready",
			indexed,
			totalAssets,
			referrers.Count,
			totalReferences,
			referrers.Count > limit,
			null,
			items);
	}

	private static bool IsSyntheticAsset(IUnityObjectBase asset)
	{
		try
		{
			if (asset is AssetGroup)
			{
				return true;
			}
			return string.Equals(asset.Collection.Bundle.Name, "Generated Hierarchy Assets", StringComparison.Ordinal);
		}
		catch
		{
			return false;
		}
	}
}
