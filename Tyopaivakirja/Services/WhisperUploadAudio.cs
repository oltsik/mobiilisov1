using System.Text;

namespace Tyopaivakirja.Services;

/// <summary>
/// Valmistelee äänitiedoston Whisper-rajapintaan: PCM16-WAV säilyy, IEEE-float-WAV muunnetaan,
/// pääte annetaan aina tiedostonimen perusteella (OpenAI validoi sisällön).
/// </summary>
public static class WhisperUploadAudio
{
	public static async Task<(Stream Stream, string UploadFileName)> OpenForUploadAsync(string filePath, CancellationToken cancellationToken = default)
	{
		var bytes = await File.ReadAllBytesAsync(filePath, cancellationToken).ConfigureAwait(false);
		if (bytes.Length < 12)
			throw new InvalidOperationException("Äänitiedosto on liian pieni tai tyhjä.");

		// MP4 / M4A (ftyp @ offset 4)
		if (bytes.Length >= 8
			&& bytes[4] == (byte)'f'
			&& bytes[5] == (byte)'t'
			&& bytes[6] == (byte)'y'
			&& bytes[7] == (byte)'p')
			return (new MemoryStream(bytes, writable: false), "upload.m4a");

		if (bytes.Length >= 4
			&& bytes[0] == (byte)'f'
			&& bytes[1] == (byte)'L'
			&& bytes[2] == (byte)'a'
			&& bytes[3] == (byte)'C')
			return (new MemoryStream(bytes, writable: false), "upload.flac");

		// MP3 (ID3 tai frame sync)
		if (bytes.Length >= 3 && bytes[0] == 0x49 && bytes[1] == 0x44 && bytes[2] == 0x33)
			return (new MemoryStream(bytes, writable: false), "upload.mp3");
		if (bytes.Length >= 2 && bytes[0] == 0xFF && (bytes[1] & 0xE0) == 0xE0)
			return (new MemoryStream(bytes, writable: false), "upload.mp3");

		if (!IsRiffWave(bytes))
		{
			var ext = Path.GetExtension(filePath).ToLowerInvariant();
			if (ext is ".wav" or ".wave")
			{
				var converted = TryConvertUnknownWaveLike(bytes);
				if (converted is not null)
					return (new MemoryStream(converted, writable: false), "upload.wav");
			}

			var fallback = string.IsNullOrEmpty(ext) ? "upload.bin" : $"upload{ext}";
			return (new MemoryStream(bytes, writable: false), fallback);
		}

		if (!TryParseWaveChunks(bytes, out var fmt, out var dataOffset, out var dataSize))
			throw new InvalidOperationException("WAV-tiedoston rakenne ei kelpaa.");

		// PCM 16-bit little-endian (Whisper-yhteensopiva sellaisenaan)
		if (fmt.AudioFormat == 1 && fmt.BitsPerSample == 16)
			return (new MemoryStream(bytes, writable: false), "upload.wav");

		// IEEE float 32-bit (tyypillinen Windows / WASAPI -nauhoitus) → PCM16
		if (fmt.AudioFormat == 3 && fmt.BitsPerSample == 32)
		{
			var pcm = ConvertFloat32LeToPcm16(bytes, dataOffset, dataSize, fmt.NumChannels);
			var wav = BuildWavPcm16Le(fmt.NumChannels, fmt.SampleRate, pcm);
			return (new MemoryStream(wav, writable: false), "upload.wav");
		}

		// PCM 8-bit → PCM16
		if (fmt.AudioFormat == 1 && fmt.BitsPerSample == 8)
		{
			var pcm = ConvertPcm8ToPcm16(bytes, dataOffset, dataSize, fmt.NumChannels);
			var wav = BuildWavPcm16Le(fmt.NumChannels, fmt.SampleRate, pcm);
			return (new MemoryStream(wav, writable: false), "upload.wav");
		}

		// PCM 32-bit integer → PCM16
		if (fmt.AudioFormat == 1 && fmt.BitsPerSample == 32)
		{
			var pcm = ConvertPcm32LeToPcm16(bytes, dataOffset, dataSize, fmt.NumChannels);
			var wav = BuildWavPcm16Le(fmt.NumChannels, fmt.SampleRate, pcm);
			return (new MemoryStream(wav, writable: false), "upload.wav");
		}

		throw new InvalidOperationException(
			$"Äänimuotoa ei tueta Whisper-lähetykseen (WAV format={fmt.AudioFormat}, bits={fmt.BitsPerSample}).");
	}

	static byte[]? TryConvertUnknownWaveLike(byte[] bytes)
	{
		if (!TryParseWaveChunks(bytes, out var fmt, out var dataOffset, out var dataSize))
			return null;

		if (fmt.AudioFormat == 3 && fmt.BitsPerSample == 32)
			return BuildWavPcm16Le(fmt.NumChannels, fmt.SampleRate,
				ConvertFloat32LeToPcm16(bytes, dataOffset, dataSize, fmt.NumChannels));
		if (fmt.AudioFormat == 1 && fmt.BitsPerSample == 32)
			return BuildWavPcm16Le(fmt.NumChannels, fmt.SampleRate,
				ConvertPcm32LeToPcm16(bytes, dataOffset, dataSize, fmt.NumChannels));
		return null;
	}

