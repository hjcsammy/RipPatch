using RipPatch.Api;
using NUnit.Framework;

namespace RipPatch.Tests;

/// <summary>
/// 单资源导出的「按需」参数：缩放比例解析、图片格式、文件名。
///
/// <para>这些逻辑服务于右键菜单里新增的「导出原尺寸」「按用途导出」，
/// 出错的表现很隐蔽：比例解析错就默默按 1.0 导出一张原尺寸的图，
/// 文件名去重没做就变成 <c>a.png.png</c>。所以逐条锁住。</para>
/// </summary>
public class SingleAssetExportTests
{
    [TestCase("0.5", 0.5)]
    [TestCase("50%", 0.5)]
    [TestCase("2", 2.0)]
    [TestCase("1.0", 1.0)]
    [TestCase(" 0.25 ", 0.25)]
    public void Parses_scale_expressions(string text, double expected)
    {
        double? parsed = ExportOptionsImage.ParseScale(text);
        Assert.That(parsed, Is.EqualTo(expected).Within(1e-9));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("half")]
    [TestCase("abc%")]
    public void Rejects_unparsable_scale(string? text)
    {
        Assert.That(ExportOptionsImage.ParseScale(text), Is.Null);
    }

    [Test]
    public void Scale_is_clamped_to_a_sane_range()
    {
        Assert.That(SingleAssetExporter.ClampScale(0.0001), Is.EqualTo(SingleAssetExporter.MinScale));
        Assert.That(SingleAssetExporter.ClampScale(100), Is.EqualTo(SingleAssetExporter.MaxScale));
        Assert.That(SingleAssetExporter.ClampScale(double.NaN), Is.EqualTo(1.0));
        Assert.That(SingleAssetExporter.ClampScale(0), Is.EqualTo(1.0));
        Assert.That(SingleAssetExporter.ClampScale(-2), Is.EqualTo(1.0));
        Assert.That(SingleAssetExporter.ClampScale(1.0), Is.EqualTo(1.0));
    }

    /// <summary>
    /// 2×2 的 RGBA 图放大两倍后，每个源像素应该铺成 2×2 的同色块。
    /// 这条用例锁住「最近邻」的实现方式：换成双线性以后，边缘像素会被插值成中间色。
    /// </summary>
    [Test]
    public void Resample_upscales_with_nearest_neighbour()
    {
        // 左列红、右列蓝
        byte[] source =
        [
            255, 0, 0, 255,   0, 0, 255, 255,
            255, 0, 0, 255,   0, 0, 255, 255,
        ];

        byte[] scaled = SingleAssetExporter.ResampleRgba(source, 2, 2, 2.0, 4, out int width, out int height);

        Assert.That(width, Is.EqualTo(4));
        Assert.That(height, Is.EqualTo(4));
        Assert.That(scaled, Has.Length.EqualTo(4 * 4 * 4));

        // 左上 2×2 全是红，右上 2×2 全是蓝
        for (int y = 0; y < 2; y++)
        {
            for (int x = 0; x < 2; x++)
            {
                Assert.That(scaled[(y * 4 + x) * 4 + 0], Is.EqualTo(255), $"({x},{y}) 应该是红色");
                Assert.That(scaled[(y * 4 + x) * 4 + 2], Is.EqualTo(0), $"({x},{y}) 应该是红色");
                Assert.That(scaled[(y * 4 + (x + 2)) * 4 + 2], Is.EqualTo(255), $"({x},{y}) 应该是蓝色");
            }
        }
    }

    [Test]
    public void Resample_downscales_and_keeps_channel_count()
    {
        byte[] source = new byte[8 * 8 * 3];
        for (int i = 0; i < source.Length; i += 3)
        {
            source[i] = 10;
            source[i + 1] = 20;
            source[i + 2] = 30;
        }

        byte[] scaled = SingleAssetExporter.ResampleRgba(source, 8, 8, 0.25, 3, out int width, out int height);

        Assert.That(width, Is.EqualTo(2));
        Assert.That(height, Is.EqualTo(2));
        Assert.That(scaled, Has.Length.EqualTo(2 * 2 * 3));
        Assert.That(scaled[0], Is.EqualTo(10));
        Assert.That(scaled[1], Is.EqualTo(20));
        Assert.That(scaled[2], Is.EqualTo(30));
    }

    /// <summary>缩放比例是 1 时必须原样返回：不复制、不重采样，保证字节一致。</summary>
    [Test]
    public void Resample_at_scale_one_returns_the_same_buffer()
    {
        byte[] source = new byte[4 * 4 * 4];
        byte[] scaled = SingleAssetExporter.ResampleRgba(source, 4, 4, 1.0, 4, out int width, out int height);

        Assert.That(scaled, Is.SameAs(source));
        Assert.That(width, Is.EqualTo(4));
        Assert.That(height, Is.EqualTo(4));
    }

    [Test]
    public void Resample_never_produces_a_zero_sized_image()
    {
        byte[] source = new byte[100 * 100 * 4];
        byte[] scaled = SingleAssetExporter.ResampleRgba(source, 100, 100, 0.0001, 4, out int width, out int height);

        // 0.0001 会被 clamp 到 0.05，100×0.05=5；即使再小也至少 1×1。
        Assert.That(width, Is.GreaterThan(0));
        Assert.That(height, Is.GreaterThan(0));
        Assert.That(scaled, Has.Length.EqualTo(width * height * 4));
    }
}
