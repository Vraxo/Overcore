using AwesomeAssertions;
using Overcore.Audio;
using Overcore.Core;
using System.Buffers.Binary;
using System.Text;
using Xunit;

namespace Overcore.Tests.Audio;

public sealed class AudioDecoderTests
{
    [Fact]
    public void WavPcm16AndFloat32_EncodeAndDecodeRoundTrip()
    {
        float[] original = new float[256 * 2];
        for (int i = 0; i < 256; i++)
        {
            original[i * 2] = MathF.Sin(2f * MathF.PI * 440f * i / 48000f) * 0.8f;
            original[(i * 2) + 1] = MathF.Cos(2f * MathF.PI * 880f * i / 48000f) * 0.5f;
        }

        byte[] pcm16Bytes = WavEncoder.EncodePcm16(original, channels: 2, sampleRate: 48000);
        AudioDecodedData pcm16 = AudioDecoderRegistry.Decode(new MemoryStream(pcm16Bytes), "test.wav");
        pcm16.Channels.Should().Be(2);
        pcm16.SampleRate.Should().Be(48000);
        pcm16.FrameCount.Should().Be(256);
        for (int i = 0; i < original.Length; i++)
        {
            pcm16.Samples[i].Should().BeApproximately(original[i], 0.001f);
        }

        byte[] float32Bytes = WavEncoder.EncodeFloat32(original, channels: 2, sampleRate: 48000);
        AudioDecodedData float32 = AudioDecoderRegistry.Decode(new MemoryStream(float32Bytes), "test_f32.wav");
        float32.FrameCount.Should().Be(256);
        for (int i = 0; i < original.Length; i++)
        {
            float32.Samples[i].Should().BeApproximately(original[i], 1e-6f);
        }
    }

    [Theory]
    [InlineData(8, 0.02f)]
    [InlineData(24, 0.0005f)]
    [InlineData(32, 0.0001f)]
    public void WavPcmBitDepths_WithOddSizedMetadataChunk_DecodeAccurately(int bitsPerSample, float tolerance)
    {
        float[] expected = [0f, 0.5f, -0.5f, 0.75f, -0.75f, 0.25f];
        byte[] wav = BuildCustomWav(formatTag: 1, channels: 1, sampleRate: 22050, (ushort)bitsPerSample, expected, includeOddJunkChunk: true);

        AudioDecodedData decoded = AudioDecoderRegistry.Decode(new MemoryStream(wav), "custom.wav");
        decoded.Channels.Should().Be(1);
        decoded.SampleRate.Should().Be(22050);
        decoded.FrameCount.Should().Be(expected.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            decoded.Samples[i].Should().BeApproximately(expected[i], tolerance);
        }
    }

    [Fact]
    public void WavFloat64_AndWaveFormatExtensible_DecodeAccurately()
    {
        float[] expected = [0.25f, -0.5f, 0.75f, -0.125f];
        byte[] f64 = BuildCustomWav(formatTag: 3, channels: 2, sampleRate: 44100, bitsPerSample: 64, expected, includeOddJunkChunk: false);
        AudioDecodedData dec64 = AudioDecoderRegistry.Decode(new MemoryStream(f64), "f64.wav");
        dec64.Channels.Should().Be(2);
        dec64.FrameCount.Should().Be(2);
        for (int i = 0; i < expected.Length; i++)
        {
            dec64.Samples[i].Should().BeApproximately(expected[i], 1e-5f);
        }

        byte[] ext = BuildWaveFormatExtensiblePcm16(expected, channels: 2, sampleRate: 48000);
        AudioDecodedData decExt = AudioDecoderRegistry.Decode(new MemoryStream(ext), "ext.wav");
        decExt.Channels.Should().Be(2);
        decExt.SampleRate.Should().Be(48000);
        for (int i = 0; i < expected.Length; i++)
        {
            decExt.Samples[i].Should().BeApproximately(expected[i], 0.001f);
        }
    }

    [Fact]
    public void WavALawAndMuLaw_DecodeSilenceAndPolarity()
    {
        // Standard G.711: u-law 0xFF is ~0, A-law 0xD5 is ~0.
        AudioDecoderRegistry.Decode(new MemoryStream(BuildRawTagWav(0x0007, 1, 8000, [0xFF, 0x80, 0x00])), "u.wav")
            .Samples[0].Should().BeApproximately(0f, 0.01f);
        AudioDecoderRegistry.Decode(new MemoryStream(BuildRawTagWav(0x0006, 1, 8000, [0xD5, 0x80, 0x00])), "a.wav")
            .Samples[0].Should().BeApproximately(0f, 0.01f);

        float muPos = WavAudioDecoder.DecodeMuLaw(0x80);
        float muNeg = WavAudioDecoder.DecodeMuLaw(0x00);
        muPos.Should().BeGreaterThan(0.9f);
        muNeg.Should().BeLessThan(-0.9f);
    }

