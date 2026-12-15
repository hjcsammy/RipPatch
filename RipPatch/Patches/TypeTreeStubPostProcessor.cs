using System.Text;
using AssetRipper.Assets;
using AssetRipper.Import.Logging;
using AssetRipper.Import.Structure.Assembly;
using AssetRipper.Import.Structure.Assembly.Serializable;
using AssetRipper.IO.Files;
using AssetRipper.Processing;
using AssetRipper.SerializationLogic;
using AssetRipper.SourceGenerated.Classes.ClassID_114;
using AssetRipper.SourceGenerated.Classes.ClassID_115;
using AssetRipper.SourceGenerated.Extensions;

namespace RipPatch.Patches;

/// <summary>
/// 导出后处理：当脚本只有空壳（EmptyScript）时，把 MonoBehaviour 的 TypeTree 字段
/// 补成 C# 公开字段。只有在资源确实带 TypeTree 时才有字段可用；没有 TypeTree 时
/// 保持原来的空壳，不做猜测。
///
/// <para>这不恢复方法体，也不解密 IL2CPP metadata；目标只是让 Unity 至少能把
/// 组件参数按字段名读回来，而不是所有值都丢失。</para>
/// </summary>
internal static class TypeTreeStubPostProcessor
{
	private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
	{
		"abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked",
		"class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else",
		"enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
		"foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
		"long", "namespace", "new", "null", "object", "operator", "out", "override", "params",
		"private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
		"sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true",
		"try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual",
		"void", "volatile", "while",
	};

	private static readonly Dictionary<string, string> EngineTypes = new(StringComparer.Ordinal)
	{
		["Vector2f"] = "Vector2",
		["Vector2"] = "Vector2",
		["Vector3f"] = "Vector3",
		["Vector3"] = "Vector3",
		["Vector4f"] = "Vector4",
		["Vector4"] = "Vector4",
		["Vector2Int"] = "Vector2Int",
		["Vector3Int"] = "Vector3Int",
		["Quaternionf"] = "Quaternion",
		["Quaternion"] = "Quaternion",
		["ColorRGBA"] = "Color",
		["ColorRGBA32"] = "Color32",
		["Color"] = "Color",
		["Color32"] = "Color32",
		["Rectf"] = "Rect",
		["Rect"] = "Rect",
		["RectOffset"] = "RectOffset",
		["AABB"] = "Bounds",
		["Bounds"] = "Bounds",
		["BoundsInt"] = "BoundsInt",
		["Matrix4x4f"] = "Matrix4x4",
		["Matrix4x4"] = "Matrix4x4",
		["AnimationCurve"] = "AnimationCurve",
		["Gradient"] = "Gradient",
		["GUIStyle"] = "GUIStyle",
		["LayerMask"] = "LayerMask",
		["PropertyName"] = "PropertyName",
		["Hash128"] = "Hash128",
		["SphericalHarmonicsL2"] = "SphericalHarmonicsL2",
	};

	private sealed class StubScript
	{
		public required IMonoScript Script { get; init; }
		public List<SerializableType.Field> Fields { get; } = new();
		public HashSet<string> FieldNames { get; } = new(StringComparer.Ordinal);
	}

	private sealed class NestedType
	{
		public required string Name { get; init; }
		public required SerializableType Type { get; init; }
		public List<SerializableType.Field> Fields { get; } = new();
	}

