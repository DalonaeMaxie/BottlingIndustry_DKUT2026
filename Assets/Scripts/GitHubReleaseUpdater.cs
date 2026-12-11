using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;
using UnityEngine.Networking;

public sealed class GitHubReleaseUpdater : MonoBehaviour
{
    private const string ReleasesApiUrl = "https://api.github.com/repos/DalonaeMaxie/BottlingIndustry/releases/latest";
    private const string ProductAssetPrefix = "BottlingProductionPlant-";
    private const string WindowsAssetMarker = "-Windows-x64-";

    [Serializable]
    private sealed class ReleaseInfo
    {
        public string tag_name;
        public ReleaseAsset[] assets;
    }

    [Serializable]
    private sealed class ReleaseAsset
    {
        public string name;
        public string browser_download_url;
        public string digest;
    }

    private ReleaseAsset availableAsset;
    private string availableVersion;
    private string statusMessage;
    private string errorMessage;
    private bool dismissed;
    private bool downloading;
    private UnityWebRequest activeRequest;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void InitializeUpdater()
    {
        if (Application.isEditor || Application.platform != RuntimePlatform.WindowsPlayer)
            return;

        var updaterObject = new GameObject(nameof(GitHubReleaseUpdater));
        DontDestroyOnLoad(updaterObject);
        updaterObject.AddComponent<GitHubReleaseUpdater>();
    }

    private void Start()
    {
        StartCoroutine(CheckForUpdate());
    }

    private void OnDestroy()
    {
        if (activeRequest != null)
            activeRequest.Abort();
    }

