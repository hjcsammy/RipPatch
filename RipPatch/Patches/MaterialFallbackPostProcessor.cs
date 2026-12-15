using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AssetRipper.Import.Logging;
using RipPatch.Shader.AssetRipper.Export.Modules.Shaders.Exporters;

namespace RipPatch.Patches;

/// <summary>
/// 导出后处理：给使用了降级/失败 Shader 的材质生成回退材质。
///
/// <para>ShaderRipperExporter 仍会写出原始 Shader；这里再写一个很小的回退 Shader，
/// 把受影响材质的预制体/场景引用改到回退材质，原材质文件保留不动。这样打开工程时
/// 模型和 UI 至少能显示颜色/主贴图，而不是一屏粉红；需要原始材质时还能从
/// <c>Assets</c> 里找回来。</para>
/// </summary>
internal static class MaterialFallbackPostProcessor
{
	private enum RenderPipelineKind
	{
		BuiltIn,
		Urp,
		Hdrp,
		Custom,
	}

	// URP/Lit.shader 的稳定包 GUID；内置 Standard 使用 unity_builtin_extra 的 fileID 46。
	private const string BuiltInStandardReference =
		"m_Shader: {fileID: 46, guid: 0000000000000000f000000000000000, type: 0}";

	private const string UrpLitReference =
		"m_Shader: {fileID: 4800000, guid: 933532a4fcc9baf4fa0491de14d08ed7, type: 3}";

	private static readonly Regex CustomRenderPipelineRegex = new(
		@"m_CustomRenderPipeline:\s*\{(?<body>[^}]*)\}", RegexOptions.Compiled);

	private static readonly Regex FileIdRegex = new(@"fileID:\s*(-?\d+)", RegexOptions.Compiled);

	public static string? LastPipeline { get; private set; }

	private static readonly Regex GuidLineRegex = new(
		@"^guid:\s*([0-9a-fA-F]{32})\s*$", RegexOptions.Multiline | RegexOptions.Compiled);

	private static readonly Regex ShaderReferenceRegex = new(
		@"m_Shader:\s*\{[^}]*guid:\s*([0-9a-fA-F]{32})[^}]*\}",
		RegexOptions.Compiled);

	private static readonly Regex GuidReferenceRegex = new(
		@"guid:\s*([0-9a-fA-F]{32})", RegexOptions.Compiled);

	private static readonly HashSet<string> RedirectExtensions = new(StringComparer.OrdinalIgnoreCase)
	{
		".prefab", ".unity", ".asset", ".mat", ".controller", ".overrideController",
		".anim", ".lighting", ".playable", ".mask", ".physicMaterial", ".physicsMaterial2D",
	};

	public static int Run(string outputPath)
		=> Run(outputPath, ShaderRipperExporter.GetDegradedPaths());

