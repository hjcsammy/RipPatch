using System.Buffers.Binary;
using AssetRipper.Assets.Generics;
using AssetRipper.Export.Modules.Textures;
using AssetRipper.SourceGenerated.Classes.ClassID_213;
using AssetRipper.SourceGenerated.Classes.ClassID_28;
using AssetRipper.SourceGenerated.Extensions;
using AssetRipper.SourceGenerated.Subclasses.ChannelInfo;
using AssetRipper.SourceGenerated.Subclasses.SpriteRenderData;
using AssetRipper.SourceGenerated.Subclasses.SpriteVertex;
using AssetRipper.SourceGenerated.Subclasses.SubMesh;
using AssetRipper.SourceGenerated.Subclasses.VertexData;
using AssetRipper.TextureDecoder.Rgb;
using AssetRipper.TextureDecoder.Rgb.Formats;
using System.Numerics;
using System.Reflection;
using SpritePackingMode = AssetRipper.SourceGenerated.Enums.SpritePackingMode;
using SpritePackingRotation = AssetRipper.SourceGenerated.Enums.SpritePackingRotation;

namespace RipPatch.Sprites;

/// <summary>
/// 把一个 <see cref="ISprite"/> 还原成它自己那一张图（RGBA32、行优先、<b>左上角原点</b>）。
///
/// <para><b>对标 AssetStudioMod 的 <c>SpriteConverter</c>。</b>上游 AssetRipper 的
/// <c>SpriteConverter.TryConvertToBitmap</c> 只是把 <c>m_RD.texture</c> <b>整张</b>解出来：
/// <list type="bullet">
/// <item>打进图集的 Sprite（<c>m_RD.texture</c> 是整页图集）→ 预览看到的是一整页图集，
/// 而不是那个 Sprite；</item>
/// <item>打包时旋转过的 Sprite → 方向是错的；</item>
/// <item>Tight 打包的 Sprite → 边角还带着邻居的多余像素。</item>
/// </list>
/// 本类逐条补齐：按 <c>m_RD.textureRect</c> 裁切、按 <c>settingsRaw</c> 的
/// <c>packingRotation</c> 回正、Tight 模式下按网格三角形抠掉不属于自己的像素。</para>
///
/// <para><b>为什么独立成类。</b>同一条解码路径要被复用：界面预览、右键单文件导出，
/// 以及「图集 Sprite 展平」补丁（<c>AtlasedSpriteFlattenPatch</c>）都要拿到同一份像素。
/// 任何一处各写一套，用户就会看到「预览和导出的图不一样」。</para>
///
/// <para><b>没有搬过来的部分。</b><c>alphaTexture</c>（图集把 alpha 单独存一张
/// <c>A8</c> 纹理时的蒙版分支）以及 <c>downscaleMultiplier</c>（图集缩放过）在网易
/// 家那批图集里都没出现过；两处都要额外引入整条图像重采样链路，收益远小于风险，
/// 所以这里只处理「常规图集 + 常规纹理」这一条主干路径。</para>
/// </summary>
internal static class SpriteImageDecoder
{
    /// <summary>三角形数量超过这个值就不做 Tight 抠图：开销随三角形线性增长，收益却很低。</summary>
    private const int MaxTrianglesForMask = 4096;

