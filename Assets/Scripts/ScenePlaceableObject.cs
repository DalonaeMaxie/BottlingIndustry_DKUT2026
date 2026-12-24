using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.XR;

[RequireComponent(typeof(Rigidbody))]
public sealed class ScenePlaceableObject : MonoBehaviour
{
    private Rigidbody body;
    private Camera dragCamera;
    private Plane dragPlane;
    private Vector3 grabOffset;
    private Vector3 startPosition;
    private Quaternion startRotation;
    private bool startIsKinematic;
    private bool startUseGravity;
    private bool hasStartingPose;
    private bool draggingWithMouse;
    private bool uprightOnMouseClick;
    private GameObject xrPickupPrompt;
    private const float UprightDotThreshold = 0.85f;

    private void Awake()
    {
        CaptureStartingPoseIfNeeded();

        if (GetComponent<Collider>() == null)
        {
            Renderer targetRenderer = GetComponentInChildren<Renderer>();
            if (targetRenderer != null)
            {
                BoxCollider collider = gameObject.AddComponent<BoxCollider>();
                collider.center = transform.InverseTransformPoint(targetRenderer.bounds.center);
                Vector3 scale = transform.lossyScale;
                Vector3 boundsSize = targetRenderer.bounds.size;
                collider.size = new Vector3(
                    boundsSize.x / Mathf.Max(0.0001f, Mathf.Abs(scale.x)),
                    boundsSize.y / Mathf.Max(0.0001f, Mathf.Abs(scale.y)),
                    boundsSize.z / Mathf.Max(0.0001f, Mathf.Abs(scale.z)));
            }
            else
            {
                Debug.LogWarning($"[ScenePlaceableObject] '{name}' has no collider or renderer and cannot be picked up.", this);
            }
        }

        Type xrGrabType = Type.GetType(
            "UnityEngine.XR.Interaction.Toolkit.Interactables.XRGrabInteractable, Unity.XR.Interaction.Toolkit");
        if (xrGrabType == null || !typeof(Component).IsAssignableFrom(xrGrabType))
        {
            Debug.LogError("[ScenePlaceableObject] XR Grab Interactable was not found. The XRI package is required for VR pickup.", this);
            return;
        }

        Component xrGrab = GetComponent(xrGrabType);
        if (xrGrab == null)
            xrGrab = gameObject.AddComponent(xrGrabType);

        RegisterXrSelectHandler(xrGrab);
        CreateXrPickupPrompt();
    }

    internal void CaptureStartingPoseIfNeeded()
    {
        if (hasStartingPose)
            return;

        body = GetComponent<Rigidbody>();
        startPosition = transform.position;
        startRotation = transform.rotation;
        startIsKinematic = body.isKinematic;
        startUseGravity = body.useGravity;
        hasStartingPose = true;
    }

    private void LateUpdate()
    {
        if (xrPickupPrompt == null)
            return;

        bool showPrompt = XRSettings.isDeviceActive && SessionRoleSelectionView.ShouldShowBottlePickup && IsFallen();
        xrPickupPrompt.SetActive(showPrompt);
        if (!showPrompt)
            return;

        Bounds bounds = GetWorldBounds();
        xrPickupPrompt.transform.position = bounds.center + Vector3.up * (bounds.extents.y + 0.12f);
        Camera viewCamera = Camera.main;
        if (viewCamera != null)
            xrPickupPrompt.transform.rotation = Quaternion.LookRotation(viewCamera.transform.forward, viewCamera.transform.up);
    }

    private void OnMouseDown()
    {
        if (XRSettings.isDeviceActive || !SessionRoleSelectionView.ShouldShowBottlePickup || GUIUtility.hotControl != 0)
            return;

        if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject())
            return;

        if (IsFallen())
        {
            uprightOnMouseClick = true;
            return;
        }

        dragCamera = Camera.main;
        if (dragCamera == null)
        {
            Debug.LogWarning("[ScenePlaceableObject] Cannot drag object because there is no MainCamera.", this);
            return;
        }

        Ray ray = dragCamera.ScreenPointToRay(Input.mousePosition);
        dragPlane = new Plane(dragCamera.transform.forward, transform.position);
        if (!dragPlane.Raycast(ray, out float distance))
            return;

