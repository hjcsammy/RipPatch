using System.Numerics;
using NUnit.Framework;
using RipPatch.Sprites;
using SpritePackingRotation = AssetRipper.SourceGenerated.Enums.SpritePackingRotation;

namespace RipPatch.Tests;

/// <summary>
/// <see cref="SpriteImageDecoder"/> 的回归测试。
///
/// <para>这些用例锁住的是「不看代码很难判断对错」的部分：打包旋转的方向、Tight 抠图的
/// 内外判定、以及 uv 换算公式。旋转方向写反了不会报错，只会让所有被旋转打包的
/// Sprite 在预览/导出里转 90°，必须靠像素级断言兜住。</para>
/// </summary>
public class SpriteImageTests
{
    /// <summary>4×2 的图：左上角 (0,0) 为红、右上 (3,0) 为绿、左下 (0,1) 为蓝、右下 (3,1) 为白。</summary>
    private static byte[] MakeCornerImage()
    {
        const int Width = 4;
        const int Height = 2;
        byte[] pixels = new byte[Width * Height * 4];
        Set(pixels, Width, 0, 0, 255, 0, 0);    // 红
        Set(pixels, Width, 3, 0, 0, 255, 0);    // 绿
        Set(pixels, Width, 0, 1, 0, 0, 255);    // 蓝
        Set(pixels, Width, 3, 1, 255, 255, 255); // 白
        return pixels;
    }

    private static void Set(byte[] pixels, int width, int x, int y, byte r, byte g, byte b)
    {
        int i = ((y * width) + x) * 4;
        pixels[i] = r;
        pixels[i + 1] = g;
        pixels[i + 2] = b;
        pixels[i + 3] = 255;
    }

