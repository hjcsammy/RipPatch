using AssetRipper.Assets;
using AssetRipper.Export.Configuration;
using AssetRipper.Export.Modules.Textures;
using AssetRipper.Export.UnityProjects;
using AssetRipper.GUI.Web;
using AssetRipper.Import.Logging;
using AssetRipper.IO.Files;
using AssetRipper.Processing;
using AssetRipper.SourceGenerated.Classes.ClassID_189;
using AssetRipper.SourceGenerated.Classes.ClassID_213;
using AssetRipper.SourceGenerated.Extensions;
using RipPatch.Sprites;

namespace RipPatch.Api;

/// <summary>
/// 单张图片的导出细节。资源类型不变，但美术最常调的三个东西都在这里：格式、原格式、缩放。
/// </summary>
/// <param name="Format">
/// 指定输出格式。为空 = PNG（与右键导出历来的行为一致，也和设置页的默认值一致）。
/// 传值时不看全局设置，用于「我要一张 jpg 发给同事」这类一次性需求。
/// </param>
/// <param name="OriginalSize">
/// 保留原始格式：对 Image 类资源来说，按它自己记录的扩展名（png/jpg/bmp…）输出。
/// 默认关闭，因为右键导出历来就是统一的 PNG；「导出原尺寸」菜单项会打开它。
/// </param>
/// <param name="Scale">缩放倍数。1.0 = 原尺寸。</param>
public readonly record struct ExportOptionsImage(ImageExportFormat? Format, bool OriginalSize, double Scale)
{
    public static ExportOptionsImage Default => new(null, OriginalSize: false, 1.0);

    public static ExportOptionsImage Original => new(null, OriginalSize: true, 1.0);

    /// <summary>把常见的输入（"0.5"、"50%"）解析成倍数。解析不出来返回 null。</summary>
    public static double? ParseScale(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string trimmed = text.Trim();
        bool percent = trimmed.EndsWith('%');
        if (percent)
        {
            trimmed = trimmed[..^1].Trim();
        }

        if (!double.TryParse(trimmed, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double value))
        {
            return null;
        }

        if (percent)
        {
            value /= 100.0;
        }

        return value;
    }
}

/// <summary>批量导出时的文件名与目录策略。全部可选，默认保持逐字节的原有行为。</summary>
/// <param name="Strategy">命名方式。见 <see cref="AssetNaming"/>。</param>
/// <param name="Index">
/// 这一项在整批里的序号（从 0 开始）。只在 <see cref="AssetNaming.Numbered"/> 时用来生成 <c>001_</c> 前缀，
/// 保证按资源管理器排序时和界面里看到的顺序一致。
/// </param>
public sealed record AssetExportPlan(AssetNaming Strategy, int? Index)
{
    public static AssetExportPlan OriginalOnly { get; } = new(AssetNaming.Original, null);
}

/// <summary>文件名策略。</summary>
public enum AssetNaming
{
    /// <summary>资源名。原有行为。</summary>
    Original,

    /// <summary><c>001_资源名</c>：按目录浏览时顺序稳定。</summary>
    Numbered,
}

/// <summary>
/// 单资源导出：把一个资源直接写成<b>一个文件</b>，写进用户选的目录。
///
/// <para><b>绝不删除任何目录或文件。</b>早期版本在这里用
/// <c>Directory.Delete(target, true)</c> 清空目标目录——用户选了桌面，
/// 整个桌面就被清空了。这类操作不可恢复（不进回收站），所以现在改为：
/// <list type="bullet">
/// <item>只在目标目录里<b>新建一个文件</b>（同名时加序号，不覆盖别人的文件）；</item>
/// <item>目录本身不存在才创建，已存在就原样用；</item>
/// <item>危险位置（盘符根、用户主目录、桌面、系统目录）直接拒绝写入。</item>
/// </list></para>
///
/// <para><b>导出的是裸资源。</b>图片是 png、模型是 glb、音频保持原格式、文本是 txt，
/// 不再生成 <c>.meta</c> 和整个 Unity 工程骨架——需要完整工程的用整包导出。</para>
/// </summary>
internal static class SingleAssetExporter
{
    /// <summary>缩放下限。再小就没有意义，而且容易让人以为导出失败了。</summary>
    public const double MinScale = 0.05;

    /// <summary>缩放上限。放大只会变糊，但统一尺寸的底图偶尔有人要。</summary>
    public const double MaxScale = 8.0;

