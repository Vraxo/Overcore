using Overcore.Core;

namespace OvercoreEditorSession.Host;

/// <summary>Captures live audio engine diagnostics on its owning engine thread and returns formatted text to a host/webview.</summary>
public sealed class AudioDiagnosticsCommand(Action<string> completed) : IEditorCommand
{
    public string Describe => "inspect audio";

    public string? Execute(EditorCommandContext context)
    {
        AudioSystem? system = AudioSystem.Active;
        completed(system is null
            ? "Audio Engine: inactive"
            : system.GetDiagnostics().FormatReport());
        return null;
    }
}
