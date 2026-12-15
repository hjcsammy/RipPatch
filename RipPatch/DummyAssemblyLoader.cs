using AssetRipper.Import.Logging;
using AssetRipper.Import.Platforms;
using AssetRipper.Import.Structure;
using AssetRipper.Import.Structure.Assembly.Managers;
using AssetRipper.IO.Files;

namespace RipPatch;

/// <summary>
/// 可选：在读取资源前用用户提供的 dummy DLL 替换脚本程序集管理器。
///
/// <para>适用场景：IL2CPP metadata 被加密，AssetRipper 只能退回
/// <c>ScriptingBackend.Unknown</c>，所有 MonoBehaviour 都解析不出脚本类。
/// 用户用 Il2CppDumper 生成 dummy DLL 后，这里创建一个普通的 Mono 程序集管理器，
/// 加载目录顶层的 DLL；后续读取 MonoBehaviour 时就能按类型拿回字段结构。</para>
///
/// <para>只有用户显式指定目录才会启用；不会自动探测或修改游戏文件。</para>
/// </summary>
internal static class DummyAssemblyLoader
{
	public static void Apply(GameStructure structure)
	{
		string? directory = AppState.DummyAssemblyDirectory;
		if (string.IsNullOrWhiteSpace(directory))
		{
			return;
		}

		try
		{
			directory = Path.GetFullPath(directory);
			if (!Directory.Exists(directory))
			{
				Logger.Error(LogCategory.Import, $"[DummyDll] directory not found: '{directory}'");
				return;
			}

			// Il2CppDumper 的 DummyDll 输出是扁平目录。只接受顶层 DLL，避免用户误选
			// 整个游戏目录时递归扫描并加载几千个系统/引擎程序集。
			Dictionary<string, string> files = new(StringComparer.OrdinalIgnoreCase);
			foreach (string file in Directory.EnumerateFiles(directory, "*.dll", SearchOption.TopDirectoryOnly))
			{
				files[Path.GetFileNameWithoutExtension(file)] = file;
			}
			if (files.Count == 0)
			{
				Logger.Warning(LogCategory.Import,
					$"[DummyDll] no top-level .dll files found under '{directory}'");
				return;
			}

			MonoManager? manager = null;
			manager = new MonoManager(name => RequestAssembly(manager!, files, name));

			// 空平台只用于初始化 mscorlib / RuntimeContext；真正的程序集全部来自用户目录。
			manager.Initialize(new MixedGameStructure([], LocalFileSystem.Instance));

			int loaded = 0;
			int failed = 0;
			foreach ((string assemblyName, string file) in files)
			{
				if (assemblyName.Equals("mscorlib", StringComparison.OrdinalIgnoreCase)
					|| manager.IsAssemblyLoaded(assemblyName))
				{
					continue;
				}
				try
				{
					manager.Load(file, LocalFileSystem.Instance);
					loaded++;
				}
				catch (Exception ex)
				{
					failed++;
					Logger.Warning(LogCategory.Import,
						$"[DummyDll] failed to load '{file}': {ex.GetType().Name}: {ex.Message}");
				}
			}
			if (loaded == 0)
			{
				Logger.Error(LogCategory.Import,
					$"[DummyDll] no usable assembly loaded from '{directory}'");
				manager.Dispose();
				return;
			}

			structure.AssemblyManager = manager;
			Logger.Info(LogCategory.Import,
				$"[DummyDll] loaded {loaded} top-level user-provided assembly(ies) from '{directory}'" +
				$" (failed {failed}); using Mono type resolution for the import");
		}
		catch (Exception ex)
		{
			// 读取/替换程序集失败不应让游戏本身无法导入；保留原来的管理器。
			Logger.Error(LogCategory.Import,
				$"[DummyDll] failed to initialize user-provided assemblies: {ex.GetType().Name}: {ex.Message}");
		}
	}

	private static void RequestAssembly(
		MonoManager manager, IReadOnlyDictionary<string, string> files, string name)
	{
		try
		{
			if (manager.IsAssemblyLoaded(name))
			{
				return;
			}
			if (!files.TryGetValue(name, out string? candidate) || !File.Exists(candidate))
			{
				return;
			}
			manager.Load(candidate, LocalFileSystem.Instance);
			Logger.Info(LogCategory.Import, $"[DummyDll] loaded referenced assembly '{name}'");
		}
		catch (Exception ex)
		{
			Logger.Warning(LogCategory.Import,
				$"[DummyDll] could not load referenced assembly '{name}': {ex.GetType().Name}: {ex.Message}");
		}
	}
}
