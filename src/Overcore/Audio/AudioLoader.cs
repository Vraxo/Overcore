using Overcore.Audio;
using Overcore.Core.Logging;
using Overcore.Utils;

namespace Overcore.Core;

/// <summary>
/// Loads <see cref="AudioClip"/> assets via <see cref="ProjectFiles"/> and <see cref="AudioDecoderRegistry"/>.
/// Does not require an active OpenAL context, so loading succeeds cleanly in headless builds and tests.
/// </summary>
public static class AudioLoader
{
    /// <summary>Loads an audio clip from a project-relative or absolute path (or from <c>Assets.pak</c>).</summary>
    public static AudioClip? LoadFromFile(string path, AudioClipLoadType loadType = AudioClipLoadType.DecompressOnLoad)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string clipName = Path.GetFileNameWithoutExtension(path);

        try
        {
            if (loadType == AudioClipLoadType.Streaming)
            {
                Stream? probeStream = ProjectFiles.Open(path);
                if (probeStream is null)
                {
                    return null;
                }

                IAudioSampleStream? sampleStream = AudioDecoderRegistry.TryOpenStream(probeStream, path);
                if (sampleStream is not null)
                {
                    int channels = sampleStream.Channels;
                    int sampleRate = sampleStream.SampleRate;
                    int totalFrames = checked((int)Math.Min(int.MaxValue, sampleStream.TotalFrames));
                    sampleStream.Dispose();

                    Logger.Info($"[AudioLoader] Opened streaming clip '{Path.GetFileName(path)}' ({channels}ch @ {sampleRate} Hz, {totalFrames} frames).");
                    return AudioClip.CreateStreaming(
                        clipName,
                        totalFrames,
                        channels,
                        sampleRate,
                        () =>
                        {
                            Stream reopened = ProjectFiles.Open(path)
                                ?? throw new FileNotFoundException($"Could not reopen audio stream '{path}'.", path);
                            return AudioDecoderRegistry.TryOpenStream(reopened, path)
                                ?? throw new NotSupportedException($"Audio asset '{path}' is no longer streamable.");
                        },
                        sourcePath: path,
                        formatDescription: $"Streaming {Path.GetExtension(path).TrimStart('.').ToUpperInvariant()}");
                }

                // Codec does not support streaming; decode from the already-opened stream.
                using (probeStream)
                {
                    probeStream.Position = 0;
                    return LoadFromStream(probeStream, clipName, path);
                }
            }

            using Stream? stream = ProjectFiles.Open(path);
            if (stream is null)
            {
                return null;
            }

            return LoadFromStream(stream, clipName, path);
        }
        catch (Exception ex)
        {
            Logger.Error($"[AudioLoader] Error loading '{path}': {ex.Message}");
            return null;
        }
    }

    /// <summary>Decodes an audio clip directly from an arbitrary stream.</summary>
    public static AudioClip? LoadFromStream(Stream stream, string name, string pathHint = "")
    {
        ArgumentNullException.ThrowIfNull(stream);

        try
        {
            AudioDecodedData decoded = AudioDecoderRegistry.Decode(stream, pathHint);
            Logger.Info($"[AudioLoader] Loaded '{(string.IsNullOrEmpty(name) ? Path.GetFileName(pathHint) : name)}' ({decoded.FormatDescription} @ {decoded.SampleRate} Hz).");
            return AudioClip.Create(
                name,
                decoded.FrameCount,
                decoded.Channels,
                decoded.SampleRate,
                decoded.Samples,
                sourcePath: pathHint,
                formatDescription: decoded.FormatDescription);
        }
        catch (Exception ex)
        {
            Logger.Error($"[AudioLoader] Error decoding '{(string.IsNullOrEmpty(pathHint) ? name : pathHint)}': {ex.Message}");
            return null;
        }
    }

    /// <summary>Decodes an audio clip from an in-memory encoded file buffer (WAV, AIFF, or registered codec).</summary>
    public static AudioClip? LoadFromBytes(byte[] bytes, string name, string pathHint = "")
    {
        ArgumentNullException.ThrowIfNull(bytes);
        using MemoryStream ms = new(bytes, writable: false);
        return LoadFromStream(ms, name, pathHint);
    }
}