    [Fact]
    public void WavImaAdpcm_MonoBlockDecodesPredictorAndNibbles()
    {
        // Mono IMA ADPCM block: 4-byte header (predictor=1000, stepIndex=0, reserved=0) + 4 bytes (8 zero nibbles).
        byte[] block = new byte[8];
        BinaryPrimitives.WriteInt16LittleEndian(block.AsSpan(0, 2), 1000);
        block[2] = 0;
        block[3] = 0;

        using MemoryStream ms = new();
        using BinaryWriter w = new(ms, Encoding.ASCII, leaveOpen: true);
        w.Write("RIFF"u8);
        w.Write(4 + 28 + 16);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(20);
        w.Write((ushort)0x0011); // IMA ADPCM
        w.Write((ushort)1);      // mono
        w.Write(16000);          // rate
        w.Write(8000);           // avg bytes/s
        w.Write((ushort)8);      // blockAlign
        w.Write((ushort)4);      // bitsPerSample
        w.Write((ushort)2);      // cbSize
        w.Write((ushort)9);      // samplesPerBlock = 1 + 8
        w.Write("data"u8);
        w.Write(block.Length);
        w.Write(block);
        w.Flush();

        AudioDecodedData decoded = AudioDecoderRegistry.Decode(new MemoryStream(ms.ToArray()), "ima.wav");
        decoded.Channels.Should().Be(1);
        decoded.SampleRate.Should().Be(16000);
        decoded.FrameCount.Should().Be(9);
        decoded.Samples[0].Should().BeApproximately(1000f / 32768f, 1e-4f);
    }

