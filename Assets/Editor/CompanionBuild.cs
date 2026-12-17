using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// Command-line Windows build for the Yoldas companion:
/// Unity.exe -batchmode -quit -projectPath . -executeMethod CompanionBuild.BuildWindows
/// Creates Build/Windows/MateEngineX.exe and copies CompanionTools (helper script, OCR/ASR models) next to it.
/// </summary>
public static class CompanionBuild
{
    public static void BuildWindows()
    {
        try
        {
            string outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Build", "Windows"));
            Directory.CreateDirectory(outDir);
            string exePath = Path.Combine(outDir, "MateEngineX.exe");
            // lilToon's build preprocessor walks the scenes listed in Build Settings; keep the main scene there
            // (the upstream project ships an empty list, which makes its OpenScene("") hook fail the build).
            string scenePath = "Assets/MATE ENGINE - Scenes/Mate Engine Main.unity";
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(scenePath, true) };
            AssetDatabase.SaveAssets();
            var options = new BuildPlayerOptions
            {
                scenes = new[] { scenePath },
                locationPathName = exePath,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None
            };
            BuildReport report = BuildPipeline.BuildPlayer(options);
            Debug.Log("[CompanionBuild] result=" + report.summary.result + " errors=" + report.summary.totalErrors + " warnings=" + report.summary.totalWarnings + " size=" + report.summary.totalSize + " time=" + report.summary.totalTime);
            if (report.summary.result != BuildResult.Succeeded)
            {
                Console.Error.WriteLine("[CompanionBuild] BUILD FAILED: " + report.summary.result);
                EditorApplication.Exit(1);
                return;
            }

            string toolsSource = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "CompanionTools"));
            string toolsTarget = Path.Combine(outDir, "CompanionTools");
            if (Directory.Exists(toolsSource))
            {
                // Overwrite in place: a helper process started from the previous build may still be running
                // from this folder (it is reused by the next app start), so the folder itself cannot be deleted.
                CopyDirectory(toolsSource, toolsTarget);
                Debug.Log("[CompanionBuild] CompanionTools copied to " + toolsTarget);
            }
            else
            {
                Debug.LogWarning("[CompanionBuild] CompanionTools folder not found: " + toolsSource);
            }
            Debug.Log("[CompanionBuild] BUILD OK: " + exePath);
            EditorApplication.Exit(0);
        }
        catch (Exception e)
        {
            Debug.LogError("[CompanionBuild] Exception: " + e);
            EditorApplication.Exit(1);
        }
    }

    static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (string file in Directory.GetFiles(source))
        {
            string dest = Path.Combine(target, Path.GetFileName(file));
            try
            {
                if (!File.Exists(dest) || !string.Equals(Path.GetFullPath(file), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                    File.Copy(file, dest, true);
            }
            catch (IOException e)
            {
                Debug.LogWarning("[CompanionBuild] Could not update " + dest + ": " + e.Message);
            }
        }
        foreach (string dir in Directory.GetDirectories(source))
        {
            string name = Path.GetFileName(dir);
            if (name == "__pycache__") continue;
            CopyDirectory(dir, Path.Combine(target, name));
        }
    }
}