    private static (byte R, byte G, byte B, byte A) Get(byte[] pixels, int width, int x, int y)
    {
        int i = ((y * width) + x) * 4;
        return (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]);
    }

    [Test]
    public void FlipHorizontal_mirrors_columns()
    {
        byte[] source = MakeCornerImage();
        byte[] flipped = SpriteImageDecoder.ApplyPackingRotation(source, 4, 2, SpritePackingRotation.FlipHorizontal);

        Assert.That(Get(flipped, 4, 0, 0), Is.EqualTo((0, 255, 0, (byte)255)), "左上角应变成原来的右上角（绿）");
        Assert.That(Get(flipped, 4, 3, 0), Is.EqualTo((255, 0, 0, (byte)255)), "右上角应变成原来的左上角（红）");
        Assert.That(Get(flipped, 4, 0, 1), Is.EqualTo((255, 255, 255, (byte)255)), "左下角应变成原来的右下角（白）");
    }

    [Test]
    public void FlipVertical_mirrors_rows()
    {
        byte[] source = MakeCornerImage();
        byte[] flipped = SpriteImageDecoder.ApplyPackingRotation(source, 4, 2, SpritePackingRotation.FlipVertical);

        Assert.That(Get(flipped, 4, 0, 0), Is.EqualTo((0, 0, 255, (byte)255)), "左上角应变成原来的左下角（蓝）");
        Assert.That(Get(flipped, 4, 3, 0), Is.EqualTo((255, 255, 255, (byte)255)), "右上角应变成原来的右下角（白）");
    }

    [Test]
    public void Rotate180_turns_the_image_around()
    {
        byte[] source = MakeCornerImage();
        byte[] rotated = SpriteImageDecoder.ApplyPackingRotation(source, 4, 2, SpritePackingRotation.Rotate180);

        Assert.That(Get(rotated, 4, 0, 0), Is.EqualTo((255, 255, 255, (byte)255)), "左上角应变成原来的右下角");
        Assert.That(Get(rotated, 4, 3, 1), Is.EqualTo((255, 0, 0, (byte)255)), "右下角应变成原来的左上角");
    }

    [Test]
    public void Rotate90_swaps_dimensions_and_places_corners_counter_clockwise()
    {
        byte[] source = MakeCornerImage();
        byte[] rotated = SpriteImageDecoder.ApplyPackingRotation(source, 4, 2, SpritePackingRotation.Rotate90);

        // 宽高互换：原来是 4×2，旋转后是 2×4
        Assert.That(rotated.Length, Is.EqualTo(4 * 2 * 4));

        const int NewWidth = 2;
        // 逆时针 90°：原右上角（绿）→ 新左上角；原左上角（红）→ 新左下角；原左下角（蓝）→ 新右下角；
        // 原右下角（白）→ 新右上角。
        Assert.That(Get(rotated, NewWidth, 0, 0), Is.EqualTo((0, 255, 0, (byte)255)), "逆时针转后绿在左上");
        Assert.That(Get(rotated, NewWidth, 0, 3), Is.EqualTo((255, 0, 0, (byte)255)), "逆时针转后红在左下");
        Assert.That(Get(rotated, NewWidth, 1, 3), Is.EqualTo((0, 0, 255, (byte)255)), "逆时针转后蓝在右下");
        Assert.That(Get(rotated, NewWidth, 1, 0), Is.EqualTo((255, 255, 255, (byte)255)), "逆时针转后白在右上");
    }

    [Test]
    public void None_leaves_pixels_untouched()
    {
        byte[] source = MakeCornerImage();
        byte[] result = SpriteImageDecoder.ApplyPackingRotation(source, 4, 2, SpritePackingRotation.None);
        Assert.That(result, Is.SameAs(source));
    }

    /// <summary>
    /// Tight 抠图的基本行为：两个三角形拼成一个矩形，矩形内全部保留、矩形外全部清空。
    ///
    /// <para>顶点坐标用像素边界（整数）：这是扫描线填充最稳的写法，也对应
    /// <c>SpriteOutlinePatch</c> 写回的顶点在被 <see cref="SpriteMath"/> 取整之后的样子。</para>
    /// </summary>
    [Test]
    public void ApplyTriangleMask_keeps_rectangle_interior_and_clears_the_rest()
    {
        const int Size = 8;
        byte[] pixels = new byte[Size * Size * 4];
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                Set(pixels, Size, x, y, 255, 255, 255);
            }
        }

        // 覆盖 x∈[2,7)、y∈[2,7) 的矩形，拆成两个三角形
        float[] triangles =
        [
            2.0F, 2.0F, 7.0F, 2.0F, 7.0F, 7.0F,
            2.0F, 2.0F, 7.0F, 7.0F, 2.0F, 7.0F,
        ];
        SpriteImageDecoder.ApplyTriangleMask(pixels, Size, Size, triangles);

        int kept = 0;
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                bool inside = x >= 2 && x < 7 && y >= 2 && y < 7;
                byte expected = inside ? (byte)255 : (byte)0;
                Assert.That(Get(pixels, Size, x, y).A, Is.EqualTo(expected), $"({x},{y}) 的保留状态不对");
                if (inside)
                {
                    kept++;
                }
            }
        }
        Assert.That(kept, Is.EqualTo(25));
    }

    /// <summary>多个三角形拼成两个块：全行统一排序 + 成对填充，不能按三角形各取 min（否则整块会丢）。</summary>
    [Test]
    public void ApplyTriangleMask_handles_multiple_triangles()
    {
        const int Size = 8;
        byte[] pixels = new byte[Size * Size * 4];
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                Set(pixels, Size, x, y, 255, 255, 255);
            }
        }

        // 两个矩形块：左上 (0..4, 0..4) 与右下 (4..8, 4..8)，各拆成两个三角形
        float[] triangles =
        [
            0.5F, 0.5F, 3.5F, 0.5F, 3.5F, 3.5F, 0.5F, 0.5F, 3.5F, 3.5F, 0.5F, 3.5F,
            4.5F, 4.5F, 7.5F, 4.5F, 7.5F, 7.5F, 4.5F, 4.5F, 7.5F, 7.5F, 4.5F, 7.5F,
        ];
        SpriteImageDecoder.ApplyTriangleMask(pixels, Size, Size, triangles);

        Assert.That(Get(pixels, Size, 1, 1).A, Is.EqualTo((byte)255), "左上块内应保留");
        Assert.That(Get(pixels, Size, 6, 6).A, Is.EqualTo((byte)255), "右下块内应保留");
        Assert.That(Get(pixels, Size, 6, 1).A, Is.EqualTo((byte)0), "右上块外应清空");
        Assert.That(Get(pixels, Size, 1, 6).A, Is.EqualTo((byte)0), "左下块外应清空");
    }

    [Test]
    public void ApplyTriangleMask_clears_whole_row_when_no_triangle_reaches_it()
    {
        const int Size = 4;
        byte[] pixels = new byte[Size * Size * 4];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = 255;
        }

        // 只覆盖最上面一行（左上原点 y∈[0,1)）
        float[] triangle = [0.0F, 0.0F, 4.0F, 0.0F, 2.0F, 1.0F];
        SpriteImageDecoder.ApplyTriangleMask(pixels, Size, Size, triangle);

        for (int y = 1; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                Assert.That(Get(pixels, Size, x, y).A, Is.EqualTo((byte)0), $"y={y} 不在三角形内，应清空");
            }
        }
    }

    [Test]
    public void ApplyTriangleMask_is_a_noop_for_empty_input()
    {
        byte[] pixels = new byte[4 * 4 * 4];
        SpriteImageDecoder.ApplyTriangleMask(pixels, 4, 4, []);
        Assert.That(pixels, Is.All.EqualTo((byte)0));
    }
}
