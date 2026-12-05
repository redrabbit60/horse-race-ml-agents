using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class PlayerBuild
{
    public static bool Build(string name, string scenePath)
    {
        PlayerSettings.runInBackground = true;
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 1280;
        PlayerSettings.defaultScreenHeight = 720;
        PlayerSettings.resizableWindow = true;

        var buildsDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "Builds"));
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { scenePath },
            locationPathName = Path.Combine(buildsDir, name, $"{name}.app"),
            target = BuildTarget.StandaloneOSX,
            options = BuildOptions.None,
        });
        if (report.summary.result != BuildResult.Succeeded)
        {
            Fail($"build of {name} {report.summary.result}");
            return false;
        }
        Debug.Log($"[Build] {name} Succeeded {report.summary.outputPath}");
        return true;
    }

    public static void Fail(string message)
    {
        Debug.LogError($"[Build] {message}");
        if (Application.isBatchMode) EditorApplication.Exit(1);
    }
}