	internal static int Run(string outputPath, IReadOnlyDictionary<string, string> degradedShaderPaths)
	{
		LastPipeline = null;
		string projectRoot = Path.Combine(outputPath, "ExportedProject");
		string assetsPath = Path.Combine(projectRoot, "Assets");
		if (!Directory.Exists(assetsPath))
		{
			return 0;
		}

		if (degradedShaderPaths.Count == 0)
		{
			return 0;
		}

		Dictionary<string, string> degradedShaderGuids = new(StringComparer.OrdinalIgnoreCase);
		foreach ((string shaderPath, string shaderName) in degradedShaderPaths)
		{
			string fullPath = Path.IsPathRooted(shaderPath) ? shaderPath : Path.Combine(projectRoot, shaderPath);
			string metaPath = fullPath + ".meta";
			if (!File.Exists(metaPath))
			{
				continue;
			}
			try
			{
				Match match = GuidLineRegex.Match(File.ReadAllText(metaPath));
				if (match.Success)
				{
					degradedShaderGuids[match.Groups[1].Value] = shaderName;
				}
			}
			catch
			{
				// 单个 .meta 坏了不影响其它材质。
			}
		}
		if (degradedShaderGuids.Count == 0)
		{
			return 0;
		}

		List<(string MaterialFile, string OriginalGuid, string OriginalName)> affected = new();
		foreach (string materialFile in Directory.EnumerateFiles(assetsPath, "*.mat", SearchOption.AllDirectories))
		{
			try
			{
				string text = File.ReadAllText(materialFile);
				Match match = ShaderReferenceRegex.Match(text);
				if (!match.Success || !degradedShaderGuids.ContainsKey(match.Groups[1].Value))
				{
					continue;
				}
				string metaPath = materialFile + ".meta";
				if (!File.Exists(metaPath))
				{
					continue;
				}
				Match materialGuid = GuidLineRegex.Match(File.ReadAllText(metaPath));
				if (!materialGuid.Success)
				{
					continue;
				}
				affected.Add((materialFile, materialGuid.Groups[1].Value, Path.GetFileNameWithoutExtension(materialFile)));
			}
			catch
			{
				// 跳过坏材质。
			}
		}
		if (affected.Count == 0)
		{
			return 0;
		}

		RenderPipelineKind pipeline = DetectPipeline(projectRoot);
		string pipelineLabel = pipeline switch
		{
			RenderPipelineKind.BuiltIn => "Standard (built-in pipeline)",
			RenderPipelineKind.Urp => "URP/Lit",
			RenderPipelineKind.Hdrp => "fallback unlit (HDRP project)",
			_ => "fallback unlit (unrecognized pipeline)",
		};

		string? fallbackShaderGuid = null;
		if (pipeline is RenderPipelineKind.Hdrp or RenderPipelineKind.Custom)
		{
			// We cannot safely assume which SRP shader a project has when it is not
			// recognized as URP/built-in; use the self-contained unlit fallback instead.
			fallbackShaderGuid = Guid.NewGuid().ToString("N");
			string fallbackShaderDir = Path.Combine(assetsPath, "RipPatch", "FallbackShaders");
			string fallbackShaderFile = Path.Combine(fallbackShaderDir, "RipPatchFallbackUnlit.shader");
			Directory.CreateDirectory(fallbackShaderDir);
			WriteUtf8(fallbackShaderFile, FallbackShaderSource);
			WriteUtf8(fallbackShaderFile + ".meta", BuildShaderMeta(fallbackShaderGuid));
		}

		string fallbackShaderReference = pipeline switch
		{
			RenderPipelineKind.BuiltIn => BuiltInStandardReference,
			RenderPipelineKind.Urp => UrpLitReference,
			_ => $"m_Shader: {{fileID: 4800000, guid: {fallbackShaderGuid}, type: 3}}",
		};

		Dictionary<string, string> redirects = new(StringComparer.OrdinalIgnoreCase);
		HashSet<string> skippedFiles = new(StringComparer.OrdinalIgnoreCase);
		string fallbackMaterialsRoot = Path.Combine(assetsPath, "RipPatch", "FallbackMaterials");
		foreach ((string materialFile, string originalGuid, string originalName) in affected)
		{
			try
			{
				string relative = Path.GetRelativePath(assetsPath, materialFile);
				string relativeDir = Path.GetDirectoryName(relative) ?? string.Empty;
				string fallbackRelative = Path.Combine(relativeDir, originalName + "_Fallback.mat");
				string fallbackFile = Path.Combine(fallbackMaterialsRoot, fallbackRelative);
				Directory.CreateDirectory(Path.GetDirectoryName(fallbackFile)!);

				string text = File.ReadAllText(materialFile);
				string fallbackText = ShaderReferenceRegex.Replace(
					text,
					fallbackShaderReference,
					count: 1);
				if (pipeline is RenderPipelineKind.BuiltIn or RenderPipelineKind.Urp)
				{
					fallbackText = AddShaderPropertyAliases(fallbackText, pipeline);
				}
				WriteUtf8(fallbackFile, fallbackText);

				string fallbackGuid = Guid.NewGuid().ToString("N");
				WriteUtf8(fallbackFile + ".meta", BuildMaterialMeta(fallbackGuid));
				redirects[originalGuid] = fallbackGuid;
				skippedFiles.Add(Path.GetFullPath(materialFile));
				skippedFiles.Add(Path.GetFullPath(fallbackFile));
			}
			catch
			{
				// 单个材质回退失败不影响导出本身。
			}
		}

		if (redirects.Count == 0)
		{
			return 0;
		}
		LastPipeline = pipelineLabel;

		int redirectedFiles = 0;
		foreach (string file in Directory.EnumerateFiles(assetsPath, "*", SearchOption.AllDirectories))
		{
			if (!RedirectExtensions.Contains(Path.GetExtension(file)))
			{
				continue;
			}
			try
			{
				string fullPath = Path.GetFullPath(file);
				if (skippedFiles.Contains(fullPath))
				{
					continue;
				}
				string text = File.ReadAllText(file);
				if (!redirects.Keys.Any(guid => text.Contains(guid, StringComparison.OrdinalIgnoreCase)))
				{
					continue;
				}
				string updated = GuidReferenceRegex.Replace(text, match =>
				{
					string guid = match.Groups[1].Value;
					return redirects.TryGetValue(guid, out string? replacement)
						? $"guid: {replacement}"
						: match.Value;
				});
				if (!ReferenceEquals(updated, text) && updated != text)
				{
					WriteUtf8(file, updated);
					redirectedFiles++;
				}
			}
			catch
			{
				// 单个 prefab/scene 改写失败时保留原引用。
			}
		}

		Logger.Info(LogCategory.Export,
			$"[Fallback] generated {redirects.Count} fallback material(s), rewrote {redirectedFiles} file(s) from " +
			$"{affected.Count} material(s) using {degradedShaderGuids.Count} degraded shader(s); target shader: {pipelineLabel}");
		return redirects.Count;
	}

