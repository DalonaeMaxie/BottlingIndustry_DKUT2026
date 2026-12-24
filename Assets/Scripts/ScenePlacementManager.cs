using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.XR;

public sealed class ScenePlacementManager : MonoBehaviour
{
    private const string BottleContainerName = "Bottles in scene";
    private const string ProductionBottlePrefix = "Bottle_T";

    private readonly List<ScenePlaceableObject> placeableObjects = new List<ScenePlaceableObject>();
    private readonly List<BottleStartingPose> productionBottleStartingPoses = new List<BottleStartingPose>();

    private readonly struct BottleStartingPose
    {
        private readonly Transform target;
        private readonly Vector3 position;
        private readonly Quaternion rotation;
        private readonly Vector3 localScale;

        public BottleStartingPose(Transform target)
        {
            this.target = target;
            position = target.position;
            rotation = target.rotation;
            localScale = target.localScale;
        }

        public void Restore()
        {
            if (target == null)
                return;

            target.SetPositionAndRotation(position, rotation);
            target.localScale = localScale;
        }
    }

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
        CaptureProductionBottleStartingPoses();
    }

    private void Start()
    {
        RefreshPlaceableObjects();
    }

    private void CaptureProductionBottleStartingPoses()
    {
        Transform[] sceneTransforms = FindObjectsByType<Transform>(FindObjectsInactive.Include);
        foreach (Transform sceneTransform in sceneTransforms)
        {
            if (sceneTransform.gameObject.scene != gameObject.scene ||
                !sceneTransform.name.StartsWith(ProductionBottlePrefix, StringComparison.OrdinalIgnoreCase))
                continue;

            productionBottleStartingPoses.Add(new BottleStartingPose(sceneTransform));
        }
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
            ScenePlaceableObject placeable = body.GetComponent<ScenePlaceableObject>();
            if (placeable == null)
                placeable = body.gameObject.AddComponent<ScenePlaceableObject>();

            placeable.CaptureStartingPoseIfNeeded();
        }
    }

    private void RefreshPlaceableObjects()
    {
        placeableObjects.Clear();
        placeableObjects.AddRange(FindObjectsByType<ScenePlaceableObject>(FindObjectsInactive.Include));
    }

    public void ResetPlaceableObjects()
    {
        RefreshPlaceableObjects();
        foreach (ScenePlaceableObject placeable in placeableObjects)
        {
            if (placeable != null)
                placeable.ResetToStartingPose();
        }

        foreach (BottleStartingPose bottlePose in productionBottleStartingPoses)
            bottlePose.Restore();

        Physics.SyncTransforms();
    }
}
