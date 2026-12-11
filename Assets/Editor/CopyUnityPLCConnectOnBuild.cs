#if UNITY_EDITOR
using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

public class CopyUnityPLCConnectOnBuild : IPostprocessBuildWithReport
{
    private static readonly string[] RuntimeFiles =
    {
        "PLCSimUnity.exe",
        "PLCSimUnity.exe.config",
        "Newtonsoft.Json.dll",
        "Siemens.Simatic.Simulation.Runtime.Api.x64.dll"
    };

    public int callbackOrder => 0;

    public void OnPostprocessBuild(BuildReport report)
    {
        if (report.summary.platform != BuildTarget.StandaloneWindows64)
            return;

        string buildOutputDir = Path.GetDirectoryName(report.summary.outputPath);
        string sourceDir = Path.Combine(Application.dataPath, "../PLCSimUnity");
        string targetDir = Path.Combine(buildOutputDir, "PLCSimUnity");

        if (!Directory.Exists(sourceDir))
            throw new BuildFailedException($"Required PLCSimUnity folder is missing: {sourceDir}");

        foreach (string fileName in RuntimeFiles)
        {
            string sourcePath = Path.Combine(sourceDir, fileName);
            if (!File.Exists(sourcePath))
                throw new BuildFailedException($"Required PLCSimUnity runtime file is missing: {sourcePath}");
        }

        try
        {
            Directory.CreateDirectory(targetDir);
            foreach (string fileName in RuntimeFiles)
            {
                string sourcePath = Path.Combine(sourceDir, fileName);
                string targetPath = Path.Combine(targetDir, fileName);

                if (File.Exists(targetPath) && FilesAreIdentical(sourcePath, targetPath))
                    continue;

                File.Copy(sourcePath, targetPath, true);
            }
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new BuildFailedException(
                $"Access was denied while copying the PLCSimUnity runtime to '{targetDir}'. " +
                $"The failing file may be in use; close PLCSimUnity.exe and retry, or choose a build folder your account can modify. Details: {exception.Message}");
        }
        catch (IOException exception)
        {
            throw new BuildFailedException(
                $"Could not copy the PLCSimUnity runtime to '{targetDir}'. " +
                $"Close PLCSimUnity.exe if it is running and retry. Details: {exception.Message}");
        }

        Debug.Log($"[CopyUnityPLCConnectOnBuild] Copied required runtime files to: {targetDir}");
    }

    private static bool FilesAreIdentical(string sourcePath, string targetPath)
    {
        byte[] sourceBytes = File.ReadAllBytes(sourcePath);
        byte[] targetBytes = File.ReadAllBytes(targetPath);
        if (sourceBytes.Length != targetBytes.Length)
            return false;

        for (int i = 0; i < sourceBytes.Length; i++)
        {
            if (sourceBytes[i] != targetBytes[i])
                return false;
        }

        return true;
    }
}
#endif