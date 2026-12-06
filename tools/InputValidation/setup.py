#!/usr/bin/env python3
"""Prepare an isolated Linux/x64 compiler fallback. This is NOT a .NET SDK installation."""
import base64
import hashlib
import json
import os
from pathlib import Path
import platform
import subprocess
import sys
import tarfile
from urllib.request import urlopen

ROOT = Path(__file__).resolve().parents[2]
CACHE = ROOT / ".cache/input-validation"
PACKAGE = CACHE / "package"
ROSLYN_VERSION = "0.22.1"
YAML_VERSION = "16.3.0"


def download(url, destination):
    with urlopen(url, timeout=120) as response:
        destination.write_bytes(response.read())


def extract(archive):
    with tarfile.open(archive) as source:
        # Extract only ordinary files/directories, including on older Python versions without tar filters.
        # Refuse traversal, links, devices and archives attempting to overwrite a symlink outside the cache.
        for entry in source.getmembers():
            destination = (CACHE / entry.name).resolve()
            if not destination.is_relative_to(CACHE.resolve()):
                raise ValueError("Archive contains a path outside the cache")
            if entry.isdir():
                destination.mkdir(parents=True, exist_ok=True)
            elif entry.isfile():
                destination.parent.mkdir(parents=True, exist_ok=True)
                with source.extractfile(entry) as contents:
                    destination.write_bytes(contents.read())
                destination.chmod(entry.mode & 0o777)
            else:
                raise ValueError("Archive contains an unsupported link or special file")


def link(source, destination):
    if destination.is_symlink():
        destination.unlink()
    elif destination.exists():
        return
    destination.symlink_to(os.path.relpath(source, destination.parent))


def main():
    if platform.system() != "Linux" or platform.machine() not in ("x86_64", "amd64"):
        raise SystemExit("This optional fallback supports Linux x64/glibc only. Use the .NET 11 SDK elsewhere.")
    CACHE.mkdir(parents=True, exist_ok=True)
    if not (CACHE / "python/pythonnet").exists():
        subprocess.run([sys.executable, "-m", "pip", "install", "--target", str(CACHE / "python"), "pythonnet==3.2.1"], check=True)
    if not (PACKAGE / "Microsoft.CodeAnalysis.CSharp.dll").exists():
        with urlopen(f"https://registry.npmjs.org/@dprint/roslyn-linux-x64-glibc/{ROSLYN_VERSION}", timeout=60) as response:
            metadata = json.load(response)
        archive = CACHE / "roslyn.tgz"
        download(metadata["dist"]["tarball"], archive)
        digest = "sha512-" + base64.b64encode(hashlib.sha512(archive.read_bytes()).digest()).decode()
        if digest != metadata["dist"]["integrity"]:
            raise ValueError("Roslyn archive integrity mismatch")
        extract(archive)

    # The npm formatter ships a self-contained runtime, not a dotnet executable. Describe that same runtime
    # as a private shared framework so pythonnet's hostfxr can load it. No engine target frameworks are changed.
    runtime_config = json.loads((PACKAGE / "dprint-plugin-roslyn.runtimeconfig.json").read_text())
    framework = runtime_config["runtimeOptions"]["includedFrameworks"][0]
    version = framework["version"]
    tfm = runtime_config["runtimeOptions"]["tfm"]
    shared = CACHE / "dotnet/shared/Microsoft.NETCore.App" / version
    fxr = CACHE / "dotnet/host/fxr" / version
    shared.mkdir(parents=True, exist_ok=True)
    fxr.mkdir(parents=True, exist_ok=True)
    for source in list(PACKAGE.glob("*.dll")) + list(PACKAGE.glob("*.so")):
        link(source, shared / source.name)
    link(PACKAGE / "libhostfxr.so", fxr / "libhostfxr.so")
    target = f".NETCoreApp,Version=v{tfm.removeprefix('net')}"
    library = f"Microsoft.NETCore.App.Runtime.linux-x64/{version}"
    deps = {
        "runtimeTarget": {"name": target, "signature": ""}, "compilationOptions": {},
        "targets": {target: {library: {
            "runtime": {source.name: {} for source in PACKAGE.glob("*.dll")},
            "native": {source.name: {} for source in PACKAGE.glob("*.so")}
        }}},
        "libraries": {library: {"type": "package", "serviceable": True, "sha512": "", "path": library.lower()}}
    }
    (shared / "Microsoft.NETCore.App.deps.json").write_text(json.dumps(deps))
    (shared / "Microsoft.NETCore.App.runtimeconfig.json").write_text(json.dumps({"runtimeOptions": {"tfm": tfm}}))
    (CACHE / "harness.runtimeconfig.json").write_text(json.dumps({"runtimeOptions": {"tfm": tfm, "framework": framework}}))

    yaml = CACHE / f"YamlDotNet-{YAML_VERSION}"
    if not yaml.exists():
        archive = CACHE / "yaml.tgz"
        download(f"https://codeload.github.com/aaubry/YamlDotNet/tar.gz/refs/tags/v{YAML_VERSION}", archive)
        extract(archive)
    # YamlDotNet 16.3 predates the new BCL OrderedDictionary; qualify only the cached source's field.
    mapping = yaml / "YamlDotNet/RepresentationModel/YamlMappingNode.cs"
    text = mapping.read_text(encoding="utf-8-sig")
    text = text.replace("private readonly OrderedDictionary<YamlNode, YamlNode>",
                        "private readonly YamlDotNet.Helpers.OrderedDictionary<YamlNode, YamlNode>")
    mapping.write_text(text, encoding="utf-8")
    print("Prepared ignored cache. Run: python3 tools/InputValidation/compile.py")


if __name__ == "__main__":
    main()
