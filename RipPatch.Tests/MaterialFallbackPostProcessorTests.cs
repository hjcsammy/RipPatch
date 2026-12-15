using System.Text.RegularExpressions;
using NUnit.Framework;
using RipPatch.Patches;

namespace RipPatch.Tests;

public class MaterialFallbackPostProcessorTests
{
	private const string ShaderGuid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
	private const string MaterialGuid = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
	private const string TextureGuid = "11111111111111111111111111111111";

	[Test]
	public void Run_builtin_uses_standard_and_adds_maintex_color_glossiness_aliases()
	{
		WithProject(urp: false, materialText:
			$$"""
			Material:
			  m_Name: Bad
			  m_Shader: {fileID: 4800000, guid: {{ShaderGuid}}, type: 3}
			  m_SavedProperties:
			    serializedVersion: 3
			    m_TexEnvs:
			      _BaseMap:
			        m_Texture: {fileID: 2800000, guid: {{TextureGuid}}, type: 3}
			        m_Scale: {x: 1, y: 1}
			        m_Offset: {x: 0, y: 0}
			    m_Ints: {}
			    m_Floats:
			      _Smoothness: 0.5
			    m_Colors:
			      _BaseColor: {r: 1, g: 0.5, b: 0.25, a: 1}
			""", out string root, out string assets);

		try
		{
			int created = MaterialFallbackPostProcessor.Run(
				root,
				new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
				{
					[Path.Combine(assets, "Shaders", "Bad.shader")] = "Bad",
				});

			Assert.That(created, Is.EqualTo(1));
			string fallbackMaterial = Path.Combine(
				assets, "RipPatch", "FallbackMaterials", "Materials", "Bad_Fallback.mat");
			string fallbackText = File.ReadAllText(fallbackMaterial);
			Assert.That(fallbackText, Does.Contain("m_Shader: {fileID: 46, guid: 0000000000000000f000000000000000, type: 0}"));
			Assert.That(fallbackText, Does.Contain("_MainTex:"));
			Assert.That(fallbackText, Does.Contain(TextureGuid));
			Assert.That(fallbackText, Does.Contain("_Color: {r: 1, g: 0.5, b: 0.25, a: 1}"));
			Assert.That(fallbackText, Does.Contain("_Glossiness: 0.5"));
			Assert.That(File.Exists(Path.Combine(assets, "RipPatch", "FallbackShaders", "RipPatchFallbackUnlit.shader")), Is.False);

			string fallbackGuid = ExtractGuid(File.ReadAllText(fallbackMaterial + ".meta"));
			string prefab = File.ReadAllText(Path.Combine(assets, "Prefabs", "Bad.prefab"));
			Assert.That(prefab, Does.Contain(fallbackGuid));
			Assert.That(prefab, Does.Not.Contain(MaterialGuid));
		}
		finally
		{
			Delete(root);
		}
	}

	[Test]
	public void Run_urp_uses_urp_lit_and_adds_base_property_aliases()
	{
		WithProject(urp: true, materialText:
			$$"""
			Material:
			  m_Name: Bad
			  m_Shader: {fileID: 4800000, guid: {{ShaderGuid}}, type: 3}
			  m_SavedProperties:
			    serializedVersion: 3
			    m_TexEnvs:
			      _MainTex:
			        m_Texture: {fileID: 2800000, guid: {{TextureGuid}}, type: 3}
			        m_Scale: {x: 1, y: 1}
			        m_Offset: {x: 0, y: 0}
			    m_Ints: {}
			    m_Floats:
			      _Glossiness: 0.5
			    m_Colors:
			      _Color: {r: 1, g: 0.5, b: 0.25, a: 1}
			""", out string root, out string assets);

		try
		{
			int created = MaterialFallbackPostProcessor.Run(
				root,
				new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
				{
					[Path.Combine(assets, "Shaders", "Bad.shader")] = "Bad",
				});

			Assert.That(created, Is.EqualTo(1));
			string fallbackMaterial = Path.Combine(
				assets, "RipPatch", "FallbackMaterials", "Materials", "Bad_Fallback.mat");
			string fallbackText = File.ReadAllText(fallbackMaterial);
			Assert.That(fallbackText, Does.Contain("m_Shader: {fileID: 4800000, guid: 933532a4fcc9baf4fa0491de14d08ed7, type: 3}"));
			Assert.That(fallbackText, Does.Contain("_BaseMap:"));
			Assert.That(fallbackText, Does.Contain(TextureGuid));
			Assert.That(fallbackText, Does.Contain("_BaseColor: {r: 1, g: 0.5, b: 0.25, a: 1}"));
			Assert.That(fallbackText, Does.Contain("_Smoothness: 0.5"));
		}
		finally
		{
			Delete(root);
		}
	}

	private static void WithProject(bool urp, string materialText, out string root, out string assets)
	{
		root = Path.Combine(Path.GetTempPath(), "rippatch-fallback-" + Guid.NewGuid().ToString("N"));
		string project = Path.Combine(root, "ExportedProject");
		assets = Path.Combine(project, "Assets");
		string shaderDir = Path.Combine(assets, "Shaders");
		string materialDir = Path.Combine(assets, "Materials");
		string prefabDir = Path.Combine(assets, "Prefabs");
		Directory.CreateDirectory(shaderDir);
		Directory.CreateDirectory(materialDir);
		Directory.CreateDirectory(prefabDir);
		Directory.CreateDirectory(Path.Combine(project, "Packages"));
		Directory.CreateDirectory(Path.Combine(project, "ProjectSettings"));

		if (urp)
		{
			File.WriteAllText(
				Path.Combine(project, "Packages", "manifest.json"),
				"""{"dependencies":{"com.unity.render-pipelines.universal":"14.0.0"}}""");
			File.WriteAllText(
				Path.Combine(project, "ProjectSettings", "GraphicsSettings.asset"),
				"GraphicsSettings:\n  m_CustomRenderPipeline: {fileID: 11400000, guid: 99999999999999999999999999999999, type: 2}\n");
		}
		else
		{
			File.WriteAllText(
				Path.Combine(project, "ProjectSettings", "GraphicsSettings.asset"),
				"GraphicsSettings:\n  m_CustomRenderPipeline: {fileID: 0}\n");
		}

		string shaderFile = Path.Combine(shaderDir, "Bad.shader");
		string materialFile = Path.Combine(materialDir, "Bad.mat");
		string prefabFile = Path.Combine(prefabDir, "Bad.prefab");
		File.WriteAllText(shaderFile, "Shader \"Bad\" {}");
		File.WriteAllText(shaderFile + ".meta", $"fileFormatVersion: 2\nguid: {ShaderGuid}\n");
		File.WriteAllText(materialFile, materialText);
		File.WriteAllText(materialFile + ".meta", $"fileFormatVersion: 2\nguid: {MaterialGuid}\n");
		File.WriteAllText(prefabFile, $"m_Materials:\n- {{fileID: 2100000, guid: {MaterialGuid}, type: 2}}\n");
	}

	private static void Delete(string root)
	{
		if (Directory.Exists(root))
		{
			Directory.Delete(root, recursive: true);
		}
	}

	private static string ExtractGuid(string meta)
	{
		Match match = Regex.Match(meta, @"guid:\s*([0-9a-f]{32})");
		Assert.That(match.Success, Is.True);
		return match.Groups[1].Value;
	}
}
