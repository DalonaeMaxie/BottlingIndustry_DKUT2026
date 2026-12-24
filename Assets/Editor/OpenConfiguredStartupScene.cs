#if UNITY_EDITOR
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

[InitializeOnLoad]
public static class OpenConfiguredStartupScene
{
    private const string StartupCheckKey = "BottlingIndustry.OpenConfiguredStartupScene.Checked";

    static OpenConfiguredStartupScene()
    {
        if (SessionState.GetBool(StartupCheckKey, false))
            return;

        SessionState.SetBool(StartupCheckKey, true);
        EditorApplication.delayCall += OpenStartupScene;
    }

    private static void OpenStartupScene()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            return;

        EditorBuildSettingsScene startupScene = EditorBuildSettings.scenes.FirstOrDefault(scene => scene.enabled);
        if (startupScene == null)
        {
            Debug.LogError("No enabled startup scene is configured in Build Settings.");
            return;
        }

        if (EditorSceneManager.GetActiveScene().path == startupScene.path)
            return;

        if (EditorSceneManager.GetActiveScene().isDirty)
        {
            Debug.LogWarning($"Kept the unsaved scene open instead of loading the configured startup scene '{startupScene.path}'.");
            return;
        }

        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(startupScene.path) == null)
        {
            Debug.LogError($"The configured startup scene could not be found: '{startupScene.path}'.");
            return;
        }

        EditorSceneManager.OpenScene(startupScene.path, OpenSceneMode.Single);
    }
}
#endif