    /// <summary>
    /// 把 <paramref name="asset"/> 写成一个文件放进 <paramref name="outputDirectory"/>。
    /// </summary>
    /// <returns>写出的文件完整路径。</returns>
    public static string ExportFile(IUnityObjectBase asset, string outputDirectory)
        => ExportFile(asset, outputDirectory, ExportOptionsImage.Default, AssetExportPlan.OriginalOnly, fileName: null, subfolder: null);

    /// <summary>
    /// 带选项的导出。右键菜单、批量导出、以及将来可能的「导出所选到子目录」共用这一条。
    /// </summary>
    /// <param name="asset">要导出的资源。</param>
    /// <param name="outputDirectory">目标根目录。</param>
    /// <param name="options">图片格式与缩放。</param>
    /// <param name="plan">文件名策略。</param>
    /// <param name="fileName">用户指定的文件名（不含扩展名）。为空则按 <paramref name="plan"/> 生成。</param>
    /// <param name="subfolder">在 <paramref name="outputDirectory"/> 下再套一层目录。已存在的原样使用。</param>
    public static string ExportFile(
        IUnityObjectBase asset,
        string outputDirectory,
        ExportOptionsImage options,
        AssetExportPlan plan,
        string? fileName,
        string? subfolder)
    {
        string directory = Path.GetFullPath(outputDirectory);

        // 危险位置（盘符根 / 桌面 / 用户目录 / 系统目录）直接拒绝。
        // 注意：这里只写文件，不会删目录，但把这些位置当默认落点仍然是错误的选择。
        if (ExportPathGuard.Check(directory) is { } refusal)
        {
            throw new InvalidOperationException(refusal);
        }

        double scale = IsImageLike(asset) ? ClampScale(options.Scale) : 1.0;

        (string extension, Func<byte[]> producer) = ChooseProducer(asset, options, scale);
        byte[] bytes;
        try
        {
            bytes = producer();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"导出失败：{ex.Message}", ex);
        }

        if (bytes.Length == 0)
        {
            throw new InvalidOperationException("这个资源无法转成文件（内容为空或不受支持）。");
        }

        if (!string.IsNullOrWhiteSpace(subfolder))
        {
            // 子目录只做一层，且必须落在用户选的根目录之下。
            string child = SanitizeFileNameComponent(subfolder!);
            if (child.Length > 0)
            {
                directory = Path.Join(directory, child);
            }
        }

        if (!Directory.Exists(directory))
        {
            // 只创建用户明确指出的那一层。
            Directory.CreateDirectory(directory);
        }

        string name = string.IsNullOrWhiteSpace(fileName)
            ? BuildFileName(asset, extension, plan)
            : SanitizeFileNameComponent(fileName!);
        if (name.Length == 0)
        {
            name = $"{asset.ClassName}_{asset.PathID}";
        }

        string filePath = UniquePath(directory, $"{name}.{extension}");
        File.WriteAllBytes(filePath, bytes);

