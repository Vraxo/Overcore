using Overcore.Addressables;
using Overcore.Core;
using Overcore.Core.Logging;
using Overcore.Scripting;
using NativeFileDialogNET;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace OvercoreEditor.Build;

public static class GameBuilder
{
    public static async void BuildGame(Project project)
    {
        if (project is null)
        {
            Logger.Error("[GameBuilder] No project loaded.");
            return;
        }

        using var dialog = new NativeFileDialog().SelectFolder();
        if (dialog.Open(out string? outputDir) != DialogResult.Okay || string.IsNullOrEmpty(outputDir))
        {
            return;
        }

        Logger.Info($"[GameBuilder] Starting build process for '{project.Name}'...");
        Logger.Info($"[GameBuilder] Mode: {(project.UseAddressables ? "Addressables (split bundles)" : project.PackAssets ? "Packed (Assets.pak)" : "Loose Files")}");

        string gameName = SanitizeGameName(project.Name);

        await Task.Run(() =>
        {
            try
            {
                if (!PublishRuntime(outputDir, gameName))
                {
                    return;
                }

                CleanupBuildArtifacts(outputDir, gameName);
                if (!CompileScripts(project, outputDir))
                {
                    return;
                }

                CopyEngineResources(outputDir);

                // Asset Handling: split bundles, one flat pack, or loose files
                if (project.UseAddressables)
                {
                    BuildAddressables(project, outputDir);
                }
                else if (project.PackAssets)
                {
                    PackAssets(project, outputDir);
                }
                else
                {
                    CopyProjectContent(project, outputDir);
                }

                CopyConfigFile(project, outputDir);

                Logger.Info("[GameBuilder] Build completed successfully!");
                Process.Start("explorer.exe", outputDir);
            }
            catch (Exception ex)
            {
                Logger.Error($"[GameBuilder] Critical Build Error: {ex.Message}");
            }
        });
    }

    private static void PackAssets(Project project, string outputDir)
    {
        Logger.Info("[GameBuilder] Packing assets into Assets.pak...");
        string pakPath = Path.Combine(outputDir, "Assets.pak");
        AssetBundle.Create(pakPath, project.RootPath);
    }

    private static void BuildAddressables(Project project, string outputDir)
    {
        Logger.Info("[GameBuilder] Building split content-addressable bundles...");
        BundleBuildResult result = AddressablesBuilder.Build(new BundleBuildOptions
        {
            ProjectRoot = project.RootPath,
            OutputDirectory = outputDir,
            MaxBundleSizeMb = 64
        });

        foreach (string warning in result.Warnings)
        {
            Logger.Warning($"[Addressables] {warning}");
        }

        Logger.Info($"[Addressables] {result.BundleCount} bundles for {result.AssetCount} assets; catalog: {AddressCatalog.FileName}");
    }

    // ... (SanitizeGameName, PublishRuntime, CleanupBuildArtifacts, CompileScripts, CopyEngineResources remain unchanged) ...
    // Note: I will include the full file content for correctness as per protocol.

    private static string SanitizeGameName(string name)
    {
        string cleanName = Regex.Replace(name, @"[^a-zA-Z0-9_]", "");
        return string.IsNullOrEmpty(cleanName) ? "Game" : cleanName;
    }