    /// <summary>
    /// 把 Sprite 解码成 RGBA32 像素。
    /// </summary>
    /// <param name="sprite">Sprite（<c>m_RD</c> 已经由图集数据归一化过，与导出时的状态一致）。</param>
    /// <param name="pixels">成功时是 <paramref name="width"/>×<paramref name="height"/> 的 RGBA32，行优先、左上角原点。</param>
    /// <param name="width">裁剪块宽度（= <c>m_RD.textureRect</c> 取整后的像素宽）。</param>
    /// <param name="height">裁剪块高度。</param>
    public static bool TryDecode(ISprite sprite, out byte[] pixels, out int width, out int height)
    {
        pixels = [];
        width = 0;
        height = 0;

        ISpriteRenderData rd = sprite.RD;

        // 像素来源就是 m_RD.texture：SpriteProcessor 已经把图集页写进来了
        ITexture2D? texture = rd.Texture.TryGetAsset(sprite.Collection);
        if (texture is null)
        {
            return false;
        }

        int textureWidth = texture.Width_C28;
        int textureHeight = texture.Height_C28;
        if (textureWidth <= 0 || textureHeight <= 0)
        {
            return false;
        }

        Rectf rect = new(rd.TextureRect.X, rd.TextureRect.Y, rd.TextureRect.Width, rd.TextureRect.Height);
        if (rect.Width <= 0.0F || rect.Height <= 0.0F)
        {
            return false;
        }

        DirectBitmap bitmap;
        try
        {
            if (!TextureConverter.TryConvertToBitmap(texture, out bitmap) || bitmap.IsEmpty)
            {
                return false;
            }
        }
        catch
        {
            // 解码器抛异常不该冒到调用方（预览接口、补丁都按「失败就跳过」处理）
            return false;
        }

        if (!TryGetLayerAsRgba32(bitmap, out byte[] rgba, out int layerWidth, out int layerHeight))
        {
            return false;
        }

        // Unity 的 GetSpriteMeshRectPixelBounds：与 SpriteUtility / importer 用同一套取整 + 夹取，
        // 保证「裁出来的像素」与「写回 m_RD 的 rect」严格对齐。
        SpriteUtility.GetSpriteMeshRectPixelBounds(layerWidth, layerHeight, rect,
            out int x0, out int y0, out int x1, out int y1);
        x0 = Math.Clamp(x0, 0, layerWidth);
        y0 = Math.Clamp(y0, 0, layerHeight);
        x1 = Math.Clamp(x1, 0, layerWidth);
        y1 = Math.Clamp(y1, 0, layerHeight);

        int rectWidth = x1 - x0;
        int rectHeight = y1 - y0;
        if (rectWidth <= 0 || rectHeight <= 0)
        {
            return false;
        }

        // DirectBitmap 是「左上角原点」（TextureConverter 内部已经 FlipY 过），
        // 而 m_RD.textureRect 是「左下角原点」：先换成顶行索引再裁。
        int topRow = layerHeight - y1;
        if (topRow < 0 || topRow + rectHeight > layerHeight)
        {
            return false;
        }

        byte[] cropped = CropRgba32(rgba, layerWidth, topRow, x0, rectWidth, rectHeight);

        if (rd.IsPacked)
        {
            cropped = ApplyPackingRotation(cropped, rectWidth, rectHeight, rd.PackingRotation);
        }

        if (rd.PackingMode == SpritePackingMode.Tight && rd.MeshType == AssetRipper.SourceGenerated.Enums.SpriteMeshType.Tight)
        {
            TryApplyTightMask(sprite, rd, cropped, rectWidth, rectHeight, rect);
        }

        pixels = cropped;
        width = rectWidth;
        height = rectHeight;
        return true;
    }

    /// <summary>
    /// 取 <see cref="DirectBitmap"/> 的第一层并转成 RGBA32。
    /// 颜色类型是运行期决定的（R8 / RGB565 / BC 解码结果各不相同），所以只能反射实例化泛型方法。
    /// </summary>
    private static bool TryGetLayerAsRgba32(DirectBitmap bitmap, out byte[] rgba, out int width, out int height)
    {
        rgba = [];
        width = 0;
        height = 0;

        DirectBitmap layer = bitmap.Depth <= 1 ? bitmap : bitmap.GetLayer(0);
        width = layer.Width;
        height = layer.Height;

        if (layer is DirectBitmap<ColorRGBA<byte>, byte> rgbaBitmap)
        {
            rgba = rgbaBitmap.Bits.ToArray();
            return true;
        }

        Type bitmapType = layer.GetType();
        if (!bitmapType.IsGenericType || bitmapType.GetGenericArguments() is not { Length: 2 } arguments)
        {
            return false;
        }

        MethodInfo? method = typeof(SpriteImageDecoder).GetMethod(
            nameof(ConvertBitmapToRgba32), BindingFlags.NonPublic | BindingFlags.Static);
        if (method is null)
        {
            return false;
        }

        try
        {
            object?[] parameters = [layer, null];
            if (method.MakeGenericMethod(arguments[0], arguments[1]).Invoke(null, parameters) is true
                && parameters[1] is byte[] converted)
            {
                rgba = converted;
                return true;
            }
        }
        catch
        {
            // 版本布局不同导致的反射失败：当作无法解码
        }
        return false;
    }

