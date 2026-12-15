using AssetRipper.Assets;
using AssetRipper.Assets.Metadata;
using AssetRipper.Assets.Traversal;

namespace RipPatch;

/// <summary>
/// 沿 PPtr 引用收集一个资产直接引用的其他资产。
///
/// <para><b>为什么需要。</b>
/// <c>--only Sprite</c> 只保留匹配类型的 collection，被剔除的 collection 里那些
/// 「Sprite 依赖的纹理 / 材质」不会导出，可 Sprite 的 <c>.meta</c> 里仍然写着
/// 指向它们的 <c>guid</c>——导出的工程里全是悬空引用。
/// 有了这个收集器，<c>--only</c> 可以先算一次闭包，把可达的依赖一并保留。</para>
///
/// <para>实现走上游自己的 <see cref="AssetWalker"/>：每种资产类型的
/// <c>WalkStandard</c> 都是生成代码，能覆盖该类型全部 PPtr 字段，
/// 比反射遍历属性可靠（属性里既有 PPtr 也有非引用的计算属性）。</para>
/// </summary>
internal sealed class PPtrCollector : AssetWalker
{
    private readonly record struct PathPart(string? Field, int Index)
    {
        public bool IsIndex => Field is null;
    }

    private readonly List<PPtr> m_references = new();
    private readonly List<string> m_referenceFields = new();
    private readonly List<PathPart> m_path = new();

    /// <summary>收集到的引用（可能含空指针）。</summary>
    public IReadOnlyList<PPtr> References => m_references;

    /// <summary>与 <see cref="References"/> 一一对应的字段路径（如 m_Sprite、m_Materials）。</summary>
    public IReadOnlyList<string> ReferenceFields => m_referenceFields;

    public override bool EnterField(IUnityAssetBase asset, string name)
    {
        m_path.Add(new PathPart(name, -1));
        return true;
    }

    public override void ExitField(IUnityAssetBase asset, string name)
    {
        for (int i = m_path.Count - 1; i >= 0; i--)
        {
            if (!m_path[i].IsIndex)
            {
                m_path.RemoveAt(i);
                return;
            }
        }
    }

    public override bool EnterList<T>(IReadOnlyList<T> list)
    {
        m_path.Add(new PathPart(null, 0));
        return true;
    }

    public override void DivideList<T>(IReadOnlyList<T> list)
    {
        if (m_path.Count > 0 && m_path[^1].IsIndex)
        {
            PathPart last = m_path[^1];
            m_path[^1] = last with { Index = last.Index + 1 };
        }
    }

    public override void ExitList<T>(IReadOnlyList<T> list)
    {
        if (m_path.Count > 0 && m_path[^1].IsIndex)
        {
            m_path.RemoveAt(m_path.Count - 1);
        }
    }

    public override void VisitPPtr<TAsset>(PPtr<TAsset> pptr)
    {
        if (!pptr.IsNull)
        {
            m_references.Add(new PPtr(pptr.FileID, pptr.PathID));
            m_referenceFields.Add(FormatPath());
        }
    }

    private string FormatPath()
    {
        if (m_path.Count == 0)
        {
            return string.Empty;
        }
        System.Text.StringBuilder builder = new();
        foreach (PathPart part in m_path)
        {
            if (part.IsIndex)
            {
                builder.Append('[').Append(part.Index).Append(']');
            }
            else
            {
                if (builder.Length > 0)
                {
                    builder.Append('.');
                }
                builder.Append(part.Field);
            }
        }
        return builder.ToString();
    }

    /// <summary>
    /// 收集 <paramref name="asset"/> 直接引用的资产（只返回能解析到的）。
    /// </summary>
    public static IEnumerable<IUnityObjectBase> DirectReferences(IUnityObjectBase asset)
    {
        PPtrCollector collector = new();
        asset.WalkStandard(collector);

        foreach (PPtr reference in collector.References)
        {
            IUnityObjectBase? target = asset.Collection.TryGetAsset(reference.FileID, reference.PathID);
            if (target is not null)
            {
                yield return target;
            }
        }
    }

    /// <summary>统计一个资产里非空、但无法解析的 PPtr 数量。</summary>
    public static int CountUnresolvedReferences(IUnityObjectBase asset)
    {
        PPtrCollector collector = new();
        asset.WalkStandard(collector);

        int count = 0;
        foreach (PPtr reference in collector.References)
        {
            if (asset.Collection.TryGetAsset(reference.FileID, reference.PathID) is null)
            {
                count++;
            }
        }
        return count;
    }

    /// <summary>收集直接引用，并附带引用所在的字段路径（只返回能解析到的）。</summary>
    public static IEnumerable<(IUnityObjectBase Target, string Field)> DirectReferencesWithFields(
        IUnityObjectBase asset)
    {
        PPtrCollector collector = new();
        asset.WalkStandard(collector);

        for (int i = 0; i < collector.References.Count; i++)
        {
            PPtr reference = collector.References[i];
            IUnityObjectBase? target = asset.Collection.TryGetAsset(reference.FileID, reference.PathID);
            if (target is not null)
            {
                yield return (target, collector.ReferenceFields[i]);
            }
        }
    }
}
