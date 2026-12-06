#!/usr/bin/env python3
"""Optional isolated input/UI/protocol checks. See README.md for the deliberately limited coverage."""
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[2]
CACHE = ROOT / ".cache/input-validation"
PACKAGE = CACHE / "package"
if not (CACHE / "harness.runtimeconfig.json").exists():
    raise SystemExit("Run python3 tools/InputValidation/setup.py first.")

# setup.py installs dependencies only in the ignored cache, never into the system Python.
sys.path.insert(0, str(CACHE / "python"))
from pythonnet import load
load("coreclr", runtime_config=str(CACHE / "harness.runtimeconfig.json"), dotnet_root=str(CACHE / "dotnet"))
import clr
clr.AddReference(str(PACKAGE / "Microsoft.CodeAnalysis.dll"))
clr.AddReference(str(PACKAGE / "Microsoft.CodeAnalysis.CSharp.dll"))
from System import Array
from System.IO import FileStream, FileMode
from Microsoft.CodeAnalysis import MetadataReference, SyntaxTree, OutputKind, DiagnosticSeverity, NullableContextOptions
from Microsoft.CodeAnalysis.CSharp import (
    CSharpCompilation, CSharpCompilationOptions, CSharpSyntaxTree, CSharpParseOptions, LanguageVersion,
)

OPTIONS = CSharpParseOptions(LanguageVersion.Preview).WithPreprocessorSymbols(Array[str]([
    "NET", "NETCOREAPP", "NET8_0_OR_GREATER", "NET6_0_OR_GREATER", "NETSTANDARD2_1_OR_GREATER",
]))
REFERENCES = [MetadataReference.CreateFromFile(str(path)) for path in sorted(PACKAGE.glob("*.dll"))
              if path.name != "dprint-plugin-roslyn.dll"]


def parse(text, path="generated.cs"):
    return CSharpSyntaxTree.ParseText(text, OPTIONS, path)


def compile_sources(name, files, support="", additional=None):
    trees = [parse(path.read_text(encoding="utf-8-sig"), str(path.relative_to(ROOT))) for path in files]
    if support:
        trees.append(parse(support, "harness-support.cs"))
    compilation = CSharpCompilation.Create(
        name, Array[SyntaxTree](trees), Array[MetadataReference](REFERENCES + (additional or [])),
        CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        .WithAllowUnsafe(True).WithNullableContextOptions(NullableContextOptions.Enable),
    )
    output = CACHE / (name + ".dll")
    stream = FileStream(str(output), FileMode.Create)
    try:
        result = compilation.Emit(stream)
    finally:
        stream.Dispose()
    errors = [str(item) for item in result.Diagnostics if item.Severity == DiagnosticSeverity.Error]
    warnings = [str(item) for item in result.Diagnostics if item.Severity == DiagnosticSeverity.Warning]
    if errors:
        print("\n".join(errors[:100]))
        raise SystemExit(f"{name}: {len(errors)} errors")
    print(f"{name}: compiled ({len(files)} source files, {len(warnings)} warnings)")
    if name == "InputValidation":
        print("\n".join(warnings))
    return output


def validate_syntax():
    # Grammar checks only: these do not establish reference resolution or build correctness.
    errors = []
    for folder in ["src", "tests"]:
        for path in sorted((ROOT / folder).rglob("*.cs")):
            tree = parse(path.read_text(encoding="utf-8-sig"), str(path.relative_to(ROOT)))
            errors.extend(str(item) for item in tree.GetDiagnostics() if item.Severity == DiagnosticSeverity.Error)
    if errors:
        raise SystemExit("\n".join(errors))
    print("All production/test C# syntax: OK")


def sources():
    files = sorted((ROOT / "src/Overcore/Input/Actions").glob("*.cs"))
    files += sorted((ROOT / "src/Overcore/Logging").glob("*.cs"))
    files += [ROOT / path for path in [
        "src/Overcore/Scripting/InspctorAttributes.cs",
        "src/Overcore/Scripting/HideInInspectorAttribute.cs",
        "src/Overcore/Rendering/IGameWindow.cs",
        "src/Overcore/Rendering/Headless/HeadlessInput.cs",
        "src/Overcore/Rendering/Headless/HeadlessGameWindow.cs",
        "src/OvercoreEditorSession/Host/IViewportInputSink.cs",
        "src/OvercoreEditorSession/Host/ViewportProtocol.cs",
        "src/Overcore/Input/Input.cs", "src/Overcore/Input/InputEnums.cs",
        "src/Overcore/Core/Component.cs", "src/Overcore/Components/PlayerInput.cs",
        "src/Overcore/Utils/AssetMeta.cs", "src/Overcore/Assets/ProjectFiles.cs",
        "src/Overcore/Assets/AssetBundle.cs", "src/Overcore/Rendering/ImageData.cs",
        "src/Overcore/Input/SdlGamepadSource.cs", "src/Overcore/Rendering/OpenTK/OpenTKGamepadSource.cs",
        "tools/InputValidation/NativeApi.cs", "tools/InputValidation/Harness.cs",
        "tests/OvercoreEditorSession.Tests/GamepadProtocolTests.cs",
        "tests/OvercoreEditorSession.Tests/ViewportProtocolTests.cs",
        "tests/Overcore.Tests/Input/MouseButtonReleaseTests.cs",
        "tests/Overcore.Tests/UI/UIEventSystemTests.cs", "tests/Overcore.Tests/UI/InputFieldTests.cs",
    ]]
    files += [ROOT / f"src/Overcore/Components/{name}.cs" for name in [
        "Button", "Toggle", "Slider", "InputField", "Text", "Image", "RectTransform", "Canvas",
        "InputSystemUIInputModule", "RectMask2D", "LayoutGroup",
    ]]
    files += [ROOT / f"src/Overcore/Rendering/UI/{name}.cs" for name in [
        "UIEventSystem", "ArabicTextLayout", "CanvasLayout", "RoundedRectClip", "LayoutGroupResolver",
    ]]
    files += [path for path in sorted((ROOT / "tests/Overcore.Tests/Input").glob("*.cs"))
              if path.name.startswith(("InputAction", "InputInteraction", "InputAsset", "InputRebinding",
                                       "PlayerInput", "InputTrace", "InputHost", "InputSafety"))]
    return files


def main():
    validate_syntax()
    yaml = CACHE / "YamlDotNet.dll"
    if not yaml.exists() or yaml.stat().st_size == 0:
        compile_sources("YamlDotNet", sorted((CACHE / "YamlDotNet-16.3.0/YamlDotNet").rglob("*.cs")))
    clr.AddReference(str(yaml))
    # Support.cs documents each isolated substitute (scene ownership, native API signatures, image I/O).
    assembly = compile_sources("InputValidation", sources(), (ROOT / "tools/InputValidation/Support.cs").read_text(),
                               [MetadataReference.CreateFromFile(str(yaml))])
    clr.AddReference(str(assembly))
    from OvercoreInputValidation import Harness
    print(Harness.Run("--reverse" in sys.argv))
    return Harness.Failures


if __name__ == "__main__":
    sys.exit(main())
