# Audio Engine & `AudioMixer` Stack

Overcore ships a pure-C#, backend-neutral, deterministic stereo float32 DSP audio engine paired with a thin OpenAL streaming ring-buffer sink (`OpenAlAudioOutputSink`) and a headless offline sink (`NullAudioOutputSink`). Zero third-party audio NuGet dependencies are required.

## Architecture

| Layer | Key Types | Namespace |
| :--- | :--- | :--- |
| Math & curves | `AudioMath`, `AudioCurve`, `AudioCurveKey`, `AudioRolloffMode`, `AudioSourceCurveType`, `AudioClipLoadType` | `Overcore.Audio` |
| Decoders & encoding | `AudioDecoderRegistry`, `IAudioFormatDecoder`, `IAudioSampleStream`, `WavAudioDecoder`, `AiffAudioDecoder`, `WavEncoder` | `Overcore.Audio` |
| Assets & loading | `AudioClip`, `AudioLoader` | `Overcore.Core` |
| Spatializer | `AudioSpatializer`, `AudioListenerState`, `AudioSourceSpatialInput`, `AudioSpatialResult` | `Overcore.Audio` |
| Occlusion | `IAudioOcclusionProvider`, `PhysicsAudioOcclusionProvider`, `NullAudioOcclusionProvider` | `Overcore.Audio` |
| DSP effects | `IAudioDspEffect`, `AudioDspEffectFactory`, `BiquadFilterEffect`, `ParametricEqEffect`, `CompressorEffect`, `LimiterEffect`, `DistortionEffect`, `DelayEffect`, `ChorusEffect`, `ReverbEffect` | `Overcore.Audio` |
| Reverb presets | `AudioReverbPreset`, `AudioReverbSettings` | `Overcore.Audio` |
| Mixer graph & assets | `AudioMixer`, `AudioMixerGroup`, `AudioMixerSnapshot`, `AudioMixerSend`, `AudioMixerExposedParameter`, `AudioMixerMeter`, `AudioMixerAsset` | `Overcore.Audio` |
| Random containers | `AudioRandomContainer`, `AudioRandomEntry`, `AudioRandomPick`, `AudioRandomSelectionMode`, `AudioRandomTriggerMode` | `Overcore.Audio` |
| Engine, sinks & settings | `AudioSystem`, `IAudioOutputSink`, `OpenAlAudioOutputSink`, `NullAudioOutputSink`, `AudioSettings`, `AudioConfiguration`, `AudioDiagnosticsSnapshot` | `Overcore.Core` / `Overcore.Audio` |
| Scene components | `AudioSource`, `AudioListener`, `AudioReverbZone` | `Overcore.Components` |

## Supported Formats & Extensibility

`AudioLoader.LoadFromFile(path, loadType)` loads assets through `ProjectFiles` (`Assets/` or `Assets.pak`) without requiring an active OpenAL context:

- **WAV / RF64** (`.wav`): 8/16/24/32-bit PCM, 32/64-bit IEEE float, ITU-T G.711 A-law and µ-law, 4-bit IMA ADPCM, `WAVE_FORMAT_EXTENSIBLE`, RF64 `ds64` chunk sizes, and arbitrary metadata chunks with proper odd-byte padding. Supports seekable streaming (`AudioClipLoadType.Streaming`) for fixed-frame formats (falling back automatically to full decode for IMA ADPCM).
- **AIFF / AIFF-C** (`.aif`, `.aiff`, `.aifc`): big-endian 8/16/24/32-bit PCM (`NONE`/`twos`), little-endian `sowt` PCM, and IEEE `fl32`/`fl64` with full 80-bit IEEE extended sample rate decoding.
- **Custom codecs**: register third-party decoders (e.g. Ogg Vorbis, MP3, FLAC, Opus) at startup via `AudioDecoderRegistry.Register(IAudioFormatDecoder)`.
- **Procedural & offline export**: `AudioClip.Create`, `AudioClip.CreateTone`, `GetData`/`SetData`, and `WavEncoder.EncodePcm16` / `EncodeFloat32`.

## Spatialization, Virtualization & Playback