	private static RenderPipelineKind DetectPipeline(string projectRoot)
	{
		bool? customPipeline = null;
		string graphicsPath = Path.Combine(projectRoot, "ProjectSettings", "GraphicsSettings.asset");
		try
		{
			if (File.Exists(graphicsPath))
			{
				string text = File.ReadAllText(graphicsPath);
				Match match = CustomRenderPipelineRegex.Match(text);
				if (match.Success)
				{
					Match idMatch = FileIdRegex.Match(match.Groups["body"].Value);
					if (idMatch.Success && long.TryParse(idMatch.Groups[1].Value, out long fileId))
					{
						customPipeline = fileId != 0;
					}
				}
			}
		}
		catch
		{
			// 读不到 GraphicsSettings 时保守地按内置管线处理。
		}

		// m_CustomRenderPipeline 为 0：项目实际走内置管线，即使装了 URP 包也不应强行换 URP/Lit。
		if (customPipeline == false)
		{
			return RenderPipelineKind.BuiltIn;
		}

		bool hasUrp = HasManifestDependency(projectRoot, "com.unity.render-pipelines.universal");
		if (hasUrp)
		{
			return RenderPipelineKind.Urp;
		}
		if (HasManifestDependency(projectRoot, "com.unity.render-pipelines.high-definition"))
		{
			return RenderPipelineKind.Hdrp;
		}
		return customPipeline == true ? RenderPipelineKind.Custom : RenderPipelineKind.BuiltIn;
	}

	private static bool HasManifestDependency(string projectRoot, string packageName)
	{
		string manifestPath = Path.Combine(projectRoot, "Packages", "manifest.json");
		try
		{
			if (!File.Exists(manifestPath))
			{
				return false;
			}
			JsonNode? root = JsonNode.Parse(File.ReadAllText(manifestPath));
			return root?["dependencies"] is JsonObject dependencies && dependencies.ContainsKey(packageName);
		}
		catch
		{
			return false;
		}
	}

