# Optional SDK-free input validation

The authoritative checks are **`dotnet build Overcore.slnx`** and **`dotnet test Overcore.slnx`** with the .NET 11 SDK. This folder is a fallback for Linux x64/glibc sandboxes that cannot obtain that SDK or restore NuGet packages. It is not an alternative engine build and is not used by CI.

```sh
python3 tools/InputValidation/setup.py
python3 tools/InputValidation/compile.py
python3 tools/InputValidation/compile.py --reverse # Same cases in reverse order, to catch shared-state leaks.
node tests/js/gamepads.test.js
node tests/js/numberdrag.test.js
```

Setup downloads the pinned `@dprint/roslyn-linux-x64-glibc@0.22.1` formatter's Roslyn/CoreCLR payload from npm (checking its published integrity), Python.NET 3.2.1 from PyPI, and YamlDotNet 16.3.0 source from its GitHub tag. All third-party sources/binaries and generated output stay under ignored `.cache/input-validation/`. Nothing is installed globally or added to the engine's dependencies/target frameworks. Setup qualifies one ambiguous `OrderedDictionary` field **in the cached YAML source only**, for the newer BCL.

The compiler:

- Parses every production/test `.cs` file with Roslyn's preview grammar.
- Semantically compiles the real action runtime, player component, asset/VFS/YAML helpers, native adapter source, headless input/window, protocol, UI event system, layout, and text/rounded geometry.
- Invokes the selected existing xUnit test methods using the small assertion/attribute adapters in `Harness.cs` (including inline theory cases). This is **not `dotnet test` or the real xUnit/Assertion runner**.

Isolation seams are explicit in `Support.cs` and `NativeApi.cs`: a minimal scene ownership graph, inert image loading, and signature-only GLFW/SDL substitutes. No native controller functions execute. This does **not** compile Razor, the complete engine/editor/rendering projects, scene serialization integration or every existing test, nor validate GPUs, native controller hardware, webview permissions or browser focus end-to-end. Keep the normal build/test and manual desktop smoke tests as release gates.