	public static (int Total, int WithFields) Run(GameData gameData, string outputPath)
	{
		string projectRoot = Path.Combine(outputPath, "ExportedProject");
		string assetsPath = Path.Combine(projectRoot, "Assets");
		if (!Directory.Exists(assetsPath))
		{
			return (0, 0);
		}

		Dictionary<string, StubScript> scripts = new(StringComparer.Ordinal);
		try
		{
			foreach (IUnityObjectBase asset in gameData.GameBundle.FetchAssets())
			{
				if (asset is not IMonoBehaviour monoBehaviour)
				{
					continue;
				}
				try
				{
					IMonoScript? script = monoBehaviour.ScriptP;
					if (script is null)
					{
						continue;
					}
					SerializableStructure? structure = monoBehaviour.LoadStructure();
					if (structure?.Type?.Fields is not { Count: > 0 } typeFields)
					{
						continue;
					}
					string key = GetScriptKey(script);
					if (!scripts.TryGetValue(key, out StubScript? stub))
					{
						stub = new StubScript { Script = script };
						scripts[key] = stub;
					}
					foreach (SerializableType.Field field in typeFields)
					{
						if (!string.IsNullOrWhiteSpace(field.Name) && stub.FieldNames.Add(field.Name))
						{
							stub.Fields.Add(field);
						}
					}
				}
				catch
				{
					// 单个组件解析失败不影响其它脚本。
				}
			}
		}
		catch
		{
			return (0, 0);
		}

		int total = 0;
		int withFields = 0;
		foreach (StubScript stub in scripts.Values)
		{
			try
			{
				IMonoScript script = stub.Script;
				if (script.IsGeneric(out _, out _))
				{
					continue;
				}
				string className = script.GetNonGenericClassName();
				string @namespace = script.Namespace.String ?? string.Empty;
				string assembly = script.GetAssemblyNameFixed();
				if (string.IsNullOrWhiteSpace(className) || string.IsNullOrWhiteSpace(assembly))
				{
					continue;
				}

				string scriptPath = GetScriptPath(assetsPath, assembly, @namespace, className);
				if (!File.Exists(scriptPath))
				{
					continue;
				}
				string original = File.ReadAllText(scriptPath);
				if (!original.Contains("Dummy class", StringComparison.Ordinal))
				{
					continue; // 真脚本，不动。
				}

				string? generated = Generate(className, @namespace, stub.Fields);
				if (generated is null)
				{
					continue;
				}
				File.WriteAllText(scriptPath, generated, new UTF8Encoding(false));
				total++;
				withFields++;
			}
			catch
			{
				// 单个脚本写失败不影响其它脚本。
			}
		}
		if (total > 0)
		{
			Logger.Info(LogCategory.Export,
				$"[TypeTreeStub] generated {total} script stub(s) with TypeTree fields");
		}
		return (total, withFields);
	}

	private static string GetScriptKey(IMonoScript script)
		=> $"{script.GetAssemblyNameFixed()}\u001f{script.Namespace.String}\u001f{script.ClassName_R.String}";

	private static string GetScriptPath(string assetsPath, string assembly, string @namespace, string className)
	{
		string assemblyFolder = SpecialFileNames.RemoveAssemblyFileExtension(assembly);
		string scriptsFolder = assemblyFolder
			is "Assembly-CSharp-firstpass"
			or "Assembly - CSharp - firstpass"
			or "Assembly-UnityScript-firstpass"
			or "Assembly - UnityScript - firstpass"
			? "Plugins"
			: "Scripts";
		string namespaceFolder = @namespace.Replace('.', Path.DirectorySeparatorChar);
		string folder = FileSystem.FixInvalidPathCharacters(
			Path.Join(scriptsFolder, assemblyFolder, namespaceFolder));
		string fileName = $"{FileSystem.FixInvalidPathCharacters(className)}.cs";
		return Path.Combine(assetsPath, folder, fileName);
	}

	internal static string? Generate(string className, string @namespace, List<SerializableType.Field> fields)
	{
		List<NestedType> nestedTypes = new();
		Dictionary<SerializableType, string> nestedNames = new(ReferenceEqualityComparer.Instance);
		HashSet<string> usedTypeNames = new(StringComparer.Ordinal) { className };
		HashSet<string> fieldNames = new(StringComparer.Ordinal);
		StringBuilder body = new();
		AppendFields(body, fields, className, nestedTypes, nestedNames, usedTypeNames, fieldNames, indent: 2);
		if (body.Length == 0)
		{
			return null;
		}

		StringBuilder output = new();
		output.AppendLine("using UnityEngine;");
		output.AppendLine();
		int indent = 0;
		if (!string.IsNullOrEmpty(@namespace))
		{
			output.AppendLine($"namespace {@namespace}");
			output.AppendLine("{");
			indent = 1;
		}
		AppendIndent(output, indent);
		output.AppendLine("// RipPatch: field stubs reconstructed from MonoBehaviour TypeTree. Method bodies are empty.");
		AppendIndent(output, indent);
		output.AppendLine($"public class {className} : MonoBehaviour");
		AppendIndent(output, indent);
		output.AppendLine("{");
		output.Append(body);

		int nestedIndex = 0;
		while (nestedIndex < nestedTypes.Count)
		{
			NestedType nested = nestedTypes[nestedIndex++];
			AppendIndent(output, indent + 1);
			output.AppendLine("[System.Serializable]");
			AppendIndent(output, indent + 1);
			output.AppendLine($"public class {nested.Name}");
			AppendIndent(output, indent + 1);
			output.AppendLine("{");
			StringBuilder nestedBody = new();
			AppendFields(nestedBody, nested.Fields, nested.Name, nestedTypes, nestedNames, usedTypeNames,
				new HashSet<string>(StringComparer.Ordinal), indent + 2);
			output.Append(nestedBody);
			AppendIndent(output, indent + 1);
			output.AppendLine("}");
		}

		AppendIndent(output, indent);
		output.AppendLine("}");
		if (indent > 0)
		{
			output.AppendLine("}");
		}
		return output.ToString();
	}

