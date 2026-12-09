using AwesomeAssertions;
using Overcore.Audio;
using Overcore.Utils;
using OvercoreEditor.UI;
using Xunit;

namespace OvercoreEditor.Tests.Editor;

public class AudioMixerDocumentTests
{
    [Fact]
    public void CreateEditSaveReload_RoundTripsMixerAndMetadata()
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = System.IO.Path.Combine(dir, "Game.mixer");
            AudioMixerDocument doc = AudioMixerDocument.Create(path);
            doc.IsDirty.Should().BeFalse();
            AssetMeta.TryGet(path, out string guid).Should().BeTrue();
            AudioMixerGroup bus = doc.Mixer.CreateGroup("Notifications");
            bus.VolumeDb = -12;
            bus.AddEffect(new DelayEffect { WetMix = 0.5f });
            doc.Mixer.CreateSnapshot("UI mix");
            doc.IsDirty.Should().BeTrue();
            doc.Save();
            doc.IsDirty.Should().BeFalse();
            AssetMeta.TryGet(path, out string after).Should().BeTrue();
            after.Should().Be(guid);
            AudioMixerDocument reopened = AudioMixerDocument.Open(path);
            reopened.Mixer.FindGroup("Master/Notifications")!.VolumeDb.Should().Be(-12);
            reopened.Mixer.FindGroup("Master/Notifications")!.Effects.Should().ContainSingle();
            reopened.Mixer.FindSnapshot("UI mix").Should().NotBeNull();
            reopened.Mixer.FindGroup("Master/Notifications")!.VolumeDb = -2;
            reopened.Reload();
            reopened.IsDirty.Should().BeFalse();
            reopened.Mixer.FindGroup("Master/Notifications")!.VolumeDb.Should().Be(-12);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Save_RejectsExternalChangeAndKeepsDraft()
    {
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = System.IO.Path.Combine(dir, "Game.mixer");
            AudioMixerDocument doc = AudioMixerDocument.Create(path);
            doc.Mixer.MasterGroup.VolumeDb = -10;
            string external = File.ReadAllText(path) + "\n# external change\n";
            File.WriteAllText(path, external);
            Action save = () => doc.Save();
            save.Should().Throw<IOException>();
            File.ReadAllText(path).Should().Be(external);
            doc.IsDirty.Should().BeTrue();
            doc.Mixer.MasterGroup.VolumeDb.Should().Be(-10);
            doc.Reload();
            doc.IsDirty.Should().BeFalse();
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Create_DoesNotOverwriteExistingFile()
    {
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".mixer");
        try
        {
            File.WriteAllText(path, "keep");
            Action create = () => AudioMixerDocument.Create(path);
            create.Should().Throw<IOException>();
            File.ReadAllText(path).Should().Be("keep");
        }
        finally { File.Delete(path); }
    }
}
