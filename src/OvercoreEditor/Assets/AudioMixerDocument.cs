using Overcore.Audio;
using Overcore.Utils;

namespace OvercoreEditor.UI;

/// <summary>A detached mixer editing session; saves are independent of scene undo and runtime mixer instances.</summary>
public sealed class AudioMixerDocument
{
    private string _diskText;
    private string _baseline;

    private AudioMixerDocument(string path, string diskText, AudioMixer mixer)
    {
        Path = path;
        _diskText = diskText;
        Mixer = mixer;
        _baseline = AudioMixerAsset.SerializeToYaml(mixer);
    }

    public string Path { get; }
    public AudioMixer Mixer { get; private set; }
    public bool IsDirty => AudioMixerAsset.SerializeToYaml(Mixer) != _baseline;

    public static AudioMixerDocument Open(string path)
    {
        if (!path.EndsWith(AudioMixerAsset.Extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The mixer panel edits .mixer files only.", nameof(path));
        string fullPath = System.IO.Path.GetFullPath(path);
        string text = File.ReadAllText(fullPath);
        AudioMixer mixer = AudioMixerAsset.LoadFromYaml(text, System.IO.Path.GetFileNameWithoutExtension(fullPath));
        return new AudioMixerDocument(fullPath, text, mixer);
    }

    public static AudioMixerDocument Create(string path)
    {
        string fullPath = System.IO.Path.GetFullPath(path);
        if (!fullPath.EndsWith(AudioMixerAsset.Extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a .mixer file.", nameof(path));
        AudioMixer mixer = AudioMixer.CreateDefaultGameMixer(System.IO.Path.GetFileNameWithoutExtension(fullPath));
        string text = AudioMixerAsset.SerializeToYaml(mixer);
        using (var stream = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(stream)) writer.Write(text);
        AssetMeta.GetOrCreate(fullPath);
        return new AudioMixerDocument(fullPath, text, mixer);
    }

    public void Reload()
    {
        string text = File.ReadAllText(Path);
        AudioMixer mixer = AudioMixerAsset.LoadFromYaml(text, System.IO.Path.GetFileNameWithoutExtension(Path));
        Mixer = mixer;
        _diskText = text;
        _baseline = AudioMixerAsset.SerializeToYaml(mixer);
    }

    public void Save()
    {
        if (!File.Exists(Path) || File.ReadAllText(Path) != _diskText)
            throw new IOException("The mixer file changed or was removed on disk. Reload to discard your draft, or restore the file before saving.");
        string text = AudioMixerAsset.SerializeToYaml(Mixer);
        string temp = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!, $".{System.IO.Path.GetFileName(Path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, text);
            File.Move(temp, Path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        AssetMeta.GetOrCreate(Path);
        _diskText = text;
        _baseline = text;
        AudioMixerAsset.ClearCache();
    }
}