	static bool IsRiffWave(byte[] b) =>
		b.Length >= 12
		&& b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'F'
		&& b[8] == (byte)'W' && b[9] == (byte)'A' && b[10] == (byte)'V' && b[11] == (byte)'E';

	readonly record struct FmtInfo(ushort AudioFormat, ushort NumChannels, uint SampleRate, ushort BitsPerSample);

	static bool TryParseWaveChunks(byte[] src, out FmtInfo fmt, out int dataOffset, out int dataSize)
	{
		fmt = default;
		dataOffset = 0;
		dataSize = 0;
		if (!IsRiffWave(src))
			return false;

		var offset = 12;
		var foundFmt = false;
		var foundData = false;
		ushort audioFormat = 0, numChannels = 0, bitsPerSample = 0;
		uint sampleRate = 0;

		while (offset + 8 <= src.Length)
		{
			var id = Encoding.ASCII.GetString(src, offset, 4);
			var size = BitConverter.ToInt32(src, offset + 4);
			if (size < 0 || offset + 8 + size > src.Length)
				return false;

			var payload = offset + 8;
			if (id == "fmt ")
			{
				if (size < 16)
					return false;
				audioFormat = BitConverter.ToUInt16(src, payload);
				numChannels = BitConverter.ToUInt16(src, payload + 2);
				sampleRate = BitConverter.ToUInt32(src, payload + 4);
				bitsPerSample = BitConverter.ToUInt16(src, payload + 14);
				foundFmt = true;
			}
			else if (id == "data")
			{
				dataOffset = payload;
				dataSize = size;
				foundData = true;
				break;
			}

			offset = payload + size + (size & 1);
		}

		if (!foundFmt || !foundData)
			return false;

		fmt = new FmtInfo(audioFormat, numChannels, sampleRate, bitsPerSample);
		return true;
	}

	static short[] ConvertFloat32LeToPcm16(byte[] src, int dataOffset, int dataSize, int channels)
	{
		if (channels <= 0 || dataSize <= 0 || dataOffset + dataSize > src.Length)
			return [];

		var frameBytes = 4 * channels;
		var frames = dataSize / frameBytes;
		var samples = new short[frames * channels];
		var p = dataOffset;
		var i = 0;
		for (var f = 0; f < frames; f++)
		{
			for (var c = 0; c < channels; c++)
			{
				var fv = BitConverter.ToSingle(src, p);
				p += 4;
				if (float.IsNaN(fv) || float.IsInfinity(fv))
					fv = 0;
				fv = Math.Clamp(fv, -1f, 1f);
				samples[i++] = (short)(fv * 32767f);
			}
		}

		return samples;
	}

	static short[] ConvertPcm8ToPcm16(byte[] src, int dataOffset, int dataSize, int channels)
	{
		if (channels <= 0 || dataSize <= 0 || dataOffset + dataSize > src.Length)
			return [];

		var samples = new short[dataSize];
		for (var i = 0; i < dataSize; i++)
		{
			var u = src[dataOffset + i];
			samples[i] = (short)((u - 128) * 256);
		}

		return samples;
	}

	static short[] ConvertPcm32LeToPcm16(byte[] src, int dataOffset, int dataSize, int channels)
	{
		if (channels <= 0 || dataSize <= 0 || dataOffset + dataSize > src.Length)
			return [];

		var frameBytes = 4 * channels;
		var frames = dataSize / frameBytes;
		var samples = new short[frames * channels];
		var p = dataOffset;
		var i = 0;
		for (var f = 0; f < frames; f++)
		{
			for (var c = 0; c < channels; c++)
			{
				var v = BitConverter.ToInt32(src, p);
				p += 4;
				var s = v >> 16;
				if (s > short.MaxValue)
					s = short.MaxValue;
				else if (s < short.MinValue)
					s = short.MinValue;
				samples[i++] = (short)s;
			}
		}

		return samples;
	}

	static byte[] BuildWavPcm16Le(int channels, uint sampleRate, short[] interleavedSamples)
	{
		var numChannels = (ushort)Math.Clamp(channels, 1, 32);
		var bitsPerSample = (ushort)16;
		var blockAlign = (ushort)(numChannels * (bitsPerSample / 8));
		var byteRate = sampleRate * blockAlign;
		var dataBytes = interleavedSamples.Length * 2;

		using var ms = new MemoryStream(44 + dataBytes);
		var w = new BinaryWriter(ms);
		w.Write(Encoding.ASCII.GetBytes("RIFF"));
		w.Write(36 + dataBytes);
		w.Write(Encoding.ASCII.GetBytes("WAVE"));
		w.Write(Encoding.ASCII.GetBytes("fmt "));
		w.Write(16);
		w.Write((ushort)1);
		w.Write(numChannels);
		w.Write(sampleRate);
		w.Write(byteRate);
		w.Write(blockAlign);
		w.Write(bitsPerSample);
		w.Write(Encoding.ASCII.GetBytes("data"));
		w.Write(dataBytes);
		foreach (var s in interleavedSamples)
			w.Write(s);

		return ms.ToArray();
	}
}