    private static bool ConvertBitmapToRgba32<TColor, TChannel>(DirectBitmap bitmap, out byte[] rgba)
        where TColor : unmanaged, IColor<TChannel>
        where TChannel : unmanaged
    {
        RgbConverter.Convert<TColor, TChannel, ColorRGBA<byte>, byte>(
            bitmap.Bits, bitmap.Width, bitmap.Height, out rgba);
        return true;
    }

    /// <summary>从整张 RGBA32 里裁一块（<paramref name="topRow"/> 是左上角原点下的行号）。</summary>
    private static byte[] CropRgba32(byte[] source, int sourceWidth, int topRow, int leftColumn, int width, int height)
    {
        byte[] result = new byte[checked(width * height * 4)];
        int rowBytes = width * 4;
        for (int row = 0; row < height; row++)
        {
            int sourceStart = ((topRow + row) * sourceWidth + leftColumn) * 4;
            if (sourceStart < 0 || sourceStart + rowBytes > source.Length)
            {
                continue;
            }
            Buffer.BlockCopy(source, sourceStart, result, row * rowBytes, rowBytes);
        }
        return result;
    }

    /// <summary>
    /// 按 Unity 的打包旋转把图转回正向。语义与 AssetStudioMod 的 <c>CutImage</c> 一致：
    /// 图集里逆时针转了 90° 的块，取出来要顺时针转回 90°（= 逆时针 270°）。
    /// </summary>
    internal static byte[] ApplyPackingRotation(byte[] rgba, int width, int height, SpritePackingRotation rotation)
    {
        return rotation switch
        {
            SpritePackingRotation.FlipHorizontal => FlipHorizontal(rgba, width, height),
            SpritePackingRotation.FlipVertical => FlipVertical(rgba, width, height),
            SpritePackingRotation.Rotate180 => Rotate180(rgba, width, height),
            SpritePackingRotation.Rotate90 => Rotate90CounterClockwise(rgba, width, height),
            _ => rgba,
        };
    }