	/// <summary>
	/// Standard 用 _MainTex/_Color/_Glossiness，URP/Lit 用 _BaseMap/_BaseColor/_Smoothness。
	/// 只补常见别名；原材质里已有的属性保持不动，其他自定义属性由 Unity 忽略。
	/// </summary>
	private static string AddShaderPropertyAliases(string text, RenderPipelineKind pipeline)
	{
		if (pipeline == RenderPipelineKind.Urp)
		{
			text = EnsureAlias(text, "m_TexEnvs", "_MainTex", "_BaseMap");
			text = EnsureAlias(text, "m_Colors", "_Color", "_BaseColor");
			text = EnsureAlias(text, "m_Floats", "_Glossiness", "_Smoothness");
		}
		else if (pipeline == RenderPipelineKind.BuiltIn)
		{
			text = EnsureAlias(text, "m_TexEnvs", "_BaseMap", "_MainTex");
			text = EnsureAlias(text, "m_Colors", "_BaseColor", "_Color");
			text = EnsureAlias(text, "m_Floats", "_Smoothness", "_Glossiness");
		}
		return text;
	}

	private static string EnsureAlias(string text, string blockName, string sourceName, string targetName)
	{
		string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
		List<string> lines = text.Split(["\r\n", "\n"], StringSplitOptions.None).ToList();
		if (!TryFindModernBlock(lines, blockName, out int blockStart, out int blockEnd, out int headerIndent))
		{
			return text;
		}

		int entryIndent = headerIndent + 2;
		int sourceStart = -1;
		int sourceEnd = -1;
		for (int i = blockStart; i < blockEnd; i++)
		{
			if (GetIndent(lines[i]) != entryIndent || !TryGetEntryName(lines[i], out string? name))
			{
				continue;
			}
			if (name == targetName)
			{
				return text;
			}
			if (name == sourceName)
			{
				sourceStart = i;
				sourceEnd = FindEntryEnd(lines, i, blockEnd, entryIndent);
			}
		}
		if (sourceStart < 0)
		{
			return text;
		}

		List<string> clone = lines.GetRange(sourceStart, sourceEnd - sourceStart);
		clone[0] = ReplaceEntryName(clone[0], targetName);
		lines.InsertRange(sourceEnd, clone);
		return string.Join(newline, lines);
	}

	private static bool TryFindModernBlock(
		List<string> lines, string blockName, out int blockStart, out int blockEnd, out int headerIndent)
	{
		blockStart = 0;
		blockEnd = 0;
		headerIndent = 0;
		string header = blockName + ":";
		for (int i = 0; i < lines.Count; i++)
		{
			if (!string.Equals(lines[i].Trim(), header, StringComparison.Ordinal))
			{
				continue;
			}
			headerIndent = GetIndent(lines[i]);
			int end = i + 1;
			while (end < lines.Count)
			{
				string trimmed = lines[end].Trim();
				if (trimmed.Length > 0 && GetIndent(lines[end]) <= headerIndent)
				{
					break;
				}
				end++;
			}

			// serializedVersion 2 使用 data/first/second 或 "- first:" 列表；这里只支持现代映射格式。
			for (int k = i + 1; k < end; k++)
			{
				string trimmed = lines[k].Trim();
				if (trimmed == "data:" || trimmed.StartsWith('-'))
				{
					return false;
				}
			}

			blockStart = i + 1;
			blockEnd = end;
			return true;
		}
		return false;
	}

	private static int FindEntryEnd(List<string> lines, int entryStart, int blockEnd, int entryIndent)
	{
		for (int i = entryStart + 1; i < blockEnd; i++)
		{
			if (lines[i].Trim().Length > 0 && GetIndent(lines[i]) <= entryIndent)
			{
				return i;
			}
		}
		return blockEnd;
	}

	private static bool TryGetEntryName(string line, out string? name)
	{
		name = null;
		string trimmed = line.Trim();
		int colon = trimmed.IndexOf(':');
		if (colon <= 0)
		{
			return false;
		}
		string candidate = trimmed[..colon].Trim();
		if (candidate.Length == 0 || candidate.StartsWith('-') || candidate == "first")
		{
			return false;
		}
		name = candidate;
		return true;
	}

