using Overcore.InputSystem;

namespace OvercoreEditorSession.Host;

/// <summary>Read input on its owning engine thread, then hand detached text back to a webview.</summary>
public sealed class InputDiagnosticsCommand(Action<string> completed) : IEditorCommand
{
    public string Describe => "inspect input";
    public string? Execute(EditorCommandContext context)
    {
        completed(InputDiagnostics.Capture(global::Overcore.InputSystem.InputSystem.Default));
        return null;
    }
}
