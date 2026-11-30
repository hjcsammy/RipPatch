using AssetRipper.Assets;
using AssetRipper.Assets.Traversal;
using AssetRipper.Import.Structure.Assembly.Serializable;
using AssetRipper.IO.Endian;
using AssetRipper.Primitives;
using AssetRipper.SerializationLogic;
using NUnit.Framework;
using RipPatch.Patches;

namespace RipPatch.Tests;

/// <summary>
/// <c>MonoBehaviourReadPatch</c> 导出侧遍历保护（<see cref="MonoBehaviourReadPatch.WalkEditor_Resilient"/>）的回归测试。
///
/// <para>起因是一个真实游戏的导出事故：容错重读把 <c>SpookyMatch.Board</c> 读歪了一点，
/// 上游遍历在某个字段内部抛了 <c>NotImplementedException</c>，于是 2.5 万条资源导到
/// 6536 条时整包失败。修复后要求：坏字段跳过、其余字段照常导出。</para>
///
/// <para>这里用最小结构验证不变量：一个字段抛异常不能连累其它字段，而且遍历事件必须
/// 配对——YAML 写入器对「进入 / 分隔 / 退出」极其敏感，配错就是坏文档。</para>
/// </summary>
public class MonoBehaviourWalkTests
{
    private static readonly SerializableType IntType = SerializablePrimitiveType.GetOrCreate(PrimitiveType.Int);

    [Test]
    public void An_unwritable_field_does_not_abort_the_rest_of_the_asset()
    {
        RecordingWalker walker = new();
        SerializableStructure structure = CreateStructure(
            Field(new ThrowingType(), "a"),
            Field(new ThrowingType(), "b"),
            Field(new ThrowingType(), "c"));

        bool runOriginal = MonoBehaviourReadPatch.WalkEditor_Resilient(structure, walker);

        Assert.Multiple(() =>
        {
            Assert.That(runOriginal, Is.False, "补丁接管后不应再走上游实现");
            Assert.That(walker.Events, Does.Contain("enter-field:b"), "坏字段之后仍然要继续遍历");
            Assert.That(walker.Events, Does.Contain("enter-field:c"));
            Assert.That(Count(walker.Events, "enter-field:"), Is.EqualTo(3));
            Assert.That(Count(walker.Events, "exit-field:"), Is.EqualTo(3), "进入过的字段必须全部退出");
            Assert.That(walker.Events[0], Is.EqualTo("enter-asset:Structure"));
            Assert.That(walker.Events[^1], Is.EqualTo("exit-asset:Structure"), "资产节点必须恰好退出一次");
        });
    }

    [Test]
    public void Fields_are_divided_exactly_once_and_only_between_written_fields()
    {
        RecordingWalker walker = new();
        SerializableStructure structure = CreateStructure(
            Field(new ThrowingType(), "a"), // 坏：字段本身写不出去
            Field(IntType, "b"),
            Field(IntType, "c"));

        MonoBehaviourReadPatch.WalkEditor_Resilient(structure, walker);

        Assert.Multiple(() =>
        {
            // 3 个字段 → 2 个分隔；每个分隔都在「前一个字段已退出、后一个字段要写」的那个位置，
            // 与上游 DivideAsset 的语义一致（上游写在下一个字段的 walk 之前）。
            Assert.That(Count(walker.Events, "enter-field:"), Is.EqualTo(3));
            Assert.That(Count(walker.Events, "exit-field:"), Is.EqualTo(3));
            Assert.That(Count(walker.Events, "divide"), Is.EqualTo(2), "3 个字段 → 2 个分隔");
            Assert.That(walker.Events.IndexOf("divide"), Is.GreaterThan(walker.Events.IndexOf("exit-field:a")));
            Assert.That(walker.Events.LastIndexOf("divide"), Is.GreaterThan(walker.Events.IndexOf("exit-field:b")));
            Assert.That(walker.Events[^1], Is.EqualTo("exit-asset:Structure"));
        });
    }

    [Test]
    public void A_walker_that_refuses_a_field_does_not_break_pairing()
    {
        RecordingWalker walker = new() { Refused = "b" };
        SerializableStructure structure = CreateStructure(Field(IntType, "a"), Field(IntType, "b"), Field(IntType, "c"));

        MonoBehaviourReadPatch.WalkEditor_Resilient(structure, walker);

        Assert.Multiple(() =>
        {
            Assert.That(walker.Events, Does.Not.Contain("enter-field:b"));
            Assert.That(Count(walker.Events, "exit-field:"), Is.EqualTo(2), "被拒绝进入的字段不能有退出事件");
            Assert.That(Count(walker.Events, "divide"), Is.EqualTo(1), "只剩两个字段被访问 → 一个分隔");
        });
    }

