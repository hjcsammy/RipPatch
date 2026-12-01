using AssetRipper.Assets;
using AssetRipper.Assets.Collections;
using AssetRipper.Export.Modules.Textures;
using AssetRipper.Processing;
using AssetRipper.Processing.Textures;
using AssetRipper.SourceGenerated;
using AssetRipper.SourceGenerated.Classes.ClassID_213;
using AssetRipper.SourceGenerated.Classes.ClassID_28;
using AssetRipper.SourceGenerated.Enums;
using AssetRipper.SourceGenerated.Extensions;
using AssetRipper.SourceGenerated.Subclasses.PPtr_Texture2D;
using AssetRipper.SourceGenerated.Subclasses.SpriteRenderData;
using AssetRipper.TextureDecoder.Rgb;
using AssetRipper.TextureDecoder.Rgb.Formats;
using System.Numerics;
using System.Reflection;

namespace AssetRipper.Export.UnityProjects.Textures;

/// <summary>
/// Splits a sprite packed inside a SpriteAtlas page into a standalone sprite asset.
///
/// <para><b>Problem.</b>After the atlas data is restored into <c>m_RD</c>, a packed sprite's
/// <c>m_RD.texture</c> is the <b>whole atlas page</b> and <c>m_RD.textureRect</c> is a window
/// inside it. Exporting that as-is only makes sense with a texture importer (one png plus
/// N sub-sprite entries). But a prefab references the <b>sprite asset</b>, and Unity cannot show
/// a sprite whose texture is a huge atlas page — the sprite ends up blank in the editor.</para>
///
/// <para><b>Fix.</b>Decode the atlas page, crop the sprite's own rectangle (undoing the packing
/// rotation), create a Texture2D holding exactly those pixels, and repoint <c>m_RD.texture</c> at
/// it with the rect reset to "the whole texture is this sprite". The sprite asset keeps its
/// identity, so every prefab reference still resolves.</para>
/// </summary>
public static class SpriteAtlasFlattener
{
	private const string TextureDirectory = "Assets/Sprite";

	/// <summary>
	/// Decodes an atlas page once so every sprite packed into it can share the pixels.
	/// Decoding per sprite would re-decode a 4096x4096 page thousands of times.
	/// </summary>
	public static bool TryDecodePage(ITexture2D atlasTexture, out byte[] pixels, out int width, out int height)
	{
		return TryDecodeRgba32(atlasTexture, out pixels, out width, out height);
	}

