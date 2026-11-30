using AssetRipper.Import.Logging;
using NAudio.Vorbis;
using NAudio.Wave;
using System.Buffers.Binary;
using System.Text;

namespace AssetRipper.Export.Modules.Audio;

public static class AudioConverter
{
	public static byte[] OggToWav(byte[] oggData)
	{
		ArgumentNullException.ThrowIfNull(oggData);

		if (oggData.Length == 0)
		{
			return [];
		}

		try
		{
			using VorbisWaveReader vorbisStream = new VorbisWaveReader(new MemoryStream(oggData), true);
			using MemoryStream writeStream = new MemoryStream();

			// 关键：先写一个「已知总长度」的 WAV 头，再直接写采样数据。
			//
			// 不用 WaveFileWriter.WriteWavFileToStream：它对这种场景写出来的头里
			// RIFF 块大小与 data 块大小都是 0（写完也不回填），Unity 会因此判定
			// 「音频有 0 帧采样」而导入失败：FSBTool ERROR: Failed decoding audio clip。
			// 这里自己拼头，长度按 vorbisStream.Length 精确写入，不依赖任何「回填」或
			// 「是否 Seek 过」的行为——实测那些都会在发布版里失效。
			int channels = vorbisStream.WaveFormat.Channels;
			int sampleRate = vorbisStream.WaveFormat.SampleRate;
			int bitsPerSample = vorbisStream.WaveFormat.BitsPerSample;
			// WaveFormatEncoding.Pcm（1），16bit，与 NAudio 原来输出的 PCM 一致
			long totalSamples = vorbisStream.Length / Math.Max(1, channels * (bitsPerSample / 8));

			WriteWavHeader(writeStream, channels, sampleRate, bitsPerSample, totalSamples);

			byte[] buffer = new byte[64 * 1024];
			int read;
			while ((read = vorbisStream.Read(buffer, 0, buffer.Length)) > 0)
			{
				writeStream.Write(buffer, 0, read);
			}

			byte[] wavData = writeStream.ToArray();
			// 兜底：长度字段与实际字节数对齐（某些文件 vorbisStream.Length 为 0）
			return WithCorrectRiffSizes(wavData);
		}
		catch (Exception ex)
		{
			Logger.Error(LogCategory.Export, "Failed to convert audio from OGG to WAV", ex);
			return [];
		}
	}

	/// <summary>
	/// 写标准 44 字节 WAV 头（RIFF/WAVE/fmt 16/data）。
	/// </summary>
	private static void WriteWavHeader(Stream stream, int channels, int sampleRate, int bitsPerSample, long totalSamples)
	{
		const int HeaderSize = 44;
		const int FormatPcm = 1;

		int blockAlign = channels * (bitsPerSample / 8);
		long dataSize = totalSamples * blockAlign;
		// RIFF 块大小是 32 位字段。超长音频（> 4GB）无法用标准 WAV 表示，
		// 这里封顶而不是让数值回绕成负数。
		uint riffSize = (uint)Math.Clamp(dataSize + (HeaderSize - 8), 0, uint.MaxValue);

		Span<byte> header = stackalloc byte[HeaderSize];
		Encoding.ASCII.GetBytes("RIFF", header);
		BinaryPrimitives.WriteUInt32LittleEndian(header[4..], riffSize);
		Encoding.ASCII.GetBytes("WAVE", header[8..]);
		Encoding.ASCII.GetBytes("fmt ", header[12..]);
		BinaryPrimitives.WriteUInt32LittleEndian(header[16..], 16);
		BinaryPrimitives.WriteUInt16LittleEndian(header[20..], FormatPcm);
		BinaryPrimitives.WriteUInt16LittleEndian(header[22..], (ushort)channels);
		BinaryPrimitives.WriteUInt32LittleEndian(header[24..], (uint)sampleRate);
		BinaryPrimitives.WriteUInt32LittleEndian(header[28..], (uint)(sampleRate * blockAlign));
		BinaryPrimitives.WriteUInt16LittleEndian(header[32..], (ushort)blockAlign);
		BinaryPrimitives.WriteUInt16LittleEndian(header[34..], (ushort)bitsPerSample);
		Encoding.ASCII.GetBytes("data", header[36..]);
		BinaryPrimitives.WriteUInt32LittleEndian(header[40..], (uint)Math.Clamp(dataSize, 0, uint.MaxValue));

		stream.Write(header);
	}

	/// <summary>
	/// 确保 wav 数据里的两个长度字段（RIFF 块大小、data 块大小）与实际字节数一致。
	/// 长度字段为 0 的 wav 会被 Unity 判成「0 帧采样」而导入失败
	/// （FSBTool ERROR: Failed decoding audio clip）。
	///
	/// <para>公开给导出路径做最后一道保障：不管音频数据从哪条分支产出，
	/// 写盘前都校一遍。只处理标准 44 字节头（<c>fmt </c> 块大小 16、紧跟着 <c>data</c>）；
	/// 结构对不上的文件（ogg 等）原样返回。</para>
	/// </summary>
	/// <returns>需要修正时返回<b>新数组</b>；数据本来就正确或不是标准 wav 时返回传入的同一个数组。</returns>
	public static byte[] WithCorrectRiffSizes(byte[] wavData)
	{
		const int RiffSizeOffset = 4;
		const int DataSizeOffset = 40;
		const int StandardHeaderLength = 44;

		if (wavData.Length < StandardHeaderLength
			|| Encoding.ASCII.GetString(wavData, 0, 4) != "RIFF"
			|| Encoding.ASCII.GetString(wavData, 8, 4) != "WAVE"
			|| Encoding.ASCII.GetString(wavData, 12, 4) != "fmt "
			|| Encoding.ASCII.GetString(wavData, 36, 4) != "data")
		{
			return wavData; // 不是标准 wav：不动
		}

		uint riffSize = (uint)(wavData.Length - 8);
		uint dataSize = (uint)(wavData.Length - StandardHeaderLength);
		if (BinaryPrimitives.ReadUInt32LittleEndian(wavData.AsSpan(RiffSizeOffset)) == riffSize
			&& BinaryPrimitives.ReadUInt32LittleEndian(wavData.AsSpan(DataSizeOffset)) == dataSize)
		{
			return wavData; // 本来正确，不复制
		}

		byte[] fixedData = (byte[])wavData.Clone();
		BinaryPrimitives.WriteUInt32LittleEndian(fixedData.AsSpan(RiffSizeOffset), riffSize);
		BinaryPrimitives.WriteUInt32LittleEndian(fixedData.AsSpan(DataSizeOffset), dataSize);
		return fixedData;
	}
}