    [Fact]
    public void Rf64Wav_DecodesUsingDs64DataSize()
    {
        float[] samples = [0.2f, -0.4f, 0.6f, -0.8f];
        byte[] pcm = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2, 2), (short)MathF.Round(samples[i] * 32767f));
        }

        using MemoryStream ms = new();
        using BinaryWriter w = new(ms, Encoding.ASCII, leaveOpen: true);
        w.Write("RF64"u8);
        w.Write(uint.MaxValue);
        w.Write("WAVE"u8);

        // ds64 chunk (28 bytes)
        w.Write("ds64"u8);
        w.Write(28);
        w.Write((long)(4 + 36 + 24 + 8 + pcm.Length)); // riffSize
        w.Write((long)pcm.Length);                      // dataSize
        w.Write((long)samples.Length);                  // sampleCount
        w.Write(0);                                     // tableLength

        w.Write("fmt "u8);
        w.Write(16);
        w.Write((ushort)1);
        w.Write((ushort)1);
        w.Write(48000);
        w.Write(96000);
        w.Write((ushort)2);
        w.Write((ushort)16);

        w.Write("data"u8);
        w.Write(uint.MaxValue);
        w.Write(pcm);
        w.Flush();

        AudioDecodedData decoded = AudioDecoderRegistry.Decode(new MemoryStream(ms.ToArray()), "big.wav");
        decoded.FrameCount.Should().Be(4);
        decoded.Samples[2].Should().BeApproximately(0.6f, 0.001f);
    }

    [Fact]
    public void AiffPcm16BigEndian_DecodesAccurately()
    {
        float[] expected = [0.5f, -0.5f, 0.25f, -0.75f];
        byte[] aiff = BuildAiffPcm16(expected, channels: 2, sampleRate: 44100);

        AudioDecodedData decoded = AudioDecoderRegistry.Decode(new MemoryStream(aiff), "drum.aiff");
        decoded.Channels.Should().Be(2);
        decoded.SampleRate.Should().Be(44100);
        decoded.FrameCount.Should().Be(2);
        for (int i = 0; i < expected.Length; i++)
        {
            decoded.Samples[i].Should().BeApproximately(expected[i], 0.001f);
        }
    }

    [Fact]
    public void WavSampleStream_AndStreamingAudioLoader_SupportRandomSeeking()
    {
        float[] original = new float[512];
        for (int i = 0; i < original.Length; i++)
        {
            original[i] = (i - 256) / 300f;
        }

        string tempPath = Path.Combine(Path.GetTempPath(), $"overcore_stream_{Guid.NewGuid():N}.wav");
        try
        {
            File.WriteAllBytes(tempPath, WavEncoder.EncodeFloat32(original, channels: 1, sampleRate: 24000));
            using AudioClip? clip = AudioLoader.LoadFromFile(tempPath, AudioClipLoadType.Streaming);
            clip.Should().NotBeNull();
            clip!.LoadType.Should().Be(AudioClipLoadType.Streaming);
            clip.Samples.Should().Be(512);
            clip.Frequency.Should().Be(24000);

            float[] slice = new float[16];
            clip.GetData(slice, offsetSamples: 100).Should().BeTrue();
            for (int i = 0; i < slice.Length; i++)
            {
                slice[i].Should().BeApproximately(original[100 + i], 1e-6f);
            }
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void AudioDecoderRegistry_SupportsCustomDecoderAndGivesHelpfulUnsupportedError()
    {
        Action unsupported = () => AudioDecoderRegistry.Decode(new MemoryStream([0x4F, 0x67, 0x67, 0x53]), "music.ogg");
        unsupported.Should().Throw<NotSupportedException>().WithMessage("*AudioDecoderRegistry.Register*");

        FakeCustomDecoder custom = new();
        AudioDecoderRegistry.Register(custom);
        try
        {
            AudioDecodedData decoded = AudioDecoderRegistry.Decode(new MemoryStream([1, 2, 3, 4]), "track.fake");
            decoded.SampleRate.Should().Be(12345);
            decoded.Samples.Should().Equal([0.5f, -0.5f]);
        }
        finally
        {
            AudioDecoderRegistry.Unregister(custom).Should().BeTrue();
        }
    }

    [Fact]
    public void AudioClip_ProceduralCreateSetGetData_AndLegacyCtor()
    {
        using AudioClip tone = AudioClip.CreateTone("Beep", 440f, 0.1f, sampleRate: 10000, amplitude: 0.5f);
        tone.Samples.Should().Be(1000);
        tone.Channels.Should().Be(1);
        tone.Length.Should().BeApproximately(0.1f, 1e-4f);

        float[] overwrite = [0.1f, 0.2f, 0.3f, 0.4f];
        tone.SetData(overwrite, 10).Should().BeTrue();
        float[] readBack = new float[4];
        tone.GetData(readBack, 10).Should().BeTrue();
        readBack.Should().Equal(overwrite);

        using AudioClip legacy = new(alBufferHandle: 42);
        legacy.AlBufferHandle.Should().Be(42);
        legacy.HasSampleData.Should().BeFalse();
    }

    private sealed class FakeCustomDecoder : IAudioFormatDecoder
    {
        public string Name => "Fake";
        public bool CanDecode(string pathHint, ReadOnlySpan<byte> header) =>
            pathHint.EndsWith(".fake", StringComparison.OrdinalIgnoreCase);

        public AudioDecodedData Decode(Stream stream, string pathHint) =>
            new([0.5f, -0.5f], Channels: 1, SampleRate: 12345, FormatDescription: "Fake");
    }

    private static byte[] BuildCustomWav(
        ushort formatTag,
        ushort channels,
        int sampleRate,
        ushort bitsPerSample,
        float[] samples,
        bool includeOddJunkChunk)
    {
        int bytesPerSample = bitsPerSample / 8;
        byte[] data = new byte[samples.Length * bytesPerSample];
        for (int i = 0; i < samples.Length; i++)
        {
            float s = Math.Clamp(samples[i], -1f, 1f);
            int o = i * bytesPerSample;
            if (formatTag == 1 && bitsPerSample == 8)
            {
                data[o] = (byte)Math.Clamp((int)MathF.Round((s * 127f) + 128f), 0, 255);
            }
            else if (formatTag == 1 && bitsPerSample == 24)
            {
                int v = (int)MathF.Round(s * 8388607f);
                data[o] = (byte)(v & 0xFF);
                data[o + 1] = (byte)((v >> 8) & 0xFF);
                data[o + 2] = (byte)((v >> 16) & 0xFF);
            }
            else if (formatTag == 1 && bitsPerSample == 32)
            {
                BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(o, 4), (int)Math.Round(s * int.MaxValue));
            }
            else if (formatTag == 3 && bitsPerSample == 64)
            {
                BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(o, 8), s);
            }
        }

        using MemoryStream ms = new();
        using BinaryWriter w = new(ms, Encoding.ASCII, leaveOpen: true);
        int junkTotal = includeOddJunkChunk ? (8 + 5 + 1) : 0;
        w.Write("RIFF"u8);
        w.Write(4 + junkTotal + 24 + 8 + data.Length);
        w.Write("WAVE"u8);

        if (includeOddJunkChunk)
        {
            w.Write("JUNK"u8);
            w.Write(5);
            w.Write(new byte[] { 1, 2, 3, 4, 5, 0 }); // 5 bytes + 1 pad byte
        }

        ushort blockAlign = (ushort)(channels * bytesPerSample);
        w.Write("fmt "u8);
        w.Write(16);
        w.Write(formatTag);
        w.Write(channels);
        w.Write(sampleRate);
        w.Write(sampleRate * blockAlign);
        w.Write(blockAlign);
        w.Write(bitsPerSample);
        w.Write("data"u8);
        w.Write(data.Length);
        w.Write(data);
        w.Flush();
        return ms.ToArray();
    }

    private static byte[] BuildWaveFormatExtensiblePcm16(float[] samples, ushort channels, int sampleRate)
    {
        byte[] data = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i * 2, 2), (short)MathF.Round(samples[i] * 32767f));
        }

        using MemoryStream ms = new();
        using BinaryWriter w = new(ms, Encoding.ASCII, leaveOpen: true);
        w.Write("RIFF"u8);
        w.Write(4 + 48 + 8 + data.Length);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(40);
        w.Write((ushort)0xFFFE);
        w.Write(channels);
        w.Write(sampleRate);
        w.Write(sampleRate * channels * 2);
        w.Write((ushort)(channels * 2));
        w.Write((ushort)16);
        w.Write((ushort)22); // cbSize
        w.Write((ushort)16); // wValidBitsPerSample
        w.Write(3u);         // dwChannelMask (FL | FR)
        w.Write((ushort)1);  // subformat = PCM
        w.Write(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x10, 0x00, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71 });
        w.Write("data"u8);
        w.Write(data.Length);
        w.Write(data);
        w.Flush();
        return ms.ToArray();
    }

    private static byte[] BuildRawTagWav(ushort formatTag, ushort channels, int sampleRate, byte[] payload)
    {
        using MemoryStream ms = new();
        using BinaryWriter w = new(ms, Encoding.ASCII, leaveOpen: true);
        w.Write("RIFF"u8);
        w.Write(4 + 24 + 8 + payload.Length);
        w.Write("WAVE"u8);
        w.Write("fmt "u8);
        w.Write(16);
        w.Write(formatTag);
        w.Write(channels);
        w.Write(sampleRate);
        w.Write(sampleRate * channels);
        w.Write(channels);
        w.Write((ushort)8);
        w.Write("data"u8);
        w.Write(payload.Length);
        w.Write(payload);
        w.Flush();
        return ms.ToArray();
    }

    private static byte[] BuildAiffPcm16(float[] samples, short channels, int sampleRate)
    {
        int frames = samples.Length / channels;
        byte[] soundBytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            BinaryPrimitives.WriteInt16BigEndian(soundBytes.AsSpan(i * 2, 2), (short)MathF.Round(samples[i] * 32767f));
        }

        // IEEE-754 80-bit extended representation of 44100.0 = 0x400E, 0xAC44000000000000.
        byte[] rate44100 = [0x40, 0x0E, 0xAC, 0x44, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        if (sampleRate != 44100) throw new ArgumentException("Helper encodes 44100 Hz.");

        int commSize = 18;
        int ssndSize = 8 + soundBytes.Length;
        byte[] result = new byte[12 + (8 + commSize) + (8 + ssndSize)];
        Span<byte> s = result;
        "FORM"u8.CopyTo(s[0..4]);
        BinaryPrimitives.WriteInt32BigEndian(s[4..8], result.Length - 8);
        "AIFF"u8.CopyTo(s[8..12]);

        "COMM"u8.CopyTo(s[12..16]);
        BinaryPrimitives.WriteInt32BigEndian(s[16..20], commSize);
        BinaryPrimitives.WriteInt16BigEndian(s[20..22], channels);
        BinaryPrimitives.WriteInt32BigEndian(s[22..26], frames);
        BinaryPrimitives.WriteInt16BigEndian(s[26..28], 16);
        rate44100.CopyTo(s[28..38]);

        "SSND"u8.CopyTo(s[38..42]);
        BinaryPrimitives.WriteInt32BigEndian(s[42..46], ssndSize);
        BinaryPrimitives.WriteInt32BigEndian(s[46..50], 0); // offset
        BinaryPrimitives.WriteInt32BigEndian(s[50..54], 0); // blockSize
        soundBytes.CopyTo(s[54..]);
        return result;
    }
}