	/// <summary>Crops and re-points a packed sprite. Returns false (leaving it untouched) on failure.</summary>
	public static bool TryFlatten(
		GameData gameData,
		ISprite sprite,
		ITexture2D atlasTexture,
		byte[] atlasPixels,
		[NotNullWhen(true)] out ITexture2D? flattened)
	{
		flattened = null;
		ISpriteRenderData rd = sprite.RD;
		if (rd.Texture is not IPPtr_Texture2D pointer)
		{
			return false;
		}

		int atlasWidth = atlasTexture.Width_C28;
		int atlasHeight = atlasTexture.Height_C28;
		float pixelsToUnits = sprite.PixelsToUnits;
		if (atlasWidth <= 0 || atlasHeight <= 0 || pixelsToUnits <= 0.0f)
		{
			return false;
		}

		float rx = rd.TextureRect.X;
		float ry = rd.TextureRect.Y;
		float rw = rd.TextureRect.Width;
		float rh = rd.TextureRect.Height;
		if (rw <= 0.0f || rh <= 0.0f)
		{
			return false;
		}

		int x0 = Math.Clamp((int)MathF.Floor(rx), 0, atlasWidth);
		int y0 = Math.Clamp((int)MathF.Floor(ry), 0, atlasHeight);
		int x1 = Math.Clamp((int)MathF.Ceiling(rx + rw), 0, atlasWidth);
		int y1 = Math.Clamp((int)MathF.Ceiling(ry + rh), 0, atlasHeight);
		int width = x1 - x0;
		int height = y1 - y0;
		if (width <= 0 || height <= 0)
		{
			return false;
		}

		if (atlasPixels.Length < (long)atlasWidth * atlasHeight * 4)
		{
			return false;
		}

		byte[] pixels = CropBottomLeft(atlasPixels, atlasWidth, atlasHeight, x0, y0, width, height);
		ApplyPackingRotation(ref pixels, ref width, ref height, rd);

		if (!TryCreateTexture(gameData, sprite, pixels, width, height, out ITexture2D? texture))
		{
			return false;
		}

		sprite.Collection.AddDependency(texture.Collection);
		pointer.SetAsset(sprite.Collection, texture);
		if (rd.Texture.TryGetAsset(sprite.Collection) is null)
		{
			return false;
		}

		float pivotX = sprite.Has_Pivot() ? sprite.Pivot.X : 0.5f;
		float pivotY = sprite.Has_Pivot() ? sprite.Pivot.Y : 0.5f;
		bool hasUvs = TryComputeUvs(rd, width, height, pixelsToUnits, out float[] uvs, out int vertexCount);

		rd.TextureRect.X = 0.0f;
		rd.TextureRect.Y = 0.0f;
		rd.TextureRect.Width = width;
		rd.TextureRect.Height = height;
		rd.TextureRectOffset.X = 0.0f;
		rd.TextureRectOffset.Y = 0.0f;
		if (rd.Has_AlphaTexture())
		{
			rd.AlphaTexture.Reset();
		}
		if (rd.Has_AtlasRectOffset())
		{
			rd.AtlasRectOffset.X = 0.0f;
			rd.AtlasRectOffset.Y = 0.0f;
		}
		if (rd.Has_UvTransform())
		{
			rd.UvTransform.CopyValues(new Vector4(width * pixelsToUnits, 0.5f, height * pixelsToUnits, 0.5f));
		}

		if (hasUvs)
		{
			CommitUvs(rd, uvs, vertexCount);
		}

		sprite.Rect.X = 0.0f;
		sprite.Rect.Y = 0.0f;
		sprite.Rect.Width = width;
		sprite.Rect.Height = height;
		if (sprite.Has_Pivot())
		{
			sprite.Pivot.X = pivotX;
			sprite.Pivot.Y = pivotY;
		}
		sprite.Offset.X = (pivotX - 0.5f) * width;
		sprite.Offset.Y = (pivotY - 0.5f) * height;

		return true;
	}

	/// <summary>Decodes a texture as RGBA32, bottom-left origin (matching m_RD.textureRect).</summary>
	private static bool TryDecodeRgba32(ITexture2D texture, out byte[] rgba, out int width, out int height)
	{
		rgba = [];
		width = 0;
		height = 0;

		if (!TextureConverter.TryConvertToBitmap(texture, out DirectBitmap bitmap) || bitmap.IsEmpty)
		{
			return false;
		}

		DirectBitmap layer = bitmap.Depth <= 1 ? bitmap : bitmap.GetLayer(0);
		width = layer.Width;
		height = layer.Height;

		if (layer is DirectBitmap<ColorRGBA<byte>, byte> rgbaBitmap)
		{
			rgba = rgbaBitmap.Bits.ToArray();
		}
		else
		{
			Type type = layer.GetType();
			if (!type.IsGenericType || type.GetGenericArguments() is not { Length: 2 } args)
			{
				return false;
			}
			MethodInfo? method = typeof(SpriteAtlasFlattener).GetMethod(nameof(ConvertToRgba32), BindingFlags.NonPublic | BindingFlags.Static);
			if (method is null)
			{
				return false;
			}
			object?[] parameters = [layer, null];
			if (method.MakeGenericMethod(args[0], args[1]).Invoke(null, parameters) is not true || parameters[1] is not byte[] converted)
			{
				return false;
			}
			rgba = converted;
		}

		// TextureConverter returns top-left origin; flip so y matches m_RD.textureRect.
		FlipVertically(rgba, width, height);
		return true;
	}