    private static bool PublishRuntime(string outputDir, string gameName)
    {
        string? runtimeProjPath = RuntimeProjectLocator.Find(AppContext.BaseDirectory);
        if (runtimeProjPath is null)
        {
            Logger.Error($"[GameBuilder] Could not find OvercoreRuntime.csproj in the source tree above '{AppContext.BaseDirectory}'.");
            return false;
        }

        Logger.Info($"[GameBuilder] Publishing Runtime as '{gameName}.exe'...");

        string originalContent = File.ReadAllText(runtimeProjPath);
        string modifiedContent = originalContent;

        if (!originalContent.Contains("<AssemblyName>"))
        {
            modifiedContent = originalContent.Replace("<PropertyGroup>", $"<PropertyGroup>\n    <AssemblyName>{gameName}</AssemblyName>");
        }
        else
        {
            modifiedContent = Regex.Replace(originalContent, @"<AssemblyName>.*?</AssemblyName>", $"<AssemblyName>{gameName}</AssemblyName>");
        }

        try
        {
            File.WriteAllText(runtimeProjPath, modifiedContent);

            var startInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = $"publish \"{runtimeProjPath}\" -c Release -o \"{outputDir}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = new Process { StartInfo = startInfo };
            process.OutputDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) { Logger.Info($"[DotNet] {e.Data}"); } };
            process.ErrorDataReceived += (s, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) { Logger.Warning($"[DotNet] {e.Data}"); } };

            if (!process.Start())
            {
                return false;
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.WaitForExit();

            return process.ExitCode == 0;
        }
        finally
        {
            File.WriteAllText(runtimeProjPath, originalContent);
        }
    }

    private static void CleanupBuildArtifacts(string outputDir, string gameName)
    {
        string[] filesToDelete =
        {
            "OvercoreEditor.exe", "OvercoreEditor.dll", "OvercoreEditor.pdb", "OvercoreEditor.runtimeconfig.json",
            "ImGuizmo.NET.dll", "NativeFileDialogNET.dll",
            "Microsoft.CodeAnalysis.dll", "Microsoft.CodeAnalysis.CSharp.dll", "Microsoft.CodeAnalysis.VisualBasic.dll"
        };

        foreach (var file in filesToDelete)
        {
            string path = Path.Combine(outputDir, file);
            if (File.Exists(path))
            {
                try { File.Delete(path); } catch { }
            }
        }
    }

    private static bool CompileScripts(Project project, string outputDir)
    {
        string dllPath = Path.Combine(outputDir, "GameScripts.dll");
        string scriptsPath = Path.Combine(project.RootPath, "Scripts");
        if (!Directory.Exists(scriptsPath) || !Directory.EnumerateFiles(scriptsPath, "*.cs", SearchOption.AllDirectories).Any())
        {
            // An output folder reused from an earlier build must not retain stale C# scripts.
            if (File.Exists(dllPath)) File.Delete(dllPath);
            Logger.Info("[GameBuilder] No C# scripts to compile.");
            return true;
        }

        Logger.Info("[GameBuilder] Compiling Game Scripts...");

        if (ProjectScriptCompiler.CompileToFile(project.RootPath, dllPath, out IReadOnlyList<string> errors))
        {
            return true;
        }

        foreach (string error in errors)
        {
            Logger.Error($"[GameBuilder] {error}");
        }

        return false;
    }

    private static void CopyEngineResources(string outputDir)
    {
        string sourceDir = Path.Combine(AppContext.BaseDirectory, "EditorResources");
        string destDir = Path.Combine(outputDir, "EditorResources");
        if (Directory.Exists(sourceDir))
        {
            CopyDirectoryRecursively(sourceDir, destDir);
        }
    }

    private static void CopyProjectContent(Project project, string outputDir)
    {
        Logger.Info("[GameBuilder] Copying Project Content...");
        string assetsDir = Path.Combine(outputDir, "Assets");
        Directory.CreateDirectory(assetsDir);

        var excludedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "bin", "obj", ".git", ".vs", "Builds", "Logs" };
        var excludedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".csproj", ".sln", ".pdb", ".user", ".cs" };
        var excludedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "project.yaml" };

        string fullOutputDir = Path.GetFullPath(outputDir);
        string fullProjectRoot = Path.GetFullPath(project.RootPath);

        void CopyRecursive(string source, string dest)
        {
            Directory.CreateDirectory(dest);
            foreach (var file in Directory.GetFiles(source))
            {
                if (excludedExtensions.Contains(Path.GetExtension(file)))
                {
                    continue;
                }

                if (excludedFiles.Contains(Path.GetFileName(file)))
                {
                    continue;
                }

                string destFile = Path.Combine(dest, Path.GetFileName(file));
                if (!File.Exists(destFile))
                {
                    File.Copy(file, destFile, true);
                }
            }
            foreach (var subDir in Directory.GetDirectories(source))
            {
                string dirName = Path.GetFileName(subDir);
                if (excludedDirs.Contains(dirName))
                {
                    continue;
                }

                if (fullOutputDir.StartsWith(Path.GetFullPath(subDir), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                CopyRecursive(subDir, Path.Combine(dest, dirName));
            }
        }
        CopyRecursive(fullProjectRoot, assetsDir);
    }

    private static void CopyConfigFile(Project project, string outputDir)
    {
        string destPath = Path.Combine(outputDir, "project.yaml");
        File.Copy(project.ConfigPath, destPath, true);
    }

    private static void CopyDirectoryRecursively(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), true);
        }

        foreach (var subDir in Directory.GetDirectories(sourceDir))
        {
            CopyDirectoryRecursively(subDir, Path.Combine(destDir, Path.GetFileName(subDir)));
        }
    }
}