        grabOffset = transform.position - ray.GetPoint(distance);
        draggingWithMouse = true;
        if (!body.isKinematic)
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
        }
        body.isKinematic = true;
        body.useGravity = false;
    }

    private void OnMouseDrag()
    {
        if (!draggingWithMouse || dragCamera == null)
            return;

        Ray ray = dragCamera.ScreenPointToRay(Input.mousePosition);
        if (dragPlane.Raycast(ray, out float distance))
        {
            Vector3 targetPosition = ray.GetPoint(distance) + grabOffset;
            transform.position = targetPosition;
            body.position = targetPosition;
        }
    }

    private void OnMouseUp()
    {
        if (uprightOnMouseClick)
        {
            uprightOnMouseClick = false;
            MakeUpright();
            return;
        }

        if (!draggingWithMouse)
            return;

        draggingWithMouse = false;
        body.isKinematic = startIsKinematic;
        body.useGravity = startUseGravity;
        if (!body.isKinematic)
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
        }
    }

    private void OnGUI()
    {
        if (XRSettings.isDeviceActive || !SessionRoleSelectionView.ShouldShowBottlePickup || !IsFallen())
            return;

        Camera viewCamera = Camera.main;
        if (viewCamera == null)
            return;

        Bounds bounds = GetWorldBounds();
        Vector3 screenPoint = viewCamera.WorldToScreenPoint(bounds.center + Vector3.up * (bounds.extents.y + 0.12f));
        if (screenPoint.z <= 0f)
            return;

        const float buttonWidth = 136f;
        const float buttonHeight = 28f;
        Rect buttonRect = new Rect(screenPoint.x - buttonWidth * 0.5f,
            Screen.height - screenPoint.y - buttonHeight * 0.5f, buttonWidth, buttonHeight);
        GUI.depth = -5;
        if (GUI.Button(buttonRect, "Pick up bottle"))
            MakeUpright();
    }

    private void RegisterXrSelectHandler(Component interactable)
    {
        var selectEnteredProperty = interactable.GetType().GetProperty("selectEntered");
        object selectEnteredEvent = selectEnteredProperty?.GetValue(interactable);
        var addListenerMethod = selectEnteredEvent?.GetType().GetMethod("AddListener");
        if (addListenerMethod == null)
        {
            Debug.LogWarning($"[ScenePlaceableObject] Could not register VR pickup handling for '{name}'.", this);
            return;
        }

        Type listenerType = addListenerMethod.GetParameters()[0].ParameterType;
        var invokeMethod = listenerType.GetMethod("Invoke");
        var callback = GetType().GetMethod(nameof(OnXrSelectEntered),
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        if (invokeMethod == null || callback == null)
        {
            Debug.LogWarning($"[ScenePlaceableObject] Could not register VR pickup handling for '{name}'.", this);
            return;
        }

        var listenerParameter = System.Linq.Expressions.Expression.Parameter(invokeMethod.GetParameters()[0].ParameterType);
        var callbackBody = System.Linq.Expressions.Expression.Call(
            System.Linq.Expressions.Expression.Constant(this), callback,
            System.Linq.Expressions.Expression.Convert(listenerParameter, typeof(object)));
        Delegate listener = System.Linq.Expressions.Expression.Lambda(listenerType, callbackBody, listenerParameter).Compile();
        addListenerMethod.Invoke(selectEnteredEvent, new object[] { listener });
    }

    private void CreateXrPickupPrompt()
    {
        var promptObject = new GameObject("XR Pickup Prompt");
        promptObject.transform.SetParent(transform, false);
        promptObject.SetActive(false);

        var collider = promptObject.AddComponent<BoxCollider>();
        collider.size = new Vector3(0.65f, 0.14f, 0.08f);

        TextMesh label = promptObject.AddComponent<TextMesh>();
        label.text = "PICK UP BOTTLE";
        label.anchor = TextAnchor.MiddleCenter;
        label.alignment = TextAlignment.Center;
        label.fontSize = 48;
        label.characterSize = 0.006f;
        label.color = new Color(1f, 0.85f, 0.2f);

        Type simpleInteractableType = Type.GetType(
            "UnityEngine.XR.Interaction.Toolkit.Interactables.XRSimpleInteractable, Unity.XR.Interaction.Toolkit");
        if (simpleInteractableType == null || !typeof(Component).IsAssignableFrom(simpleInteractableType))
        {
            Destroy(promptObject);
            Debug.LogError("[ScenePlaceableObject] XR Simple Interactable was not found; the VR pickup prompt cannot be selected.", this);
            return;
        }

        Component promptInteractable = promptObject.AddComponent(simpleInteractableType);
        RegisterXrSelectHandler(promptInteractable);
        xrPickupPrompt = promptObject;
    }

    private void OnXrSelectEntered(object args)
    {
        if (SessionRoleSelectionView.ShouldShowBottlePickup && IsFallen())
            MakeUpright();
    }

    private bool IsFallen()
    {
        if (TryGetBottleLongitudinalAxis(out Vector3 bottleAxis))
            return Mathf.Abs(Vector3.Dot(bottleAxis, Vector3.up)) < UprightDotThreshold;

        Bounds bounds = GetWorldBounds();
        float horizontalExtent = Mathf.Max(bounds.extents.x, bounds.extents.z);
        return bounds.extents.y < horizontalExtent * UprightDotThreshold;
    }

    private bool TryGetBottleLongitudinalAxis(out Vector3 worldAxis)
    {
        Renderer[] renderers = GetComponentsInChildren<Renderer>();
        Renderer longestRenderer = null;
        Vector3 longestLocalAxis = Vector3.up;
        float longestWorldLength = 0f;

        foreach (Renderer renderer in renderers)
        {
            if (xrPickupPrompt != null && renderer.transform.IsChildOf(xrPickupPrompt.transform))
                continue;

            Bounds localBounds = renderer.localBounds;
            Vector3 size = localBounds.size;
            Vector3 localAxis;
            float localLength;
            if (size.x >= size.y && size.x >= size.z)
            {
                localAxis = Vector3.right;
                localLength = size.x;
            }
            else if (size.y >= size.z)
            {
                localAxis = Vector3.up;
                localLength = size.y;
            }
            else
            {
                localAxis = Vector3.forward;
                localLength = size.z;
            }

            float worldLength = renderer.transform.TransformVector(localAxis * localLength).magnitude;
            if (worldLength > longestWorldLength)
            {
                longestWorldLength = worldLength;
                longestRenderer = renderer;
                longestLocalAxis = localAxis;
            }
        }

        if (longestRenderer == null || longestWorldLength <= 0.0001f)
        {
            worldAxis = Vector3.zero;
            return false;
        }

        worldAxis = longestRenderer.transform.TransformDirection(longestLocalAxis).normalized;
        return true;
    }

    private Bounds GetWorldBounds()
    {
        Renderer[] renderers = GetComponentsInChildren<Renderer>();
        Bounds bounds = new Bounds(transform.position, Vector3.one * 0.1f);
        bool hasBounds = false;
        foreach (Renderer renderer in renderers)
        {
            if (xrPickupPrompt != null && renderer.transform.IsChildOf(xrPickupPrompt.transform))
                continue;

            if (!hasBounds)
            {
                bounds = renderer.bounds;
                hasBounds = true;
            }
            else
            {
                bounds.Encapsulate(renderer.bounds);
            }
        }
        return bounds;
    }

    private void MakeUpright()
    {
        if (body == null)
            CaptureStartingPoseIfNeeded();

        if (!TryGetBottleLongitudinalAxis(out Vector3 bottleAxis))
            bottleAxis = transform.up;

        Bounds before = GetWorldBounds();
        Quaternion uprightRotation = Quaternion.FromToRotation(bottleAxis, Vector3.up) * transform.rotation;

        if (!body.isKinematic)
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
        }

        body.isKinematic = true;
        body.useGravity = false;
        transform.rotation = uprightRotation;
        body.rotation = uprightRotation;
        Physics.SyncTransforms();

        Bounds after = GetWorldBounds();
        transform.position += Vector3.up * (before.min.y - after.min.y);
        body.position = transform.position;
        Physics.SyncTransforms();

        body.isKinematic = startIsKinematic;
        body.useGravity = startUseGravity;
        if (!body.isKinematic)
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
            body.WakeUp();
        }
    }

    public void ResetToStartingPose()
    {
        CaptureStartingPoseIfNeeded();
        draggingWithMouse = false;
        uprightOnMouseClick = false;
        dragCamera = null;

        if (!body.isKinematic)
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
        }

        body.isKinematic = true;
        transform.SetPositionAndRotation(startPosition, startRotation);
        body.position = startPosition;
        body.rotation = startRotation;
        Physics.SyncTransforms();

        body.isKinematic = startIsKinematic;
        body.useGravity = startUseGravity;
        if (!body.isKinematic)
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
            body.Sleep();
        }
    }
}