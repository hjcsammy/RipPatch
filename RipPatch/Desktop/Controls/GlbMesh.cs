using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace RipPatch.Desktop.Controls;

/// <summary>
/// Minimal GLB reader for the spike: first triangle primitive (POSITION/NORMAL/indices).
/// It mirrors the subset the former web viewer understood.
/// </summary>
public sealed class GlbMesh
{
    public required float[] Positions { get; init; }
    public required float[] Normals { get; init; }
    public required uint[] Indices { get; init; }
    public Vector3 Min { get; init; }
    public Vector3 Max { get; init; }
    public Vector3 Center { get; init; }
    public float MaxExtent { get; init; }
    public int MeshCount { get; init; }
    public int NodeCount { get; init; }
    public int MaterialCount { get; init; }
    public int PrimitiveCount { get; init; }

    public int VertexCount => Positions.Length / 3;
    public int TriangleCount => Indices.Length / 3;

    public static GlbMesh Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 20 || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != 0x46546C67)
        {
            throw new InvalidDataException("不是有效的 GLB 文件（缺少 glTF 头）");
        }

        string? jsonText = null;
        byte[]? bin = null;
        var offset = 12;
        while (offset + 8 <= bytes.Length)
        {
            var length = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
            var type = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4));
            var start = offset + 8;
            if (length < 0 || start + length > bytes.Length)
            {
                break;
            }

            if (type == 0x4E4F534A)
            {
                jsonText = Encoding.UTF8.GetString(bytes, start, length);
            }
            else if (type == 0x004E4942)
            {
                bin = bytes.AsSpan(start, length).ToArray();
            }

            offset = start + length + ((4 - (length % 4)) % 4);
        }

        if (jsonText == null)
        {
            throw new InvalidDataException("GLB 里没有 JSON 块");
        }

        if (bin == null)
        {
            throw new InvalidDataException("GLB 里没有二进制块");
        }

        using var doc = JsonDocument.Parse(jsonText);
        var root = doc.RootElement;
        if (!root.TryGetProperty("meshes", out var meshes))
        {
            throw new InvalidDataException("GLB 里没有 meshes");
        }

        var meshCount = 0;
        var primitiveCount = 0;
        foreach (var mesh in meshes.EnumerateArray())
        {
            meshCount++;
            if (!mesh.TryGetProperty("primitives", out var primitives))
            {
                continue;
            }

            foreach (var primitive in primitives.EnumerateArray())
            {
                primitiveCount++;
                if (primitive.TryGetProperty("mode", out var mode) && mode.GetInt32() != 4)
                {
                    continue;
                }

                if (!primitive.TryGetProperty("attributes", out var attributes) ||
                    !attributes.TryGetProperty("POSITION", out var positionAccessor))
                {
                    continue;
                }

                var positions = ReadFloats(root, bin, positionAccessor.GetInt32(), 3);
                if (positions.Length < 9 || positions.Length % 3 != 0)
                {
                    continue;
                }

                float[] normals;
                if (attributes.TryGetProperty("NORMAL", out var normalAccessor))
                {
                    normals = ReadFloats(root, bin, normalAccessor.GetInt32(), 3);
                    if (normals.Length != positions.Length)
                    {
                        normals = ComputeNormals(positions, null);
                    }
                }
                else
                {
                    normals = ComputeNormals(positions, null);
                }

                uint[] indices;
                if (primitive.TryGetProperty("indices", out var indexAccessor))
                {
                    indices = ReadIndices(root, bin, indexAccessor.GetInt32());
                }
                else
                {
                    indices = Enumerable.Range(0, positions.Length / 3).Select(i => (uint)i).ToArray();
                }

                if (indices.Length < 3)
                {
                    continue;
                }

                if (indices.Any(i => i >= positions.Length / 3))
                {
                    throw new InvalidDataException("GLB 索引超出顶点范围");
                }

                var useCount = indices.Length - indices.Length % 3;
                if (useCount != indices.Length)
                {
                    indices = indices[..useCount];
                }

                NormalizeNormals(normals);
                if (normals.All(n => Math.Abs(n) < 1e-6f))
                {
                    normals = ComputeNormals(positions, indices);
                    NormalizeNormals(normals);
                }

                var min = new Vector3(float.MaxValue);
                var max = new Vector3(float.MinValue);
                for (var i = 0; i < positions.Length; i += 3)
                {
                    var p = new Vector3(positions[i], positions[i + 1], positions[i + 2]);
                    min = Vector3.Min(min, p);
                    max = Vector3.Max(max, p);
                }

                var extent = MathF.Max(max.X - min.X, MathF.Max(max.Y - min.Y, max.Z - min.Z));
                return new GlbMesh
                {
                    Positions = positions,
                    Normals = normals,
                    Indices = indices,
                    Min = min,
                    Max = max,
                    Center = (min + max) * 0.5f,
                    MaxExtent = extent > 1e-12f ? extent : 1f,
                    MeshCount = meshCount,
                    NodeCount = root.TryGetProperty("nodes", out var nodes) ? nodes.GetArrayLength() : 0,
                    MaterialCount = root.TryGetProperty("materials", out var materials) ? materials.GetArrayLength() : 0,
                    PrimitiveCount = primitiveCount
                };
            }
        }

        throw new InvalidDataException("这个模型没有可渲染的三角形网格");
    }

    private static float[] ReadFloats(JsonElement root, byte[] bin, int accessorIndex, int width)
    {
        var accessor = root.GetProperty("accessors")[accessorIndex];
        var componentType = accessor.GetProperty("componentType").GetInt32();
        var count = accessor.GetProperty("count").GetInt32();
        var bufferViewIndex = accessor.GetProperty("bufferView").GetInt32();
        var bufferView = root.GetProperty("bufferViews")[bufferViewIndex];
        if (bufferView.TryGetProperty("buffer", out var buffer) && buffer.GetInt32() != 0)
        {
            throw new NotSupportedException("只支持 GLB 内置的二进制缓冲");
        }

        var baseOffset = (bufferView.TryGetProperty("byteOffset", out var bvOffset) ? bvOffset.GetInt32() : 0) +
                         (accessor.TryGetProperty("byteOffset", out var accOffset) ? accOffset.GetInt32() : 0);
        var size = componentType switch
        {
            5120 or 5121 => 1,
            5122 or 5123 => 2,
            5125 or 5126 => 4,
            _ => throw new NotSupportedException($"不支持的 accessor 分量类型 {componentType}")
        };
        var stride = bufferView.TryGetProperty("byteStride", out var byteStride)
            ? byteStride.GetInt32()
            : width * size;
        var normalized = accessor.TryGetProperty("normalized", out var norm) && norm.GetBoolean();
        var output = new float[checked(count * width)];
        for (var i = 0; i < count; i++)
        {
            for (var c = 0; c < width; c++)
            {
                var at = baseOffset + i * stride + c * size;
                float value = componentType switch
                {
                    5126 => BinaryPrimitives.ReadSingleLittleEndian(bin.AsSpan(at, 4)),
                    5125 => BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(at, 4)),
                    5123 => BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(at, 2)),
                    5122 => BinaryPrimitives.ReadInt16LittleEndian(bin.AsSpan(at, 2)),
                    5121 => bin[at],
                    5120 => (sbyte)bin[at],
                    _ => 0f
                };
                if (normalized)
                {
                    value = componentType switch
                    {
                        5121 => value / 255f,
                        5123 => value / 65535f,
                        5120 => Math.Max(value / 127f, -1f),
                        5122 => Math.Max(value / 32767f, -1f),
                        _ => value
                    };
                }

                output[i * width + c] = value;
            }
        }

        return output;
    }

    private static uint[] ReadIndices(JsonElement root, byte[] bin, int accessorIndex)
    {
        var accessor = root.GetProperty("accessors")[accessorIndex];
        var componentType = accessor.GetProperty("componentType").GetInt32();
        var count = accessor.GetProperty("count").GetInt32();
        var bufferView = root.GetProperty("bufferViews")[accessor.GetProperty("bufferView").GetInt32()];
        var baseOffset = (bufferView.TryGetProperty("byteOffset", out var bvOffset) ? bvOffset.GetInt32() : 0) +
                         (accessor.TryGetProperty("byteOffset", out var accOffset) ? accOffset.GetInt32() : 0);
        var size = componentType switch { 5121 => 1, 5123 => 2, 5125 => 4, _ => throw new NotSupportedException($"不支持的索引类型 {componentType}") };
        var stride = bufferView.TryGetProperty("byteStride", out var byteStride) ? byteStride.GetInt32() : size;
        var output = new uint[count];
        for (var i = 0; i < count; i++)
        {
            var at = baseOffset + i * stride;
            output[i] = componentType switch
            {
                5121 => bin[at],
                5123 => BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(at, 2)),
                5125 => BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(at, 4)),
                _ => 0
            };
        }

        return output;
    }

    private static float[] ComputeNormals(float[] positions, uint[]? indices)
    {
        var normals = new float[positions.Length];
        var triangleCount = indices != null ? indices.Length / 3 : positions.Length / 9;
        for (var t = 0; t < triangleCount; t++)
        {
            var i0 = indices != null ? (int)indices[t * 3] : t * 3;
            var i1 = indices != null ? (int)indices[t * 3 + 1] : t * 3 + 1;
            var i2 = indices != null ? (int)indices[t * 3 + 2] : t * 3 + 2;
            var p0 = new Vector3(positions[i0 * 3], positions[i0 * 3 + 1], positions[i0 * 3 + 2]);
            var p1 = new Vector3(positions[i1 * 3], positions[i1 * 3 + 1], positions[i1 * 3 + 2]);
            var p2 = new Vector3(positions[i2 * 3], positions[i2 * 3 + 1], positions[i2 * 3 + 2]);
            var n = Vector3.Cross(p1 - p0, p2 - p0);
            foreach (var i in new[] { i0, i1, i2 })
            {
                normals[i * 3] += n.X;
                normals[i * 3 + 1] += n.Y;
                normals[i * 3 + 2] += n.Z;
            }
        }

        if (normals.All(v => Math.Abs(v) < 1e-9f))
        {
            for (var i = 0; i < normals.Length; i += 3)
            {
                normals[i + 1] = 1f;
            }
        }

        NormalizeNormals(normals);
        return normals;
    }

    private static void NormalizeNormals(float[] normals)
    {
        for (var i = 0; i + 2 < normals.Length; i += 3)
        {
            var length = MathF.Sqrt(normals[i] * normals[i] + normals[i + 1] * normals[i + 1] + normals[i + 2] * normals[i + 2]);
            if (length > 1e-9f)
            {
                normals[i] /= length;
                normals[i + 1] /= length;
                normals[i + 2] /= length;
            }
            else
            {
                normals[i] = 0f;
                normals[i + 1] = 1f;
                normals[i + 2] = 0f;
            }
        }
    }
}