    private static byte[] FlipHorizontal(byte[] rgba, int width, int height)
    {
        byte[] result = new byte[rgba.Length];
        int rowBytes = width * 4;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int source = (y * rowBytes) + (x * 4);
                int destination = (y * rowBytes) + ((width - 1 - x) * 4);
                CopyPixel(rgba, source, result, destination);
            }
        }
        return result;
    }

    private static byte[] FlipVertical(byte[] rgba, int width, int height)
    {
        byte[] result = new byte[rgba.Length];
        int rowBytes = width * 4;
        for (int y = 0; y < height; y++)
        {
            Buffer.BlockCopy(rgba, y * rowBytes, result, (height - 1 - y) * rowBytes, rowBytes);
        }
        return result;
    }

    private static byte[] Rotate180(byte[] rgba, int width, int height)
    {
        byte[] result = new byte[rgba.Length];
        int count = width * height;
        for (int i = 0; i < count; i++)
        {
            CopyPixel(rgba, i * 4, result, (count - 1 - i) * 4);
        }
        return result;
    }

    /// <summary>逆时针 90°：宽高互换，原 (x, y) → 新 (y, width-1-x)。</summary>
    private static byte[] Rotate90CounterClockwise(byte[] rgba, int width, int height)
    {
        byte[] result = new byte[rgba.Length];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int source = (((y * width) + x) * 4);
                int destination = ((((width - 1 - x) * height) + y) * 4);
                CopyPixel(rgba, source, result, destination);
            }
        }
        return result;
    }

    private static void CopyPixel(byte[] source, int sourceOffset, byte[] destination, int destinationOffset)
    {
        destination[destinationOffset] = source[sourceOffset];
        destination[destinationOffset + 1] = source[sourceOffset + 1];
        destination[destinationOffset + 2] = source[sourceOffset + 2];
        destination[destinationOffset + 3] = source[sourceOffset + 3];
    }

    /// <summary>
    /// Tight 打包：把网格三角形之外的像素清成透明。
    ///
    /// <para>顶点是「相对 pivot」的物体空间坐标（单位 1/ppu），像素位置 =
    /// <c>pos * ppu + offset + rectSize/2 - textureRectOffset</c>，与
    /// <see cref="SpriteUtility.GenerateSpriteOutlineFromPixels"/> 同一套换算。
    /// 换算结果落在「裁剪块内、底部原点」，这里翻转成左上原点再判断。</para>
    /// </summary>
    private static void TryApplyTightMask(
        ISprite sprite,
        ISpriteRenderData rd,
        byte[] rgba,
        int width,
        int height,
        Rectf packedRect)
    {
        try
        {
            if (!TryGetTriangles(rd, out List<Vector2[]> triangles) || triangles.Count == 0)
            {
                return;
            }
            if (triangles.Count > MaxTrianglesForMask)
            {
                return;
            }

            float pixelsToUnits = sprite.PixelsToUnits;
            if (pixelsToUnits <= 0.0F)
            {
                return;
            }

            // 顶点 + Offset 之后覆盖的像素范围以 m_Rect 为参照；拿不到时退回裁剪块尺寸
            float spriteWidth = sprite.Rect.Width;
            float spriteHeight = sprite.Rect.Height;
            if (spriteWidth <= 0.0F || spriteHeight <= 0.0F)
            {
                spriteWidth = width;
                spriteHeight = height;
            }

            float offsetX = sprite.Offset.X;
            float offsetY = sprite.Offset.Y;
            float textureRectOffsetX = rd.TextureRectOffset.X;
            float textureRectOffsetY = rd.TextureRectOffset.Y;

            float[] points = new float[triangles.Count * 6];
            int cursor = 0;
            for (int i = 0; i < triangles.Count; i++)
            {
                for (int j = 0; j < 3; j++)
                {
                    Vector2 position = triangles[i][j];
                    float pixelX = (position.X * pixelsToUnits) + offsetX + (spriteWidth * 0.5F) - textureRectOffsetX - packedRect.X;
                    float pixelY = (position.Y * pixelsToUnits) + offsetY + (spriteHeight * 0.5F) - textureRectOffsetY - packedRect.Y;
                    points[cursor++] = pixelX;
                    points[cursor++] = height - pixelY;
                }
            }

            ApplyTriangleMask(rgba, width, height, points);
        }
        catch
        {
            // 抠图失败就让整块像素留着：多一点邻居像素，总比把 Sprite 抠成空的好
        }
    }

    /// <summary>
    /// <summary>
    /// 清掉不在任何三角形内的像素。
    ///
    /// <para><b>为什么用扫描线而不是逐像素命中测试。</b>一个 256×256 的 Sprite 有 6 万多个像素、
    /// 几百个三角形，逐像素 × 逐三角形的复杂度会到千万级；这里按像素中心发一条向右的射线，
    /// 统计与三角形边的交叉次数（奇偶规则），每个三角形只覆盖它自己的 y 范围。</para>
    /// </summary>
    /// <param name="points">三元组连续的三角形顶点：<c>x0,y0,x1,y1,x2,y2, …</c>（左上原点像素坐标）。</param>
    internal static void ApplyTriangleMask(byte[] rgba, int width, int height, float[] points)
    {
        int triangleCount = points.Length / 6;
        if (triangleCount == 0 || rgba.Length < width * height * 4)
        {
            return;
        }

        int rowBytes = width * 4;
        byte[] original = rgba.ToArray();

        for (int y = 0; y < height; y++)
        {
            float scanY = y + 0.5F;
            int rowStart = y * rowBytes;

            // 先整行清零，随后只把三角形内的像素恢复原样
            Array.Clear(rgba, rowStart, rowBytes);

            for (int t = 0; t < triangleCount; t++)
            {
                int p = t * 6;
                float ax = points[p], ay = points[p + 1];
                float bx = points[p + 2], by = points[p + 3];
                float cx = points[p + 4], cy = points[p + 5];

                float minY = MathF.Min(ay, MathF.Min(by, cy));
                float maxY = MathF.Max(ay, MathF.Max(by, cy));
                // 上闭下开：扫描线恰好压在三角形最高点的像素中心（y+0.5）时也算命中，
                // 否则细到只剩顶点的那一行会被整行清空。
                if (scanY < minY || scanY > maxY)
                {
                    continue;
                }

                float left = float.MaxValue;
                float right = float.MinValue;
                if (CrossesEdge(ax, ay, bx, by, scanY, out float e0))
                {
                    left = MathF.Min(left, e0);
                    right = MathF.Max(right, e0);
                }
                if (CrossesEdge(bx, by, cx, cy, scanY, out float e1))
                {
                    left = MathF.Min(left, e1);
                    right = MathF.Max(right, e1);
                }
                if (CrossesEdge(cx, cy, ax, ay, scanY, out float e2))
                {
                    left = MathF.Min(left, e2);
                    right = MathF.Max(right, e2);
                }
                if (left > right)
                {
                    continue;
                }

                int start = Math.Clamp((int)MathF.Floor(left + 0.5F), 0, width);
                int end = Math.Clamp((int)MathF.Floor(right + 0.5F), 0, width);
                for (int x = start; x < end; x++)
                {
                    int offset = rowStart + (x * 4);
                    rgba[offset] = original[offset];
                    rgba[offset + 1] = original[offset + 1];
                    rgba[offset + 2] = original[offset + 2];
                    rgba[offset + 3] = original[offset + 3];
                }
            }
        }
    }
    private static bool CrossesEdge(float ax, float ay, float bx, float by, float scanY, out float x)
    {
        x = 0.0F;
        // 上开下闭（half-open）是扫描线填充的标准做法：
        // <list type="bullet">
        // <item>水平边永远不算交点——它和扫描线重叠或完全错开，都不该进奇偶计数；</item>
        // <item>共享顶点的两个三角形各自只计一次，不会造成重复交点；</item>
        // <item>一个上下水平边的矩形在每一行恰好得到 2 个交点，正好成对。</item>
        // </list>
        if ((ay > scanY) != (by > scanY))
        {
            float t = (scanY - ay) / (by - ay);
            x = ax + ((bx - ax) * t);
            return true;
        }
        return false;
    }

    private static void SetPixelAlpha(byte[] rgba, int rowStart, int x, byte value)
    {
        int offset = rowStart + (x * 4) + 3;
        if ((uint)offset < (uint)rgba.Length)
        {
            rgba[offset] = value;
        }
    }

    /// <summary>
    /// 取 <c>m_RD</c> 的三角形列表（两种存储格式：5.6 之前的 <c>vertices/indices</c>，
    /// 之后是 <c>VertexData/IndexBuffer/SubMeshes</c>）。
    /// </summary>
    internal static bool TryGetTriangles(ISpriteRenderData rd, out List<Vector2[]> triangles)
    {
        triangles = new();
        try
        {
            if (rd.Has_Vertices() && rd.Vertices.Count > 0 && rd.Has_Indices() && rd.Indices.Count >= 3)
            {
                AccessListBase<ISpriteVertex> vertices = rd.Vertices;
                AccessListBase<ushort> indices = rd.Indices;
                for (int i = 0; i + 2 < indices.Count; i += 3)
                {
                    int a = indices[i];
                    int b = indices[i + 1];
                    int c = indices[i + 2];
                    if ((uint)a >= (uint)vertices.Count || (uint)b >= (uint)vertices.Count || (uint)c >= (uint)vertices.Count)
                    {
                        continue;
                    }
                    triangles.Add([
                        new Vector2(vertices[a].Pos.X, vertices[a].Pos.Y),
                        new Vector2(vertices[b].Pos.X, vertices[b].Pos.Y),
                        new Vector2(vertices[c].Pos.X, vertices[c].Pos.Y),
                    ]);
                }
                return triangles.Count > 0;
            }

            if (rd.Has_VertexData() && rd.VertexData.VertexCount > 0 && rd.Has_IndexBuffer() && rd.IndexBuffer.Length >= 6)
            {
                if (!TryReadVertexPositions(rd.VertexData, out Vector2[] positions))
                {
                    return false;
                }

                byte[] buffer = rd.IndexBuffer;
                if (rd.Has_SubMeshes() && rd.SubMeshes.Count > 0)
                {
                    foreach (ISubMesh subMesh in rd.SubMeshes)
                    {
                        AddTriangles(triangles, positions, buffer, (int)subMesh.FirstByte, (int)subMesh.IndexCount, (int)subMesh.FirstVertex);
                    }
                }
                else
                {
                    AddTriangles(triangles, positions, buffer, 0, buffer.Length / 2, 0);
                }
                return triangles.Count > 0;
            }
        }
        catch
        {
            triangles = new();
        }
        return triangles.Count > 0;
    }

    private static void AddTriangles(List<Vector2[]> triangles, Vector2[] positions, byte[] buffer, int firstByte, int indexCount, int vertexBase)
    {
        if (indexCount < 3 || firstByte < 0 || firstByte >= buffer.Length)
        {
            return;
        }

        int available = Math.Min(indexCount * 2, buffer.Length - firstByte);
        for (int offset = 0; offset + 5 < available; offset += 6)
        {
            int a = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(firstByte + offset, 2)) - vertexBase;
            int b = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(firstByte + offset + 2, 2)) - vertexBase;
            int c = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(firstByte + offset + 4, 2)) - vertexBase;
            if ((uint)a >= (uint)positions.Length || (uint)b >= (uint)positions.Length || (uint)c >= (uint)positions.Length)
            {
                continue;
            }
            triangles.Add([positions[a], positions[b], positions[c]]);
        }
    }

    /// <summary>从 <c>VertexData</c> 里读出 position 通道（float3）。</summary>
    internal static bool TryReadVertexPositions(IVertexData vertexData, out Vector2[] positions)
    {
        positions = [];

        int count = (int)vertexData.VertexCount;
        if (count <= 0)
        {
            return false;
        }

        byte[] data = vertexData.Data;
        if (!TryGetPositionLayout(vertexData, out int stride, out int start))
        {
            return false;
        }
        if ((long)start + ((long)stride * count) > data.Length)
        {
            return false;
        }

        positions = new Vector2[count];
        for (int i = 0; i < count; i++)
        {
            int source = start + (i * stride);
            positions[i] = new Vector2(
                BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(source, 4)),
                BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(source + 4, 4)));
        }
        return true;
    }

    /// <summary>position（stream 0）的布局：优先用 <c>Streams</c>，老版本用 <c>Channels</c> 推算。</summary>
    private static bool TryGetPositionLayout(IVertexData vertexData, out int stride, out int offset)
    {
        stride = 0;
        offset = 0;

        if (vertexData.Has_Streams() && vertexData.Streams.Count > 0)
        {
            stride = vertexData.Streams[0].Stride_Byte;
            offset = (int)vertexData.Streams[0].Offset;
            return stride >= 12;
        }

        if (vertexData.Has_Channels())
        {
            int channelStride = 0;
            foreach (ChannelInfo channel in vertexData.Channels)
            {
                if (channel.Stream == 0 && channel.Dimension > 0)
                {
                    channelStride = Math.Max(channelStride, channel.Offset + ((channel.Dimension & 0x0F) * 4));
                }
            }
            stride = channelStride;
            offset = 0;
            return channelStride >= 12;
        }

        return false;
    }

    /// <summary>
    /// 把像素包成 <see cref="DirectBitmap"/>，以便走 AssetRipper 自己的 PNG 编码器
    /// （与整包导出、纹理预览用同一套编码，输出字节格式一致）。
    /// </summary>
    public static DirectBitmap ToBitmap(byte[] rgba, int width, int height)
    {
        return new DirectBitmap<ColorRGBA<byte>, byte>(width, height, 1, rgba);
    }
}