    private System.Collections.IEnumerator CheckForUpdate()
    {
        using (var request = UnityWebRequest.Get(ReleasesApiUrl))
        {
            activeRequest = request;
            request.timeout = 20;
            request.SetRequestHeader("Accept", "application/vnd.github+json");
            request.SetRequestHeader("X-GitHub-Api-Version", "2022-11-28");
            request.SetRequestHeader("User-Agent", "BottlingProductionPlant-Updater");

            yield return request.SendWebRequest();
            activeRequest = null;

            if (request.result != UnityWebRequest.Result.Success)
            {
                if (request.responseCode == 404)
                    UnityEngine.Debug.Log("[GitHubReleaseUpdater] No published GitHub release is available yet.");
                else
                    UnityEngine.Debug.LogWarning($"[GitHubReleaseUpdater] Update check failed: HTTP {request.responseCode}, {request.error}");
                yield break;
            }

            ReleaseInfo release;
            try
            {
                release = JsonUtility.FromJson<ReleaseInfo>(request.downloadHandler.text);
            }
            catch (Exception exception)
            {
                UnityEngine.Debug.LogWarning($"[GitHubReleaseUpdater] Could not read the latest release: {exception.Message}");
                yield break;
            }

            if (release == null || string.IsNullOrWhiteSpace(release.tag_name) ||
                !TryParseVersion(release.tag_name, out Version latestVersion) ||
                !TryParseVersion(Application.version, out Version installedVersion))
            {
                UnityEngine.Debug.LogWarning("[GitHubReleaseUpdater] The installed version or latest release tag is not a valid version.");
                yield break;
            }

            if (latestVersion <= installedVersion)
                yield break;

            string versionText = NormalizeVersion(release.tag_name);
            string expectedPrefix = ProductAssetPrefix + versionText + WindowsAssetMarker;
            ReleaseAsset matchingAsset = null;
            if (release.assets != null)
            {
                foreach (ReleaseAsset asset in release.assets)
                {
                    if (asset != null && !string.IsNullOrWhiteSpace(asset.name) &&
                        asset.name.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase) &&
                        asset.name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        matchingAsset = asset;
                        break;
                    }
                }
            }

            if (matchingAsset == null)
            {
                UnityEngine.Debug.LogWarning($"[GitHubReleaseUpdater] Release {release.tag_name} has no matching Windows ZIP asset ({expectedPrefix}*.zip).");
                yield break;
            }

            availableAsset = matchingAsset;
            availableVersion = versionText;
        }
    }

    private void OnGUI()
    {
        if (dismissed || (availableAsset == null && string.IsNullOrEmpty(errorMessage)))
            return;

        float width = Mathf.Min(460f, Screen.width - 32f);
        const float height = 190f;
        var window = new Rect((Screen.width - width) * 0.5f, (Screen.height - height) * 0.5f, width, height);
        GUI.Box(window, string.Empty);

        GUILayout.BeginArea(new Rect(window.x + 18f, window.y + 16f, window.width - 36f, window.height - 32f));
        GUILayout.Label("Bottling Production Plant Update", GUI.skin.GetStyle("boldLabel"));
        GUILayout.Space(10f);

        if (!string.IsNullOrEmpty(errorMessage))
        {
            GUILayout.Label(errorMessage, GUI.skin.label);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Close", GUILayout.Height(30f)))
            {
                dismissed = true;
                errorMessage = null;
            }
        }
        else if (downloading)
        {
            GUILayout.Label(statusMessage ?? "Downloading and verifying the update...", GUI.skin.label);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Cancel", GUILayout.Height(30f)))
            {
                if (activeRequest != null)
                    activeRequest.Abort();
                dismissed = true;
            }
        }
        else
        {
            GUILayout.Label($"Version {availableVersion} is available. Your current version is {Application.version}.", GUI.skin.label);
            GUILayout.Label("The update will be verified, installed, and the app restarted.", GUI.skin.label);
            GUILayout.FlexibleSpace();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Download and install", GUILayout.Height(32f)))
                StartCoroutine(DownloadAndInstall());
            if (GUILayout.Button("Later", GUILayout.Height(32f)))
                dismissed = true;
            GUILayout.EndHorizontal();
        }

        GUILayout.EndArea();
    }

    private System.Collections.IEnumerator DownloadAndInstall()
    {
        if (!TryGetExpectedSha256(availableAsset.digest, out string expectedHash))
        {
            errorMessage = "This release does not include a valid SHA-256 digest. The update was not installed.";
            yield break;
        }

        if (!Uri.TryCreate(availableAsset.browser_download_url, UriKind.Absolute, out Uri downloadUri) ||
            downloadUri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(downloadUri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = "The release download URL is not a trusted GitHub HTTPS URL.";
            yield break;
        }

        string archivePath;
        try
        {
            string updateDirectory = Path.Combine(Application.persistentDataPath, "Updates");
            Directory.CreateDirectory(updateDirectory);
            archivePath = Path.Combine(updateDirectory, Guid.NewGuid().ToString("N") + ".zip");
        }
        catch (Exception exception)
        {
            errorMessage = $"A temporary update folder could not be created: {exception.Message}";
            yield break;
        }

        downloading = true;
        statusMessage = "Downloading the update...";
        using (var request = new UnityWebRequest(availableAsset.browser_download_url, UnityWebRequest.kHttpVerbGET))
        {
            activeRequest = request;
            request.downloadHandler = new DownloadHandlerFile(archivePath);
            request.timeout = 300;
            request.SetRequestHeader("User-Agent", "BottlingProductionPlant-Updater");
            UnityWebRequestAsyncOperation operation = request.SendWebRequest();
            while (!operation.isDone)
            {
                statusMessage = $"Downloading the update... {request.downloadProgress:P0}";
                yield return null;
            }
            activeRequest = null;

            if (request.result != UnityWebRequest.Result.Success)
            {
                TryDeleteFile(archivePath);
                downloading = false;
                errorMessage = $"The update download failed: {request.error}";
                yield break;
            }
        }

        statusMessage = "Verifying the update...";
        string actualHash;
        try
        {
            using (SHA256 sha256 = SHA256.Create())
            using (FileStream stream = File.OpenRead(archivePath))
                actualHash = BitConverter.ToString(sha256.ComputeHash(stream)).Replace("-", string.Empty).ToLowerInvariant();
        }
        catch (Exception exception)
        {
            TryDeleteFile(archivePath);
            downloading = false;
            errorMessage = $"The downloaded update could not be verified: {exception.Message}";
            yield break;
        }

        if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteFile(archivePath);
            downloading = false;
            errorMessage = "The update failed its SHA-256 verification and was not installed.";
            yield break;
        }

        string installScript = Path.Combine(Application.streamingAssetsPath, "Install-Update.ps1");
        if (!File.Exists(installScript))
        {
            TryDeleteFile(archivePath);
            downloading = false;
            errorMessage = "The update installer is missing from this app. Download and install the latest release manually.";
            yield break;
        }

        string scriptCopy = Path.Combine(Path.GetTempPath(), "BottlingIndustry-Install-Update.ps1");
        try
        {
            File.Copy(installScript, scriptCopy, true);
            string installDirectory = Directory.GetParent(Application.dataPath).FullName;
            string executablePath = Process.GetCurrentProcess().MainModule.FileName;
            string arguments = "-NoProfile -ExecutionPolicy Bypass -File " + QuoteArgument(scriptCopy) +
                " -ArchivePath " + QuoteArgument(archivePath) +
                " -InstallPath " + QuoteArgument(installDirectory) +
                " -ExecutablePath " + QuoteArgument(executablePath) +
                " -WaitForProcessId " + Process.GetCurrentProcess().Id;

            var startInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = false
            };
            Process.Start(startInfo);
            downloading = false;
            Application.Quit();
        }
        catch (Exception exception)
        {
            TryDeleteFile(archivePath);
            TryDeleteFile(scriptCopy);
            downloading = false;
            errorMessage = $"The update installer could not be started: {exception.Message}";
        }
    }

    private static bool TryGetExpectedSha256(string digest, out string hash)
    {
        hash = null;
        const string prefix = "sha256:";
        if (string.IsNullOrWhiteSpace(digest) || !digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        string candidate = digest.Substring(prefix.Length).Trim();
        if (candidate.Length != 64)
            return false;

        foreach (char character in candidate)
        {
            if (!Uri.IsHexDigit(character))
                return false;
        }

        hash = candidate;
        return true;
    }

    private static bool TryParseVersion(string value, out Version version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        string normalized = NormalizeVersion(value);
        int suffixIndex = normalized.IndexOfAny(new[] { '-', '+' });
        if (suffixIndex >= 0)
            normalized = normalized.Substring(0, suffixIndex);
        return Version.TryParse(normalized, out version);
    }

    private static string NormalizeVersion(string value)
    {
        string normalized = value.Trim();
        if (normalized.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            normalized = normalized.Substring(1);
        return normalized;
    }

    private static string QuoteArgument(string value)
    {
        return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception)
        {
            UnityEngine.Debug.LogWarning($"[GitHubReleaseUpdater] Could not delete temporary file '{path}': {exception.Message}");
        }
    }
}
