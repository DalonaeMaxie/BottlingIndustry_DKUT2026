#if UNITY_EDITOR
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class CreateWindowsReleaseZip
{
    private const string ManualFileName = "USER-MANUAL.md";
    private const string Project2DirectoryName = "Project2";
    private const string DesktopIconAssetPath = "Assets/Desktop_Icon.jpeg";
    private const string DesktopIconFileName = "Desktop_Icon.jpeg";

    [MenuItem("Build/Package Windows Release ZIP")]
    private static void BuildAndPackageWindowsRelease()
    {
        string projectRoot = Directory.GetParent(Application.dataPath).FullName;
        string manualPath = Path.Combine(projectRoot, ManualFileName);
        if (!File.Exists(manualPath))
            throw new BuildFailedException($"Required user manual not found: {manualPath}");

        string project2Path = Path.Combine(projectRoot, Project2DirectoryName);
        if (!Directory.Exists(project2Path))
            throw new BuildFailedException($"Required Project2 directory not found: {project2Path}");

        string desktopIconPath = Path.Combine(projectRoot, DesktopIconAssetPath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(desktopIconPath))
            throw new BuildFailedException($"Required desktop icon not found: {desktopIconPath}");

        Texture2D desktopIcon = AssetDatabase.LoadAssetAtPath<Texture2D>(DesktopIconAssetPath);
        if (desktopIcon == null)
            throw new BuildFailedException($"Desktop icon could not be loaded as a texture: {DesktopIconAssetPath}");

        int[] iconSizes = PlayerSettings.GetIconSizes(NamedBuildTarget.Standalone, IconKind.Application);
        if (iconSizes.Length == 0)
            throw new BuildFailedException("Unity returned no supported Windows application icon sizes.");

        PlayerSettings.SetIcons(NamedBuildTarget.Standalone,
            Enumerable.Repeat(desktopIcon, iconSizes.Length).ToArray(), IconKind.Application);

        EditorBuildSettingsScene[] enabledScenes = EditorBuildSettings.scenes
            .Where(scene => scene.enabled)
            .ToArray();
        if (enabledScenes.Length == 0)
            throw new BuildFailedException("No enabled scenes are configured in Build Settings.");

        string productName = PlayerSettings.productName;
        string version = SanitizeFileName(PlayerSettings.bundleVersion);
        string buildId = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        string buildName = SanitizeFileName(productName) + "-" + buildId;
        string buildsDirectory = Path.Combine(projectRoot, "Builds");
        string stagingDirectory = Path.Combine(buildsDirectory, "Windows", buildName);
        string releaseDirectory = Path.Combine(buildsDirectory, "Releases");
        string executablePath = Path.Combine(stagingDirectory, productName + ".exe");
        string archivePath = Path.Combine(releaseDirectory,
            $"{SanitizeFileName(productName)}-{version}-Windows-x64-{buildId}.zip");

        Directory.CreateDirectory(stagingDirectory);
        Directory.CreateDirectory(releaseDirectory);

        var options = new BuildPlayerOptions
        {
            scenes = enabledScenes.Select(scene => scene.path).ToArray(),
            locationPathName = executablePath,
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None
        };

        BuildReport report = BuildPipeline.BuildPlayer(options);
        if (report.summary.result != BuildResult.Succeeded)
            throw new BuildFailedException($"Windows player build failed: {report.summary.result}");

        File.Copy(desktopIconPath, Path.Combine(stagingDirectory, DesktopIconFileName), true);

        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            foreach (string filePath in Directory.GetFiles(stagingDirectory, "*", SearchOption.AllDirectories))
            {
                string extension = Path.GetExtension(filePath);
                if (extension.Equals(".pdb", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".mdb", StringComparison.OrdinalIgnoreCase))
                    continue;

                string entryName = filePath.Substring(stagingDirectory.Length + 1)
                    .Replace(Path.DirectorySeparatorChar, '/');
                archive.CreateEntryFromFile(filePath, entryName, System.IO.Compression.CompressionLevel.Optimal);
            }

            archive.CreateEntryFromFile(manualPath, ManualFileName, System.IO.Compression.CompressionLevel.Optimal);

            foreach (string filePath in Directory.GetFiles(project2Path, "*", SearchOption.AllDirectories))
            {
                string relativePath = filePath.Substring(project2Path.Length + 1)
                    .Replace(Path.DirectorySeparatorChar, '/');
                string entryName = Project2DirectoryName + "/" + relativePath;
                archive.CreateEntryFromFile(filePath, entryName, System.IO.Compression.CompressionLevel.Optimal);
            }
        }

        Debug.Log($"Windows release archive created: {archivePath}");
        EditorUtility.RevealInFinder(archivePath);
    }

    private static string SanitizeFileName(string value)
    {
        foreach (char invalidCharacter in Path.GetInvalidFileNameChars())
            value = value.Replace(invalidCharacter, '_');

        return string.IsNullOrWhiteSpace(value) ? "Application" : value.Trim();
    }
}
#endif