- **`AudioSource`** supports 2D/3D `SpatialBlend`, `PanStereo`, stereo `Spread` (0° point source, 180° full stereo width, 360° surround wrap), `Logarithmic` / `Linear` / `Custom` distance rolloff curves (`SetCustomCurve` / `GetCustomCurve`), Doppler pitch shift (`DopplerLevel`, `AudioSystem.SpeedOfSound`), reverse playback (negative `Pitch` via script; inspector clamps to `[0.1, 3]`), `PlayOneShot` polyphony, `AudioSource.PlayClipAtPoint`, `Pause`/`UnPause`, `Time`/`TimeSamples` seeking, and sample-accurate `PlayDelayed` / `PlayScheduled` / `SetScheduledStartTime` / `SetScheduledEndTime`.
- **Note on default `SpatialBlend`**: defaults to `1.0` (3D) for backwards compatibility with existing Overcore scenes; set `SpatialBlend = 0f` for 2D music or UI sounds.
- **Voice virtualization**: `AudioSystem.MaxRealVoices` (default `32`) limits concurrently rendered DSP voices, while `AudioSystem.MaxVirtualVoices` (default `512`) tracks live playheads sorted by `(Priority ascending, EffectiveAudibility descending)`. Excess voices advance silently with zero decoding cost and smoothly fade in on promotion. Exceeding `MaxVirtualVoices` steals the lowest-importance voice and increments `StolenVoiceCount`.
- **Built-in physics occlusion**: enable `AudioSource.EnableOcclusion` to query `Physics.RaycastAll` against `OcclusionLayerMask` (ignoring the listener and source objects) with exponential smoothing (`OcclusionSmoothingSeconds`), attenuating volume toward `OcclusionVolumeFactor` and sweeping a per-voice low-pass biquad down toward `OcclusionLowPassHz`. Swap `AudioSystem.OcclusionProvider` to plug in custom propagation or deterministic test stubs.
- **`AudioListener`** is discovered on any active enabled `GameObject` (preferring `Scene.MainCamera` when multiple exist). Supports static `AudioListener.Volume`, `AudioListener.Pause` (bypassed by `AudioSource.IgnoreListenerPause`), per-listener insert `Effects`, and `AudioListener.GetOutputData(samples, channel)`.
- **`AudioReverbZone`** defines inner `MinDistance` and outer `MaxDistance` spheres across 20 built-in presets (`Generic`, `Cave`, `Hallway`, `ConcertHall`, `Arena`, `Forest`, `Underwater`, etc.) plus `User` custom parameters. Multiple overlapping zones blend by weight into a shared wet Freeverb-style stereo return bus (`ReverbEffect`).

## `AudioMixer` Routing, DSP & Snapshots

`AudioMixer` is a built-in `ScriptableObject` (`Create > Audio > Audio Mixer`) that can be stored either as a standalone `.mixer` YAML file (`AudioMixerAsset.Save` / `Load`, with `.meta` GUID sidecars) or as a `.asset` file via `ScriptableObjectSerializer`.

- **Buses & topology**: hierarchical groups under `MasterGroup`, pre/post-fader auxiliary `Sends`, `Mute`, DAW-style `Solo`-in-place (keeping soloed ancestors active), `BypassEffects`, cumulative `Pitch`, and automatic cycle rejection using Kahn's topological sort.
- **Sidechain ducking**: call `mixer.SetDuckSource(musicGroup, voiceGroup)` and attach a `CompressorEffect { UseSidechain = true }` to `musicGroup` (also pre-configured by `AudioMixer.CreateDefaultGameMixer()`).
- **Custom C# DSP**: implement `IAudioDspEffect` and optionally register it with `AudioDspEffectFactory.Register(typeName, factory)` for `.mixer` YAML round-tripping.
- **Snapshots & exposed parameters**: `AudioMixerSnapshot.TransitionTo(seconds)` and `mixer.TransitionToSnapshots(weightedSnapshots, timeToReach)` (a list of `(snapshot, weight)` tuples) interpolate volumes, pitches, sends, and effect parameters sample-accurately per DSP block. Script overrides via `mixer.SetFloat(name, value)` take precedence over active snapshot transitions until `mixer.ClearFloat(name)` restores the underlying baseline.
- **Live metering & diagnostics**: every `AudioMixerGroup.Meter` exposes post-fader peak/RMS (linear and dBFS), clipping state, and real/virtual voice counts. `AudioSystem.GetDiagnostics().FormatReport()` (and `AudioDiagnosticsCommand` in `OvercoreEditorSession`) produces a detached telemetry report.

## `AudioRandomContainer`

`AudioRandomContainer` is a built-in `ScriptableObject` (`Create > Audio > Audio Random Container`) providing `Random`, `ShuffleNoRepeat` (Fisher-Yates bag avoiding consecutive repeats across reshuffles), `Sequential`, and `WeightedRandom` clip selection, volume/pitch jitter, per-entry offsets, `CooldownSeconds`, `MaxActiveVoices`, deterministic `Seed` support, and `Automatic` ambient re-triggering on `AudioSource`.

## Headless & Offline Rendering

`new AudioSystem()` does not touch OpenAL or spawn threads until `Initialize()` is called. For deterministic automated tests or offline bounces, construct `new AudioSystem(new NullAudioOutputSink(), config)` and call `RenderOffline` / `RenderOfflineFrames` / `RenderOfflineSeconds`.

## Audio Mixer panel (ImGui editor)

In the native ImGui editor, right-click in the Content Browser and choose **Create Audio Mixer**, or double-click an existing `.mixer` file. **Window > Audio Mixer** reopens the dockable panel. Select strips to adjust volume, mute, solo, pitch and effect bypass; add or remove child groups, edit effect parameters, route sends and sidechains, and capture or recall snapshots. Removing a group also removes its descendants; snapshot entries for removed paths are not automatically pruned.

The panel edits a detached `.mixer` draft, not the live audio thread or `.asset` mixers. **Save Mixer** writes the asset separately from scene Undo; the panel detects external file changes and refuses to overwrite them. **Reload / Discard Draft** discards unsaved edits. Close and reopen the panel to retain the draft during the current project session. Reload the scene to apply saved changes to playback; the panel does not display live meters or edit a running mixer. Project changes can discard the current draft, so save it before switching projects.