        Logger.Info(LogCategory.Export,
            $"Exported single asset: {asset.ClassName} '{asset.GetBestName()}' -> {filePath} ({bytes.Length} bytes)");
        return filePath;
    }

    /// <summary>这个资源导出时会不会走图片分支（Sprite / 各类 Texture）。</summary>
    public static bool IsImageLike(IUnityObjectBase asset) => asset is ISprite or IImageTexture;

    /// <summary>缩放倍数归一到 [<see cref="MinScale"/>, <see cref="MaxScale"/>]；非法值按 1.0。</summary>
    public static double ClampScale(double scale)
    {
        if (double.IsNaN(scale) || double.IsInfinity(scale) || scale <= 0.0)
        {
            return 1.0;
        }
        return Math.Clamp(scale, MinScale, MaxScale);
    }

    /// <summary>
    /// 图片输出格式。优先级：显式指定 &gt; 原始格式（仅当 <see cref="ExportOptionsImage.OriginalSize"/>）&gt; PNG。
    ///
    /// <para>不看全局「图片格式」设置：右键导出是「我要一张图」，不是「我要一个 Unity 工程」，
    /// 工程级设置（比如导出成 TGA 给美术流程用）反过来影响单图导出会让人措手不及。</para>
    /// </summary>
    public static (ImageExportFormat Format, string Extension) ResolveImageFormat(
        IUnityObjectBase asset,
        ExportOptionsImage options,
        double scale)
    {
        if (options.Format is { } explicitFormat)
        {
            return (explicitFormat, explicitFormat.GetFileExtension());
        }

        // 缩放必然要重新编码，这时「保留原格式」没有意义。
        if (options.OriginalSize && scale == 1.0
            && ImageExportFormat.TryGetFromExtension(asset.GetBestExtension(), out ImageExportFormat original))
        {
            return (original, original.GetFileExtension());
        }

        return (ImageExportFormat.Png, "png");
    }

    /// <summary>按资源类型挑转换器。只处理能直接落成常见文件的类型。</summary>
    private static (string Extension, Func<byte[]> Producer) ChooseProducer(
        IUnityObjectBase asset,
        ExportOptionsImage options,
        double scale)
    {
        // 先单独处理 Sprite：右键「导出这一个」期望的是一张小图，
        // 而不是整页图集。素材被打进 SpriteAtlas 时这一条尤其重要。
        if (asset is ISprite sprite && CanExportSprite(sprite))
        {
            (ImageExportFormat format, string extension) = ResolveImageFormat(asset, options, scale);
            return (extension, () => ExportSpriteImage(sprite, format, scale));
        }

        if (AssetProbe.HasImage(asset))
        {
            (ImageExportFormat format, string extension) = ResolveImageFormat(asset, options, scale);
            return (extension, () =>
            {
                DirectBitmap? bitmap = AssetProbe.GetBitmap(asset);
                if (bitmap is null || bitmap.IsEmpty)
                {
                    throw new InvalidOperationException("图片无法解码。");
                }

                // Texture 的像素格式不固定（RGB8 / RGBA8 / 浮点…），逐通道取字节说明不了
                // 它是什么颜色类型，所以这里不做重采样，按原始尺寸导出，并在日志里说明一次。
                if (scale != 1.0)
                {
                    Logger.Warning(LogCategory.Export,
                        $"Scaling applies to Sprites only; '{asset.GetBestName()}' is exported at its native size.");
                }

                return EncodeBitmap(bitmap, format);
            });
        }

        if (AssetProbe.HasModel(asset))
        {
            return ("glb", () => AssetProbe.GetModelBytes(asset)
                ?? throw new InvalidOperationException("模型无法解码。"));
        }

        if (AssetProbe.HasAudio(asset))
        {
            return ("wav", () =>
            {
                (byte[] Data, string Mime)? audio = AssetProbe.GetAudioBytes(asset, null);
                if (audio is null)
                {
                    throw new InvalidOperationException("音频无法解码。");
                }
                return audio.Value.Data;
            });
        }

        if (AssetProbe.HasVideo(asset))
        {
            return ("mp4", () =>
            {
                (byte[] Data, string Mime)? video = AssetProbe.GetVideoBytes(asset);
                if (video is null)
                {
                    throw new InvalidOperationException("视频无法读取。");
                }
                return video.Value.Data;
            });
        }

        if (AssetProbe.HasFont(asset))
        {
            return ("ttf", () =>
            {
                (byte[] Data, string Mime)? font = AssetProbe.GetFontBytes(asset);
                if (font is null)
                {
                    throw new InvalidOperationException("字体无法读取。");
                }
                return font.Value.Data;
            });
        }

        if (AssetProbe.HasText(asset))
        {
            return ("txt", () =>
            {
                string? text = AssetProbe.GetText(asset);
                if (text is null)
                {
                    throw new InvalidOperationException("文本无法读取。");
                }
                return System.Text.Encoding.UTF8.GetBytes(text);
            });
        }

        // 兜底：有原始字节就写原始字节。
        return ("bin", () =>
        {
            (byte[] Data, string Mime)? raw = AssetProbe.GetRawBytes(asset);
            if (raw is null)
            {
                throw new InvalidOperationException(
                    $"这个类型（{asset.ClassName}）没有可以直接导出的文件形式。");
            }
            return raw.Value.Data;
        });
    }

    /// <summary>Sprite 能否单独导出成图片（只做不解码的前置检查）。</summary>
    private static bool CanExportSprite(ISprite sprite)
    {
        try
        {
            return sprite.RD.Texture.TryGetAsset(sprite.Collection) is not null
                && sprite.RD.TextureRect.Width > 0.0F
                && sprite.RD.TextureRect.Height > 0.0F;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 只导出 Sprite 自己那一块像素（裁切 + 回正 + Tight 抠图）。
    ///
    /// <para>解码器给的是 RGBA32（4 字节/像素），所以这里可以「先缩放、再按原尺寸重新包成
    /// DirectBitmap」，编码器看到的仍是一张普通的 RGBA 图，输出格式与不缩放时完全一致。</para>
    /// </summary>
    private static byte[] ExportSpriteImage(ISprite sprite, ImageExportFormat format, double scale)
    {
        if (!SpriteImageDecoder.TryDecode(sprite, out byte[] pixels, out int width, out int height))
        {
            throw new InvalidOperationException("这个 Sprite 无法解码成图片。");
        }

        if (scale == 1.0)
        {
            return EncodeBitmap(SpriteImageDecoder.ToBitmap(pixels, width, height), format);
        }

        byte[] resized = ResampleRgba(pixels, width, height, scale, 4, out int outWidth, out int outHeight);
        return EncodeBitmap(SpriteImageDecoder.ToBitmap(resized, outWidth, outHeight), format);
    }

    private static byte[] EncodeBitmap(DirectBitmap bitmap, ImageExportFormat format)
    {
        using MemoryStream stream = new();
        bitmap.Save(stream, format);
        return stream.ToArray();
    }

    /// <summary>
    /// 最近邻重采样（RGBA / RGB 通用）。
    ///
    /// <para><b>为什么是最近邻。</b>像素画和 UI 切图占了这类数据的大头：缩小时最近邻会把
    /// 「像素边缘」保留成硬边，正是美术检查九宫格和描边时想要的样子；双线性会把边缘糊成灰晕。
    /// 而且它没有任何第三方依赖，结果可复现（同样的输入永远得到同样的字节）。</para>
    /// </summary>
    public static byte[] ResampleRgba(byte[] source, int width, int height, double scale, int channels, out int outWidth, out int outHeight)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);

        scale = ClampScale(scale);
        outWidth = Math.Max(1, (int)Math.Round(width * scale));
        outHeight = Math.Max(1, (int)Math.Round(height * scale));

        if (outWidth == width && outHeight == height)
        {
            return source;
        }

        byte[] target = new byte[outWidth * outHeight * channels];
        for (int y = 0; y < outHeight; y++)
        {
            // 直接按整数比例映射源行/列，避免逐像素浮点乘法。
            int sy = Math.Min(height - 1, (int)((long)y * height / outHeight));
            int srcRow = sy * width * channels;
            int dstRow = y * outWidth * channels;
            for (int x = 0; x < outWidth; x++)
            {
                int sx = Math.Min(width - 1, (int)((long)x * width / outWidth));
                int src = srcRow + sx * channels;
                int dst = dstRow + x * channels;
                for (int c = 0; c < channels; c++)
                {
                    target[dst + c] = source[src + c];
                }
            }
        }
        return target;
    }

    /// <summary>
    /// 文件名。三种策略：
    /// <list type="bullet">
    /// <item><c>original</c>：资源名（原有行为）。</item>
    /// <item><c>numbered</c>：<c>001_名字</c>，按目录浏览时顺序稳定，方便一屏看完整套图。</item>
    /// </list>
    /// 扩展名重复的不再追加（资源名常常自带 <c>.png</c>），避免 <c>a.png.png</c>。
    /// </summary>
    private static string BuildFileName(IUnityObjectBase asset, string extension, AssetExportPlan plan)
    {
        string name = SanitizeFileNameComponent(SafeBestName(asset));
        if (name.Length == 0)
        {
            name = $"{asset.ClassName}_{asset.PathID}";
        }

        if (name.EndsWith($".{extension}", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^(extension.Length + 1)];
        }

        if (plan.Strategy == AssetNaming.Numbered && plan.Index is { } index)
        {
            return $"{index + 1:000}_{name}";
        }
        return name;
    }

    private static string SafeBestName(IUnityObjectBase asset)
    {
        try
        {
            return asset.GetBestName();
        }
        catch
        {
            return asset.ClassName;
        }
    }

    /// <summary>剔掉 Windows 不允许的字符并截断。空名由调用方兜底。</summary>
    private static string SanitizeFileNameComponent(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        foreach (char invalid in Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }

        name = name.Trim().TrimEnd('.');
        if (name.Length > 120)
        {
            name = name[..120];
        }
        return name;
    }

    /// <summary>
    /// 同名文件已存在时加 (1)、(2) 后缀，而不是覆盖别人的文件。
    /// </summary>
    private static string UniquePath(string directory, string fileName)
    {
        string path = Path.Join(directory, fileName);
        if (!File.Exists(path))
        {
            return path;
        }

        string stem = Path.GetFileNameWithoutExtension(fileName);
        string extension = Path.GetExtension(fileName);
        for (int i = 1; i < 1000; i++)
        {
            string candidate = Path.Join(directory, $"{stem} ({i}){extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        // 极端情况下用时间戳兜底。
        return Path.Join(directory, $"{stem} ({DateTime.Now:HHmmss}){extension}");
    }
}