	private static bool ConvertToRgba32<TColor, TChannel>(DirectBitmap bitmap, out byte[] rgba)
		where TColor : unmanaged, IColor<TChannel>
		where TChannel : unmanaged
	{
		RgbConverter.Convert<TColor, TChannel, ColorRGBA<byte>, byte>(bitmap.Bits, bitmap.Width, bitmap.Height, out rgba);
		return true;
	}

	private static void FlipVertically(byte[] rgba, int width, int height)
	{
		int rowBytes = width * 4;
		byte[] temp = new byte[rowBytes];
		for (int top = 0, bottom = height - 1; top < bottom; top++, bottom--)
		{
			int a = top * rowBytes;
			int b = bottom * rowBytes;
			Buffer.BlockCopy(rgba, a, temp, 0, rowBytes);
			Buffer.BlockCopy(rgba, b, rgba, a, rowBytes);
			Buffer.BlockCopy(temp, 0, rgba, b, rowBytes);
		}
	}

	private static byte[] CropBottomLeft(byte[] source, int sourceWidth, int sourceHeight, int x, int y, int width, int height)
	{
		byte[] result = new byte[width * height * 4];
		int rowBytes = width * 4;
		for (int row = 0; row < height; row++)
		{
			int sourceRow = y + row;
			if (sourceRow < 0 || sourceRow >= sourceHeight)
			{
				continue;
			}
			int start = ((sourceRow * sourceWidth) + x) * 4;
			if (start < 0 || start + rowBytes > source.Length)
			{
				continue;
			}
			Buffer.BlockCopy(source, start, result, row * rowBytes, rowBytes);
		}
		return result;
	}

	private static void ApplyPackingRotation(ref byte[] pixels, ref int width, ref int height, ISpriteRenderData rd)
	{
		if (!rd.IsPacked)
		{
			return;
		}

		SpritePackingRotation rotation = rd.PackingRotation;
		if (rotation is SpritePackingRotation.None)
		{
			return;
		}

		int sourceWidth = width;
		int sourceHeight = height;
		int targetWidth = rotation is SpritePackingRotation.Rotate90 ? sourceHeight : sourceWidth;
		int targetHeight = rotation is SpritePackingRotation.Rotate90 ? sourceWidth : sourceHeight;
		byte[] target = new byte[pixels.Length];

		for (int sy = 0; sy < sourceHeight; sy++)
		{
			for (int sx = 0; sx < sourceWidth; sx++)
			{
				int os = ((sy * sourceWidth) + sx) * 4;
				int tx = rotation switch
				{
					SpritePackingRotation.Rotate90 => sy,
					SpritePackingRotation.Rotate180 => sourceWidth - 1 - sx,
					SpritePackingRotation.FlipHorizontal => sourceWidth - 1 - sx,
					_ => sx,
				};
				int ty = rotation switch
				{
					SpritePackingRotation.Rotate90 => sourceWidth - 1 - sx,
					SpritePackingRotation.Rotate180 => sourceHeight - 1 - sy,
					SpritePackingRotation.FlipVertical => sourceHeight - 1 - sy,
					_ => sy,
				};
				int ot = ((ty * targetWidth) + tx) * 4;
				target[ot] = pixels[os];
				target[ot + 1] = pixels[os + 1];
				target[ot + 2] = pixels[os + 2];
				target[ot + 3] = pixels[os + 3];
			}
		}

		pixels = target;
		width = targetWidth;
		height = targetHeight;
	}