	private static void AppendFields(
		StringBuilder body,
		List<SerializableType.Field> fields,
		string ownerName,
		List<NestedType> nestedTypes,
		Dictionary<SerializableType, string> nestedNames,
		HashSet<string> usedTypeNames,
		HashSet<string> fieldNames,
		int indent)
	{
		foreach (SerializableType.Field field in fields)
		{
			if (!TryGetFieldName(field.Name, ownerName, fieldNames, out string? name))
			{
				continue;
			}
			string? type = FormatType(field.Type, nestedTypes, nestedNames, usedTypeNames, 1);
			if (type is null)
			{
				continue;
			}
			if (field.ArrayDepth > 0)
			{
				type += string.Concat(Enumerable.Repeat("[]", field.ArrayDepth));
			}
			AppendIndent(body, indent);
			body.Append("public ").Append(type).Append(' ').Append(name).AppendLine(";");
		}
	}

	private static string? FormatType(
		SerializableType type,
		List<NestedType> nestedTypes,
		Dictionary<SerializableType, string> nestedNames,
		HashSet<string> usedTypeNames,
		int depth)
	{
		if (depth > 6)
		{
			return "UnityEngine.Object";
		}
		switch (type.Type)
		{
			case PrimitiveType.Bool: return "bool";
			case PrimitiveType.Char: return "char";
			case PrimitiveType.SByte: return "sbyte";
			case PrimitiveType.Byte: return "byte";
			case PrimitiveType.Short: return "short";
			case PrimitiveType.UShort: return "ushort";
			case PrimitiveType.Int: return "int";
			case PrimitiveType.UInt: return "uint";
			case PrimitiveType.Long: return "long";
			case PrimitiveType.ULong: return "ulong";
			case PrimitiveType.Single: return "float";
			case PrimitiveType.Double: return "double";
			case PrimitiveType.String: return "string";
			case PrimitiveType.Complex:
				if (type.Namespace == "UnityEngine" && type.Name == "Object")
				{
					return "UnityEngine.Object";
				}
				if (EngineTypes.TryGetValue(type.Name, out string? engineType))
				{
					return engineType;
				}
				if (type.Fields is not { Count: > 0 })
				{
					return "UnityEngine.Object";
				}
				if (!nestedNames.TryGetValue(type, out string? nestedName))
				{
					string baseName = MakeTypeName(type.Name);
					if (!usedTypeNames.Add(baseName))
					{
						int suffix = 2;
						string candidate;
						do
						{
							candidate = $"{baseName}{suffix++}";
						}
						while (!usedTypeNames.Add(candidate));
						baseName = candidate;
					}
					nestedName = baseName;
					nestedNames[type] = nestedName;
					NestedType nested = new() { Name = nestedName, Type = type };
					nested.Fields.AddRange(type.Fields);
					nestedTypes.Add(nested);
				}
				return nestedName;
			default:
				return null; // 字典/Pair 等无法可靠还原成 C# 字段，直接跳过。
		}
	}

	private static bool TryGetFieldName(string? name, string ownerName, HashSet<string> existing, out string? result)
	{
		result = null;
		if (string.IsNullOrWhiteSpace(name) || name == ownerName)
		{
			return false;
		}
		string candidate = name;
		if (Keywords.Contains(candidate))
		{
			candidate = "@" + candidate;
		}
		if (!IsValidIdentifier(candidate.TrimStart('@')))
		{
			return false;
		}
		if (!existing.Add(candidate))
		{
			return false;
		}
		result = candidate;
		return true;
	}

	private static string MakeTypeName(string name)
	{
		StringBuilder builder = new();
		foreach (char c in name)
		{
			builder.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
		}
		string result = builder.Length == 0 ? "Nested" : builder.ToString();
		if (char.IsDigit(result[0]))
		{
			result = "_" + result;
		}
		if (Keywords.Contains(result))
		{
			result = "@" + result;
		}
		return result;
	}

	private static bool IsValidIdentifier(string name)
	{
		if (string.IsNullOrEmpty(name))
		{
			return false;
		}
		if (!char.IsLetter(name[0]) && name[0] != '_')
		{
			return false;
		}
		return name.All(c => char.IsLetterOrDigit(c) || c == '_');
	}

	private static void AppendIndent(StringBuilder builder, int indent)
	{
		builder.Append(' ', indent * 4);
	}
}
