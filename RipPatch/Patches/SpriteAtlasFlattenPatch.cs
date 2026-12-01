using AssetRipper.Assets;
using AssetRipper.Export.UnityProjects.Textures;
using AssetRipper.IO.Files;
using AssetRipper.Processing;
using AssetRipper.Processing.Textures;
using AssetRipper.SourceGenerated.Classes.ClassID_213;
using AssetRipper.SourceGenerated.Classes.ClassID_28;
using AssetRipper.SourceGenerated.Classes.ClassID_687078895;
using RipPatch.Patching;

namespace RipPatch.Patches;

/// <summary>
/// 把被打进 SpriteAtlas 的子 Sprite 拆成独立 Sprite 资产。
///
/// <para><b>问题。</b>上游把图集数据还原进 <c>m_RD</c> 之后，图集子 Sprite 的
/// <c>m_RD.texture</c> 指向<b>整页图集</b>（4096×4096 的 sactx 页），
/// <c>m_RD.textureRect</c> 只是页里的一小块。这种 Sprite 只有在「纹理 + importer 子图」的
/// 形态下才有意义；而 Prefab 引用的是 <b>Sprite 资产本身</b>，Unity 打开时拿不到它自己那块像素，
/// 表现就是空白。</para>
///
/// <para><b>修法。</b>导出前逐个裁出子 Sprite 自己的像素，建一张独立纹理，
/// 把 <c>m_RD.texture</c> 指过去、rect / offset / uvTransform 重置成「整张纹理 = 这一个 Sprite」。
/// Sprite 资产本身不变，Prefab 引用继续有效。</para>
/// </summary>
internal static class SpriteAtlasFlattenPatch
{
    [PatchMethod(typeof(SpriteProcessor), nameof(SpriteProcessor.Process), PatchType = PatchType.Postfix,
        Priority = HarmonyLib.Priority.High)]
    public static void FlattenAtlasedSprites(GameData gameData)
    {
        try
        {
            Flatten(gameData);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[SpriteFlatten] skipped: {ex.GetType().Name}: {ex.Message}");
        }
    }

    internal static int FlattenForTesting(GameData gameData) => Flatten(gameData);

    private static int Flatten(GameData gameData)
    {
        // 按图集页分组：只有「一页挂多个 Sprite」才需要拆
        Dictionary<ITexture2D, List<ISprite>> byPage = new();
        foreach (SpriteInformationObject group in gameData.GameBundle
            .FetchAssetCollections()
            .Where(static c => !SpecialFileNames.IsDefaultResourceOrBuiltinExtra(c.Name))
            .SelectMany(static c => c)
            .OfType<SpriteInformationObject>())
        {
            if (group.Sprites.Count <= 1)
            {
                continue;
            }

            ITexture2D page = group.Texture;
            if (!byPage.TryGetValue(page, out List<ISprite>? list))
            {
                list = new List<ISprite>();
                byPage.Add(page, list);
            }
            foreach (ISprite sprite in group.Sprites.Keys)
            {
                list.Add(sprite);
            }
        }

        if (byPage.Count == 0)
        {
            Console.WriteLine("[SpriteFlatten] no packed sprite found; every texture is already dedicated");
            return 0;
        }

        int flattened = 0;
        int failed = 0;
        foreach ((ITexture2D page, List<ISprite> sprites) in byPage)
        {
            // Decode the atlas page once and share the pixels across every sprite on it.
            // A 4096x4096 page decodes to ~67 MB; doing that per sprite (tens per page,
            // hundreds of pages) is what used to make the import appear to hang.
            if (!SpriteAtlasFlattener.TryDecodePage(page, out byte[] pagePixels, out _, out _))
            {
                failed += sprites.Count;
                continue;
            }

            foreach (ISprite sprite in sprites)
            {
                if (SpriteAtlasFlattener.TryFlatten(gameData, sprite, page, pagePixels, out _))
                {
                    flattened++;
                }
                else
                {
                    failed++;
                }
            }
        }

        Console.WriteLine($"[SpriteFlatten] flattened {flattened} packed sprite(s) into standalone textures ({failed} skipped)");
        return flattened;
    }
}