    /// <summary>
    /// 上游唯一的 <c>NotImplementedException</c>：数组深两层的字段。补丁必须吞掉它，
    /// 写一个空节点，而不是把整条资源的导出带崩。
    /// </summary>
    [Test]
    public void Array_depth_two_field_is_written_as_an_empty_node_instead_of_throwing()
    {
        RecordingWalker walker = new();
        SerializableType.Field depthTwo = new SerializableType.Field(new ThrowingType(), 2, "grid", false);
        SerializableValue value = default;

        bool runOriginal = MonoBehaviourReadPatch.WalkEditor_ArrayDepth2(value, walker, depthTwo);

        Assert.Multiple(() =>
        {
            Assert.That(runOriginal, Is.False);
            Assert.That(walker.Events, Is.Empty, "空数组不应产生任何遍历事件");
        });
    }

    [Test]
    public void Other_array_depths_still_use_the_upstream_walker()
    {
        RecordingWalker walker = new();
        SerializableType.Field depthOne = new SerializableType.Field(new ThrowingType(), 1, "items", false);
        SerializableValue value = default;

        bool runOriginal = MonoBehaviourReadPatch.WalkEditor_ArrayDepth2(value, walker, depthOne);

        Assert.Multiple(() =>
        {
            Assert.That(runOriginal, Is.True, "深度 1 上游支持，不能抢");
            Assert.That(walker.Events, Is.Empty);
        });
    }

    /// <summary>
    /// 读取侧的收尾：逐字段读取「读得动的保留」，并且一定在数据末尾停住。
    /// 这条锁住 <see cref="TypeTreeReadPatch.ReadFieldsLeniently"/> 被 MonoBehaviour 容错复用时的不变量。
    /// </summary>
    [Test]
    public void Lenient_field_read_keeps_what_fits_and_stops_at_the_end()
    {
        SerializableStructure structure = CreateStructure(Field(IntType, "a"), Field(IntType, "b"));

        // 只给 4 个字节：第一个 int 读得进；第二个字段的起点就是末尾，循环直接结束。
        byte[] data = new byte[4];
        EndianSpanReader reader = new(data, EndianType.LittleEndian);

        (int read, int skipped) = TypeTreeReadPatch.ReadFieldsLeniently(
            structure, ref reader, new UnityVersion(2022, 3, 57), default, ITypeResolver.Null, data.Length);
        int position = reader.Position;

        Assert.Multiple(() =>
        {
            Assert.That(read, Is.EqualTo(1), "第一个字段应当被读到");
            Assert.That(skipped, Is.EqualTo(0));
            Assert.That(position, Is.EqualTo(data.Length), "读完就停在末尾，不会越界");
        });
    }

    private static SerializableType.Field Field(SerializableType type, string name) => new(type, 0, name, false);

    private static int Count(List<string> events, string prefix) =>
        events.Count(e => e.StartsWith(prefix, StringComparison.Ordinal));

    private static SerializableStructure CreateStructure(params SerializableType.Field[] fields)
        => new TestStructureType(fields).CreateSerializableStructure();

    private sealed class TestStructureType : SerializableType
    {
        public TestStructureType(IReadOnlyList<Field> fields) : base("Test", PrimitiveType.Complex, "Structure")
        {
            Fields = fields;
            MaxDepth = 1;
        }
    }

    /// <summary>
    /// 读得进、走不动：它自己的字段是一个普通 int，所以上游 <c>Read</c> 能正常读；
    /// 但 <see cref="RecordingWalker"/> 一进入它（按类型识别）就抛，
    /// 精确复现「字段读到了，导出时在同一位置炸开」。
    /// </summary>
    private sealed class ThrowingType : SerializableType
    {
        public ThrowingType() : base("Test", PrimitiveType.Complex, "Throwing")
        {
            Fields = [new Field(IntType, 0, "value", false)];
            MaxDepth = 1;
        }
    }

    /// <summary>记录遍历事件的最小 <see cref="AssetWalker"/>；可选地把某些节点变成坏节点。</summary>
    private sealed class RecordingWalker : AssetWalker
    {
        public List<string> Events { get; } = new();

        /// <summary>进入这个字段名的资产节点时直接抛异常。</summary>
        public string? Poisoned { get; init; }

        /// <summary>对这个字段名返回 false（遍历器主动拒绝进入）。</summary>
        public string? Refused { get; init; }

        private string? _currentField;

        public override bool EnterAsset(IUnityAssetBase asset)
        {
            if (asset is SerializableStructure { Type: ThrowingType })
            {
                throw new NotImplementedException("simulated unreadable field");
            }
            Events.Add("enter-asset:" + NameOf(asset));
            return true;
        }

        public override void ExitAsset(IUnityAssetBase asset) => Events.Add("exit-asset:" + NameOf(asset));

        public override void DivideAsset(IUnityAssetBase asset) => Events.Add("divide");

        public override bool EnterField(IUnityAssetBase asset, string name)
        {
            _currentField = name;
            if (name == Poisoned)
            {
                throw new NotImplementedException("simulated refusal");
            }
            if (name == Refused)
            {
                return false;
            }
            Events.Add("enter-field:" + name);
            return true;
        }

        public override void ExitField(IUnityAssetBase asset, string name)
        {
            _currentField = null;
            Events.Add("exit-field:" + name);
        }

        private static string NameOf(IUnityAssetBase asset) =>
            asset is SerializableStructure structure ? structure.Type.Name : asset.GetType().Name;
    }
}
