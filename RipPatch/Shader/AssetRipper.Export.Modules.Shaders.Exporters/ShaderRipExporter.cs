using System.Text;
using System.Threading;
using AssetRipper.Assets;
using AssetRipper.Export.Modules.Shaders.Exporters;
using AssetRipper.Export.Modules.Shaders.Exporters.DirectX;
using AssetRipper.Export.Modules.Shaders.Exporters.USCDirectX;
using AssetRipper.Export.UnityProjects;
using AssetRipper.Export.UnityProjects.Shaders;
using AssetRipper.Import.Logging;
using AssetRipper.IO.Files;
using AssetRipper.SourceGenerated.Classes.ClassID_48;
using AssetRipper.SourceGenerated.Extensions.Enums.Shader;
using ShaderRipper;

namespace RipPatch.Shader.AssetRipper.Export.Modules.Shaders.Exporters;

/// <summary>
/// Bridges AssetRipper to the ShaderRipper decompiler, in process.
/// </summary>
/// <remarks>
/// The library is referenced directly (see the ProjectReference in the csproj), so
/// nothing is spawned and no files are staged: the asset's own blob goes to
/// <see cref="ShaderDecompiler.Translate"/> and the returned ShaderLab text is
/// written straight to the export stream.
///
/// If the library cannot produce a file -- an unsupported backend, a payload that
/// does not decode, or a ShaderLab body the grammar rejects -- the export falls
/// back to <see cref="ShaderDisassemblyExporter"/>, which at least yields the raw
/// GLSL in a GLSLPROGRAM wrapper.
/// </remarks>
public sealed class ShaderRipperExporter : ShaderExporterBase
{
    private static ShaderDisassemblyExporter? _fallbackExporter;
    private static int _reported;
    private static readonly object s_qualityLock = new();
    private static readonly Dictionary<string, string> s_degradedPaths = new(StringComparer.OrdinalIgnoreCase);

    public override bool Export(IExportContainer container, IUnityObjectBase asset,
                                string path, FileSystem fileSystem)
    {
            Interlocked.Increment(ref _calls);
            bool produced = TryProduce(asset, AppState.ShaderAsm, out string? text,
                out ShaderResult? result, out bool usedGlslFallback);
            if (AppState.ShaderAsm && asset is IShader shader)
            {
                // 原始产物与反编译结果互不影响：即使翻译失败、退回 GLSL 文本，
                // 这份字节/文本仍然值得保留下来。
                try
                {
                    ShaderAsmExporter.Export(shader, path, fileSystem, result?.DxbcPrograms);
                }
                catch (Exception e)
                {
                    ShaderAsmExporter.Fail(shader.Name, "export", e);
                }
            }

            if (produced)
            {
                using Stream stream = fileSystem.File.Create(path);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                writer.Write(text);
                if (usedGlslFallback)
                {
                    Interlocked.Increment(ref _glslFallback);
                    RecordDegraded(path, asset);
                }
                else
                {
                    Interlocked.Increment(ref _fullDecompiled);
                }
                return true;
            }

            Interlocked.Increment(ref _disassemblyFallback);
            RecordDegraded(path, asset);
            return Fallback(container, asset, path, fileSystem);
        }

        private static int _calls, _fullDecompiled, _glslFallback, _disassemblyFallback, _nullModel, _threw;

        /// <summary>每次导出后展示的 Shader 反编译统计。</summary>
        public readonly record struct ShaderExportStats(
            int Calls,
            int FullDecompiled,
            int GlslFallback,
            int DisassemblyFallback,
            int NullModel,
            int Threw);

        public static ShaderExportStats GetStats() => new(
            Volatile.Read(ref _calls),
            Volatile.Read(ref _fullDecompiled),
            Volatile.Read(ref _glslFallback),
            Volatile.Read(ref _disassemblyFallback),
            Volatile.Read(ref _nullModel),
            Volatile.Read(ref _threw));

        /// <summary>导出过程中产生了降级/失败 Shader 的资源路径，路径是实际写出文件的路径。</summary>
        public static IReadOnlyDictionary<string, string> GetDegradedPaths()
        {
            lock (s_qualityLock)
            {
                return new Dictionary<string, string>(s_degradedPaths, StringComparer.OrdinalIgnoreCase);
            }
        }

        public static void ResetStats()
        {
            Interlocked.Exchange(ref _calls, 0);
            Interlocked.Exchange(ref _fullDecompiled, 0);
            Interlocked.Exchange(ref _glslFallback, 0);
            Interlocked.Exchange(ref _disassemblyFallback, 0);
            Interlocked.Exchange(ref _nullModel, 0);
            Interlocked.Exchange(ref _threw, 0);
            Interlocked.Exchange(ref _reported, 0);
            lock (s_qualityLock)
            {
                s_degradedPaths.Clear();
            }
        }

        private static void RecordDegraded(string path, IUnityObjectBase asset)
        {
            string name;
            try
            {
                name = asset.GetBestName();
            }
            catch
            {
                name = asset.ClassName;
            }
            lock (s_qualityLock)
            {
                s_degradedPaths[path] = name;
            }
        }

