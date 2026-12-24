using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif
using realvirtual;

[RequireComponent(typeof(Collider))]
public class CADButtonInput : MonoBehaviour
{
    [Header("PLC Input Signal (%I)")]
    public PLCInputBool stateSignal;

    [Header("Button Behavior")]
    public bool toggle = false;
    public bool activeOnStart = false;
    public float pulseDuration = 0.5f;

    private bool _currentState;
    private float _releaseTime;
    private XRSimpleInteractable _xrInteractable;

    private void Awake()
    {
        _xrInteractable = GetComponent<XRSimpleInteractable>();
        if (_xrInteractable == null)
            _xrInteractable = gameObject.AddComponent<XRSimpleInteractable>();

        _xrInteractable.selectEntered.AddListener(OnXRSelectEntered);
    }

    private void Start()
    {
        _currentState = activeOnStart;
        SetState(_currentState);

        if (stateSignal == null)
            Debug.LogError($"[{nameof(CADButtonInput)}] No PLC input signal is assigned to '{name}'.", this);
    }

    private void Update()
    {
        if (!toggle && _currentState && Time.unscaledTime >= _releaseTime)
            SetState(false);

        HandleDesktopPress();
    }

    private void HandleDesktopPress()
    {
        if (XRSettings.isDeviceActive || DesktopSceneNavigation.IsSettingsOpen || DesktopSceneNavigation.IsExternalOverlayOpen)
            return;

        Vector2 pointerPosition;
        bool pressed;
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse != null)
        {
            pointerPosition = mouse.position.ReadValue();
            pressed = mouse.leftButton.wasPressedThisFrame;
        }
        else
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        {
            pointerPosition = Input.mousePosition;
            pressed = Input.GetMouseButtonDown(0);
        }
#else
        {
            return;
        }
#endif

        if (!pressed || (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject()))
            return;

        Camera inputCamera = GetDesktopCamera();
        if (inputCamera == null)
            return;

        Ray ray = inputCamera.ScreenPointToRay(pointerPosition);
        if (!Physics.Raycast(ray, out RaycastHit hit, inputCamera.farClipPlane, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            return;

        CADButtonInput hitButton = hit.collider.GetComponentInParent<CADButtonInput>();
        if (hitButton == this)
            Press();
    }

    private static Camera GetDesktopCamera()
    {
        Camera bestCamera = Camera.main;
        float bestDepth = bestCamera != null ? bestCamera.depth : float.MinValue;
        Camera[] cameras = Camera.allCameras;
        for (int i = 0; i < cameras.Length; i++)
        {
            Camera candidate = cameras[i];
            if (candidate == null || !candidate.isActiveAndEnabled || candidate.targetTexture != null || candidate.targetDisplay != 0)
                continue;
            if (candidate.depth > bestDepth)
            {
                bestCamera = candidate;
                bestDepth = candidate.depth;
            }
        }
        return bestCamera;
    }

    public void Press()
    {
        if (toggle)
        {
            SetState(!_currentState);
        }
        else
        {
            SetState(true);
            _releaseTime = Time.unscaledTime + Mathf.Max(0f, pulseDuration);
        }
    }

    private void OnXRSelectEntered(SelectEnterEventArgs args)
    {
        Press();
    }

    private void SetState(bool value)
    {
        _currentState = value;
        if (stateSignal != null)
            stateSignal.SetValue(value);
    }

    private void OnDisable()
    {
        if (!toggle && _currentState)
            SetState(false);
    }

    private void OnDestroy()
    {
        if (_xrInteractable != null)
            _xrInteractable.selectEntered.RemoveListener(OnXRSelectEntered);
    }
}