	private static string ReplaceEntryName(string line, string newName)
	{
		int colon = line.IndexOf(':');
		int index = 0;
		while (index < line.Length && char.IsWhiteSpace(line[index]))
		{
			index++;
		}
		return index < colon ? line[..index] + newName + line[colon..] : line;
	}

	private static int GetIndent(string line)
	{
		int indent = 0;
		foreach (char c in line)
		{
			if (c == ' ')
			{
				indent++;
			}
			else if (c == '\t')
			{
				indent += 4;
			}
			else
			{
				break;
			}
		}
		return indent;
	}

	private static void WriteUtf8(string path, string content)
	{
		File.WriteAllText(path, content, new UTF8Encoding(false));
	}

	private static string BuildShaderMeta(string guid) =>
		$$"""
		fileFormatVersion: 2
		guid: {{guid}}
		ShaderImporter:
		  externalObjects: {}
		  defaultTextures: []
		  nonModifiableTextures: []
		  userData: 
		  assetBundleName: 
		  assetBundleVariant: 
		""";

	private static string BuildMaterialMeta(string guid) =>
		$$"""
		fileFormatVersion: 2
		guid: {{guid}}
		NativeFormatImporter:
		  externalObjects: {}
		  mainObjectFileID: 2100000
		  userData: 
		  assetBundleName: 
		  assetBundleVariant: 
		""";

	// 同时提供 ForwardBase（内置管线）和 UniversalForward（URP）两个 pass。
	// 只做最简单的贴图 × 颜色，目标是不粉红、能看到模型；复杂光照交给用户换回原 Shader。
	private const string FallbackShaderSource = """
		Shader "RipPatch/FallbackUnlit"
		{
		    Properties
		    {
		        _MainTex ("Base (RGB)", 2D) = "white" {}
		        _Color ("Color", Color) = (1,1,1,1)
		        _BaseMap ("Base Map", 2D) = "white" {}
		        _BaseColor ("Base Color", Color) = (1,1,1,1)
		    }
		    SubShader
		    {
		        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
		        Pass
		        {
		            Tags { "LightMode"="ForwardBase" }
		            CGPROGRAM
		            #pragma vertex vert
		            #pragma fragment frag
		            #include "UnityCG.cginc"
		            sampler2D _MainTex;
		            sampler2D _BaseMap;
		            fixed4 _Color;
		            fixed4 _BaseColor;
		            struct appdata_t { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
		            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
		            v2f vert (appdata_t v)
		            {
		                v2f o;
		                o.pos = UnityObjectToClipPos(v.vertex);
		                o.uv = v.uv;
		                return o;
		            }
		            fixed4 frag (v2f i) : SV_Target
		            {
		                fixed4 c = tex2D(_MainTex, i.uv) * _Color;
		                c *= tex2D(_BaseMap, i.uv) * _BaseColor;
		                return c;
		            }
		            ENDCG
		        }
		        Pass
		        {
		            Tags { "LightMode"="UniversalForward" }
		            CGPROGRAM
		            #pragma vertex vert
		            #pragma fragment frag
		            #include "UnityCG.cginc"
		            sampler2D _MainTex;
		            sampler2D _BaseMap;
		            fixed4 _Color;
		            fixed4 _BaseColor;
		            struct appdata_t { float4 vertex : POSITION; float2 uv : TEXCOORD0; };
		            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
		            v2f vert (appdata_t v)
		            {
		                v2f o;
		                o.pos = UnityObjectToClipPos(v.vertex);
		                o.uv = v.uv;
		                return o;
		            }
		            fixed4 frag (v2f i) : SV_Target
		            {
		                fixed4 c = tex2D(_MainTex, i.uv) * _Color;
		                c *= tex2D(_BaseMap, i.uv) * _BaseColor;
		                return c;
		            }
		            ENDCG
		        }
		    }
		}
		""";
}
