using AssetRipper.Assets;
using AssetRipper.Export.Modules.Audio;
using AssetRipper.Import.Logging;
using AssetRipper.SourceGenerated.Classes.ClassID_83;
using AssetRipper.SourceGenerated.Extensions;

namespace AssetRipper.Export.UnityProjects.Audio;

public class NativeAudioExporter : BinaryAssetExporter
{
	public override bool TryCreateCollection(IUnityObjectBase asset, [NotNullWhen(true)] out IExportCollection? exportCollection)
	{
		if (asset is IAudioClip clip)
		{
			exportCollection = new NativeAudioExportCollection(this, clip);
			return true;
		}
		else
		{
			exportCollection = null;
			return false;
		}
	}

	public override bool Export(IExportContainer container, IUnityObjectBase asset, string path, FileSystem fileSystem)
	{
		IAudioClip audioClip = (IAudioClip)asset;

		byte[] data = audioClip.GetAudioData();
		if (data.Length == 0)
		{
			Logger.Log(LogType.Warning, LogCategory.Export, $"Can't export '{audioClip.GetBestName()}' because no valid data was found");
			return false;
		}
		else
		{
			// 原始音频数据有时本身就是「长度字段为 0」的 wav，Unity 会导入失败。
			// 写盘前校一遍；不是标准 wav 的（ogg 等）原样返回。
			data = AudioConverter.WithCorrectRiffSizes(data);
			fileSystem.File.WriteAllBytes(path, data);
			return true;
		}
	}
}