	private static bool TryCreateTexture(GameData gameData, ISprite sprite, byte[] pixels, int width, int height, [NotNullWhen(true)] out ITexture2D? texture)
	{
		texture = null;
		try
		{
			ProcessedAssetCollection collection = gameData.AddNewProcessedCollection("Sprite Flatten Storage");
			collection.SetLayout(sprite.Collection.Version, sprite.Collection.Platform, sprite.Collection.Flags);
			// The sprite points into this collection, so the PPtr carrier must depend on it.
			sprite.Collection.AddDependency(collection);

			ITexture2D created = collection.CreateAsset((int)ClassIDType.Texture2D, static info => Texture2D.Create(info));
			created.Width_C28 = width;
			created.Height_C28 = height;
			created.Format_C28E = TextureFormat.RGBA32;
			created.ImageData_C28 = pixels;
			created.ImageCount_C28 = 1;
			created.IsReadable_C28 = false;
			created.LightmapFormat_C28 = 0;
			created.Dimension_C28 = 0;

			if (created.Has_CompleteImageSize_C28_UInt32())
			{
				created.CompleteImageSize_C28_UInt32 = (uint)pixels.Length;
			}
			else if (created.Has_CompleteImageSize_C28_Int32())
			{
				created.CompleteImageSize_C28_Int32 = pixels.Length;
			}
			if (created.Has_MipMap_C28())
			{
				created.MipMap_C28 = false;
			}
			if (created.Has_MipCount_C28())
			{
				created.MipCount_C28 = 1;
			}
			if (created.Has_MipsStripped_C28())
			{
				created.MipsStripped_C28 = 0;
			}
			if (created.Has_StreamData_C28())
			{
				created.StreamData_C28?.Reset();
			}
			if (created.Has_StreamingMipmaps_C28())
			{
				created.StreamingMipmaps_C28 = false;
			}
			if (created.Has_DownscaleFallback_C28())
			{
				created.DownscaleFallback_C28 = false;
			}
			if (created.Has_VTOnly_C28())
			{
				created.VTOnly_C28 = false;
			}
			if (created.Has_AlphaIsTransparency_C28())
			{
				created.AlphaIsTransparency_C28 = true;
			}

			created.OverrideDirectory = TextureDirectory;
			created.OriginalDirectory = TextureDirectory;

			string name = sprite.GetBestName();
			if (!string.IsNullOrEmpty(name))
			{
				created.Name_C28 = name;
				created.OriginalName = name;
				created.OverrideName = name;
			}

			// Give the texture its own SpriteInformationObject and claim the sprite.
			// TextureAssetExporter.TryCreateCollection only handles textures whose
			// MainAsset is a SpriteInformationObject; without this the texture would
			// fall through to the generic YAML path and be written as "<name>.texture2D"
			// with a NativeFormatImporter instead of "<name>.png" with a TextureImporter.
			SpriteInformationObject group = collection.CreateAsset(
				-1, created, static (info, tex) => new SpriteInformationObject(info, tex));
			group.AddToDictionary(sprite, null);

			// The sprite must leave the atlas group, or two collections claim it.
			if (sprite.MainAsset is SpriteInformationObject previous)
			{
				previous.RemoveFromDictionary(sprite);
			}

			created.MainAsset = null;
			sprite.MainAsset = null;
			group.SetMainAsset();

			texture = created;
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static bool TryComputeUvs(ISpriteRenderData rd, int width, int height, float pixelsToUnits, out float[] uvs, out int vertexCount)
	{
		uvs = [];
		vertexCount = 0;

		if (!rd.Has_Vertices() || rd.Vertices.Count == 0)
		{
			// Modern sprites keep the mesh in VertexData; the rect is now the whole
			// texture, so the outline patch regenerates uv from the rect anyway.
			return false;
		}

		vertexCount = rd.Vertices.Count;
		float halfWidth = width * 0.5f;
		float halfHeight = height * 0.5f;
		uvs = new float[vertexCount * 2];
		for (int i = 0; i < vertexCount; i++)
		{
			uvs[i * 2] = ((rd.Vertices[i].Pos.X * pixelsToUnits) + halfWidth) / width;
			uvs[(i * 2) + 1] = ((rd.Vertices[i].Pos.Y * pixelsToUnits) + halfHeight) / height;
		}
		return true;
	}

	private static void CommitUvs(ISpriteRenderData rd, float[] uvs, int vertexCount)
	{
		if (!rd.Has_Vertices() || rd.Vertices.Count != vertexCount)
		{
			return;
		}
		for (int i = 0; i < vertexCount; i++)
		{
			rd.Vertices[i].Uv.X = uvs[i * 2];
			rd.Vertices[i].Uv.Y = uvs[(i * 2) + 1];
		}
	}
}
