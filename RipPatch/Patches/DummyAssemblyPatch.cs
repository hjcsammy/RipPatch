using AssetRipper.Import.Structure;
using AssetRipper.Primitives;
using RipPatch.Patching;

namespace RipPatch.Patches;

/// <summary>
/// 在 GameStructure 读取任何资源之前，把用户的可选 dummy DLL 加载为脚本程序集。
/// 必须早于 GameAssetFactory 读取 MonoBehaviour，否则 UnloadedStructure 会绑定到
/// 旧的无脚本管理器，之后再加载 DLL 也来不及解析字段。
/// </summary>
internal static class DummyAssemblyPatch
{
	[PatchMethod(typeof(GameStructure), "InitializeGameCollection", PatchType = PatchType.Prefix)]
	public static void LoadDummyAssemblies(GameStructure __instance,
		UnityVersion defaultVersion, UnityVersion targetVersion)
	{
		DummyAssemblyLoader.Apply(__instance);
	}
}
