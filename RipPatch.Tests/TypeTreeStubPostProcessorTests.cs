using AssetRipper.Import.Structure.Assembly.Serializable;
using AssetRipper.Import.Structure.Assembly.TypeTrees;
using AssetRipper.IO.Files.SerializedFiles.Parser.TypeTrees;
using AssetRipper.SerializationLogic;
using NUnit.Framework;
using RipPatch.Patches;

namespace RipPatch.Tests;

public class TypeTreeStubPostProcessorTests
{
	[Test]
	public void Generate_emits_primitive_engine_struct_and_nested_fields()
	{
		TypeTree tree = new();
		tree.Nodes.Add(new TypeTreeNode("MonoBehaviour", "Base", 0, true));
		tree.Nodes.Add(new TypeTreeNode("string", "m_Name", 1, false));
		tree.Nodes.Add(new TypeTreeNode("string", "m_EditorClassIdentifier", 1, false));
		tree.Nodes.Add(new TypeTreeNode("int", "count", 1, false));
		tree.Nodes.Add(new TypeTreeNode("float", "speed", 1, false));
		tree.Nodes.Add(new TypeTreeNode("Vector3f", "position", 1, true));
		tree.Nodes.Add(new TypeTreeNode("float", "x", 2, false));
		tree.Nodes.Add(new TypeTreeNode("float", "y", 2, false));
		tree.Nodes.Add(new TypeTreeNode("float", "z", 2, false));
		tree.Nodes.Add(new TypeTreeNode("MyData", "data", 1, true));
		tree.Nodes.Add(new TypeTreeNode("int", "value", 2, false));
		tree.Nodes.Add(new TypeTreeNode("Array", "values", 1, false));
		tree.Nodes.Add(new TypeTreeNode("int", "size", 2, false));
		tree.Nodes.Add(new TypeTreeNode("int", "data", 2, false));

		Assert.That(TypeTreeNodeStruct.TryMakeFromTypeTree(tree, out TypeTreeNodeStruct root), Is.True);
		SerializableTreeType type = SerializableTreeType.FromRootNode(root, monoBehaviourStructure: true);
		List<SerializableType.Field> fields = type.Fields.ToList();

		string? generated = TypeTreeStubPostProcessor.Generate("StubScript", "Test.Ns", fields);

		Assert.That(generated, Is.Not.Null);
		Assert.That(generated, Does.Contain("namespace Test.Ns"));
		Assert.That(generated, Does.Contain("public class StubScript : MonoBehaviour"));
		Assert.That(generated, Does.Contain("public int count;"));
		Assert.That(generated, Does.Contain("public float speed;"));
		Assert.That(generated, Does.Contain("public Vector3 position;"));
		Assert.That(generated, Does.Contain("public MyData data;"));
		Assert.That(generated, Does.Contain("public int[] values;"));
		Assert.That(generated, Does.Contain("[System.Serializable]"));
		Assert.That(generated, Does.Contain("public class MyData"));
		Assert.That(generated, Does.Contain("public int value;"));
		Assert.That(generated, Does.Not.Contain("m_Name"));
	}
}
