using ImGuiNET;
using Overcore.Audio;
using System.Numerics;

namespace OvercoreEditor.UI;

/// <summary>Dockable, detached .mixer authoring window. Runtime instances are never modified from the UI thread.</summary>
internal sealed class AudioMixerPanel
{
    private static readonly string[] EffectTypes = ["LowPass", "HighPass", "BandPass", "Notch", "LowShelf", "HighShelf", "PeakingEq", "ParametricEq", "Compressor", "Limiter", "Distortion", "Delay", "Chorus", "Reverb"];
    private AudioMixerDocument? _document;
    private AudioMixerGroup? _selected;
    private bool _open;
    private string _status = "";
    private string _groupName = "New Group";
    private string _snapshotName = "New Snapshot";
    private int _effectType;

    public void Show() => _open = true;
    public void Open(string path)
    {
        _open = true;
        if (_document is not null && _document.IsDirty)
        {
            _status = "Save or reload the current draft before opening another mixer.";
            return;
        }
        Try(() => SetDocument(AudioMixerDocument.Open(path)));
    }

    public void Create(string path)
    {
        _open = true;
        if (_document is not null && _document.IsDirty)
        {
            _status = "Save or reload the current draft before creating another mixer.";
            return;
        }
        Try(() => SetDocument(AudioMixerDocument.Create(path)));
    }