        /// <summary>
        /// 健康检查用：不把结果计入导出统计，只判断能否反编译以及是否退回 GLSL。
        /// 字段结构/资源数据在导入后不变，健康检查可以安全地调用它。
        /// </summary>
        public static bool TryDecompileForHealth(IUnityObjectBase asset, out bool fullDecompile)
        {
            fullDecompile = false;
            if (!TryProduce(asset, false, out _, out _, out bool usedGlslFallback, trackStats: false))
            {
                return false;
            }
            fullDecompile = !usedGlslFallback;
            return true;
        }

        /// <summary>
        /// 把 shader 反编译成 ShaderLab 文本，供 UI 预览使用（不落盘）。
        /// 与 <see cref="Export"/> 走同一个 <see cref="TryProduce"/>，
        /// 所以预览看到的内容与导出到磁盘的文件逐字节一致。
        /// </summary>
        /// <returns>成功时返回文本；两条路径都失败时返回 null。</returns>
        public static string? TryDecompile(IUnityObjectBase asset)
        {
        return TryProduce(asset, false, out string? text, out _, out _, trackStats: false) ? text : null;
        }

        /// <summary>
        /// The one place the shader text is produced, shared by export and preview.
        /// ShaderRipper first (full decompile); on failure the GLSL disassembly is
        /// rendered into memory as the fallback, matching what
        /// <see cref="Fallback"/> would have written to disk.
        /// </summary>
        private static bool TryProduce(IUnityObjectBase asset, bool includeDxbc,
            out string? text, out ShaderResult? result, out bool usedGlslFallback, bool trackStats = true)
        {
            text = null;
            result = null;
            usedGlslFallback = false;
            if (asset is not IShader shader)
                return false;

            try
            {
                ShaderModel? model = ShaderModelBridge.From(shader, PlatformExporter);
                if (model == null)
                {
                    if (trackStats)
                    {
                        Interlocked.Increment(ref _nullModel);
                    }
                }
                else
                {
                    result = ShaderDecompiler.Translate(model, includeDxbc);
                    if (result.Ok && !string.IsNullOrEmpty(result.ShaderLab))
                    {
                        text = result.ShaderLab;
                        return true;
                    }
                    if (result.Notes.Count > 0 && _reported++ < 10)
                        Console.WriteLine($"[ShaderRipper] {shader.Name}: {string.Join("; ", result.Notes)}");
                }
        }
            catch (Exception e)
            {
                if (trackStats)
                {
                    Interlocked.Increment(ref _threw);
                }
                Console.WriteLine($"[ShaderRipper] {shader.Name}: {e.GetType().Name}: {e.Message}");
            }

            // 退回反汇编：把 GLSL 包在 GLSLPROGRAM 里，至少能看到真实程序。
            try
            {
                using MemoryStream stream = new();
                new ShaderDisassemblyExporter().ExportRawText(shader, stream);
                string raw = Encoding.UTF8.GetString(stream.ToArray());
                if (string.IsNullOrWhiteSpace(raw)) return false;
                text = raw;
                usedGlslFallback = true;
                return true;
            }
            catch (Exception e)
            {
                Console.WriteLine($"[ShaderRipper] disassembly failed for {shader.Name}: {e.GetType().Name}: {e.Message}");
                return false;
            }
        }

            /// <summary>Called once the export finishes, so a silent failure is still visible.</summary>
            public static void ReportTally()
            {
                ShaderExportStats stats = GetStats();
                Logger.Info(LogCategory.Export,
                    $"[ShaderRipper] export tally: calls={stats.Calls} decompiled={stats.FullDecompiled} " +
                    $"glslFallback={stats.GlslFallback} disassemblyFallback={stats.DisassemblyFallback} " +
                    $"nullModel={stats.NullModel} threw={stats.Threw}");
                if (AppState.ShaderAsm)
                {
                    ShaderAsmExporter.ReportTally();
                }
            }

    /// <summary>
    /// The text exporters <see cref="ShaderWriter"/> needs.  They are never used to
    /// emit anything here -- this class reads only the decompressed program bytes --
    /// but the writer requires a factory, and reusing the standard one keeps the
    /// blob layout identical to AssetRipper's own path.
    /// </summary>
    private static ShaderTextExporter PlatformExporter(GPUPlatform platform) => platform switch
    {
        GPUPlatform.D3D9 or GPUPlatform.D3D11 or GPUPlatform.D3D11_9x =>
            new ShaderDXExporter(platform),
        GPUPlatform.Vulkan => new ShaderUnknownExporter(platform),
        GPUPlatform.Gles3x or GPUPlatform.GlCore or GPUPlatform.None =>
            new ShaderGLESExporter(),
        GPUPlatform.Metal => new ShaderMetalExporter(),
        _ => new ShaderUnknownExporter(platform),
    };

    private static bool Fallback(IExportContainer container, IUnityObjectBase asset,
                                 string path, FileSystem fileSystem)
    {
        _fallbackExporter ??= new ShaderDisassemblyExporter();
        return _fallbackExporter.Export(container, asset, path, fileSystem);
    }
}
