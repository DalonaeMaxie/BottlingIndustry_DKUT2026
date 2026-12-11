using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.XR;

public sealed class ScenePlacementManager : MonoBehaviour
{
    private const string BottleContainerName = "Bottles in scene";

    private readonly List<ScenePlaceableObject> placeableObjects = new List<ScenePlaceableObject>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CreateForLoadedScene()
    {
        if (FindAnyObjectByType<ScenePlacementManager>() != null)
            return;

        var managerObject = new GameObject("Scene Placement Manager");
        managerObject.AddComponent<ScenePlacementManager>();
    }

    private void Awake()
    {
        PrepareBottleObjects();
    }

    private void Start()
    {
        RefreshPlaceableObjects();
    }

    private void PrepareBottleObjects()
    {
        GameObject bottleContainer = GameObject.Find(BottleContainerName);
        if (bottleContainer == null)
        {
            Debug.LogWarning($"[ScenePlacementManager] Could not find '{BottleContainerName}'; no bottle pickup controls were added.");
            return;
        }

        Rigidbody[] bodies = bottleContainer.GetComponentsInChildren<Rigidbody>(true);
        foreach (Rigidbody body in bodies)
        {
            if (body.GetComponent<ScenePlaceableObject>() == null)
                body.gameObject.AddComponent<ScenePlaceableObject>();
        }
    }

    private void RefreshPlaceableObjects()
    {
        placeableObjects.Clear();
        placeableObjects.AddRange(FindObjectsByType<ScenePlaceableObject>(FindObjectsSortMode.None));
    }

    public void ResetPlaceableObjects()
    {
        RefreshPlaceableObjects();
        foreach (ScenePlaceableObject placeable in placeableObjects)
        {
            if (placeable != null)
                placeable.ResetToStartingPose();
        }
    }
}