    private void SetDocument(AudioMixerDocument document)
    {
        _document = document;
        _selected = document.Mixer.MasterGroup;
        _status = "";
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception e) { _status = e.Message; }
    }

    public void Draw()
    {
        if (!_open) return;
        ImGui.SetNextWindowSize(new Vector2(950, 650), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Audio Mixer", ref _open))
        {
            if (_document is null)
                ImGui.TextWrapped("Create an Audio Mixer in the Content Browser, or double-click a .mixer file.");
            else
                DrawDocument(_document);
            if (_status.Length > 0) ImGui.TextWrapped(_status);
        }
        ImGui.End();
    }

    private void DrawDocument(AudioMixerDocument document)
    {
        AudioMixer mixer = document.Mixer;
        ImGui.TextWrapped(document.Path + (document.IsDirty ? " *" : ""));
        ImGui.TextDisabled("Detached asset draft: save separately from scene Undo; reload the scene to apply to playback.");
        if (ImGui.Button("Save Mixer")) Try(() => { document.Save(); _status = "Saved."; });
        ImGui.SameLine();
        if (ImGui.Button("Reload / Discard Draft")) Try(() => { document.Reload(); _selected = document.Mixer.MasterGroup; _status = "Reloaded."; });
        ImGui.Separator();

        // Mix strips are deliberately detached from live DSP: no unsafe cross-thread reads or writes.
        if (ImGui.BeginChild("Mixer strips", new Vector2(0, 220), true, ImGuiWindowFlags.HorizontalScrollbar))
        {
            foreach (AudioMixerGroup group in mixer.Groups.ToArray())
            {
                ImGui.PushID(group.Path);
                ImGui.BeginGroup();
                if (ImGui.Selectable(group.Name, ReferenceEquals(group, _selected), ImGuiSelectableFlags.None, new Vector2(115, 0))) _selected = group;
                float volume = group.VolumeDb;
                if (ImGui.VSliderFloat("##volume", new Vector2(28, 120), ref volume, -80f, 20f, "")) group.VolumeDb = volume;
                ImGui.SameLine();
                ImGui.BeginGroup();
                ImGui.Text($"{group.VolumeDb:0.0} dB");
                bool mute = group.Mute;
                if (ImGui.Checkbox("Mute", ref mute)) group.Mute = mute;
                bool solo = group.Solo;
                if (ImGui.Checkbox("Solo", ref solo)) group.Solo = solo;
                ImGui.EndGroup();
                ImGui.EndGroup();
                ImGui.PopID();
                ImGui.SameLine();
            }
        }
        ImGui.EndChild();
        AudioMixerGroup selected = _selected ?? mixer.MasterGroup;
        ImGui.TextUnformatted($"Selected: {selected.Path}");
        float pitch = selected.Pitch;
        if (ImGui.DragFloat("Pitch", ref pitch, 0.01f, 0.01f, 3f)) selected.Pitch = pitch;
        bool bypass = selected.BypassEffects;
        if (ImGui.Checkbox("Bypass all effects", ref bypass)) selected.BypassEffects = bypass;
        ImGui.InputText("Child name", ref _groupName, 128);
        ImGui.SameLine();
        if (ImGui.Button("Add Child")) Try(() => { _selected = mixer.CreateGroup(_groupName, selected); _status = ""; });
        if (!selected.IsMaster)
        {
            ImGui.SameLine();
            if (ImGui.Button("Remove Group and Children")) Try(() => { _selected = selected.Parent; mixer.RemoveGroup(selected); _status = "Group removed; snapshot data for removed paths is not automatically pruned."; });
        }
        DrawEffects(selected);
        DrawRouting(mixer, selected);
        DrawSnapshots(mixer);
    }

    private void DrawEffects(AudioMixerGroup group)
    {
        if (!ImGui.CollapsingHeader("Effects")) return;
        ImGui.Combo("Effect type", ref _effectType, EffectTypes, EffectTypes.Length);
        ImGui.SameLine();
        if (ImGui.Button("Add Effect")) Try(() => group.Effects.Add(AudioDspEffectFactory.Create(EffectTypes[_effectType]) ?? throw new InvalidOperationException("Effect type unavailable.")));
        for (int i = 0; i < group.Effects.Count; i++)
        {
            IAudioDspEffect effect = group.Effects[i];
            ImGui.PushID(i);
            bool expanded = ImGui.TreeNode($"{effect.Name} ({effect.TypeName})");
            ImGui.SameLine();
            bool effectBypass = effect.Bypass;
            if (ImGui.Checkbox("Bypass", ref effectBypass)) effect.Bypass = effectBypass;
            ImGui.SameLine();
            if (ImGui.Button("Remove")) { group.Effects.RemoveAt(i); if (expanded) ImGui.TreePop(); ImGui.PopID(); break; }
            if (expanded)
            {
                foreach (var parameter in effect.GetParameters().ToArray())
                {
                    float value = parameter.Value;
                    if (ImGui.DragFloat(parameter.Key, ref value, Math.Max(Math.Abs(value) * 0.01f, 0.01f))) effect.TrySetParameter(parameter.Key, value);
                }
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
    }

    private void DrawRouting(AudioMixer mixer, AudioMixerGroup group)
    {
        if (!ImGui.CollapsingHeader("Sends & Sidechain")) return;
        AudioMixerSend[] sends = group.Sends.ToArray();
        for (int i = 0; i < sends.Length; i++)
        {
            AudioMixerSend send = sends[i];
            ImGui.PushID(i);
            ImGui.TextUnformatted(send.TargetGroupPath);
            float level = send.LevelDb;
            if (ImGui.SliderFloat("Send dB", ref level, -80f, 20f)) send.LevelDb = level;
            bool pre = send.PreFader;
            if (ImGui.Checkbox("Pre-fader", ref pre)) send.PreFader = pre;
            ImGui.SameLine();
            if (ImGui.Button("Remove send")) mixer.RemoveSend(group, send);
            ImGui.PopID();
        }
        if (ImGui.BeginCombo("Add send to", "Select group"))
        {
            foreach (AudioMixerGroup target in mixer.Groups)
                if (ImGui.Selectable(target.Path)) Try(() => { mixer.AddSend(group, target); _status = ""; });
            ImGui.EndCombo();
        }
        if (ImGui.BeginCombo("Duck source", string.IsNullOrEmpty(group.DuckSourceGroupPath) ? "None" : group.DuckSourceGroupPath))
        {
            if (ImGui.Selectable("None")) mixer.SetDuckSource(group, null);
            foreach (AudioMixerGroup target in mixer.Groups)
                if (ImGui.Selectable(target.Path)) Try(() => { mixer.SetDuckSource(group, target); _status = ""; });
            ImGui.EndCombo();
        }
        ImGui.TextDisabled("Add a sidechain-enabled compressor to use the duck source.");
    }

    private void DrawSnapshots(AudioMixer mixer)
    {
        if (!ImGui.CollapsingHeader("Snapshots")) return;
        ImGui.InputText("Snapshot name", ref _snapshotName, 128);
        ImGui.SameLine();
        if (ImGui.Button("Capture New")) Try(() => { mixer.CreateSnapshot(_snapshotName); _status = ""; });
        foreach (AudioMixerSnapshot snapshot in mixer.Snapshots)
        {
            ImGui.PushID(snapshot.Name);
            ImGui.TextUnformatted(snapshot.Name);
            ImGui.SameLine();
            if (ImGui.Button("Recall")) Try(() => { snapshot.TransitionTo(0f); _status = "Recalled snapshot into the draft."; });
            ImGui.SameLine();
            if (ImGui.Button("Recapture")) { snapshot.CaptureFromCurrent(); _status = "Snapshot updated in draft."; }
            ImGui.PopID();
        }
    }
}
