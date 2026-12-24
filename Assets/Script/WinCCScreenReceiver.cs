using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.XR;
using XRInputDevice = UnityEngine.XR.InputDevice;
using XRCommonUsages = UnityEngine.XR.CommonUsages;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using Debug = UnityEngine.Debug;

/// <summary>
/// Receives live Siemens WinCC HMI frames from Windows shared memory, renders them onto a 3D panel mesh
/// with a virtual on-screen cursor reticle, and forwards single clicks, double-clicks, and sustained
/// long presses in both Windowed and Fullscreen player modes to WinCC Runtime.
/// </summary>
public class WinCCScreenReceiver : MonoBehaviour
{
    public enum ImageRotation
    {
        Auto,
        None,
        Clockwise90,
        HalfTurn,
        CounterClockwise90
    }

    [Header("Shared Memory Name")]
    [Tooltip("Name of the shared-memory region published by the WinCC frame producer.")]
    public string shmName = "PLCSimUnity_SharedMemory";

    [Header("Target Renderer & Camera")]
    [Tooltip("Renderer whose mesh defines the physical bounds of the 3D HMI display panel.")]
    public Renderer screenRenderer;
    [Tooltip("Optional: Assign your Desktop camera explicitly if XR Origin holds MainCamera.")]
    public Camera raycastCamera;

    [Header("Screen Resolution")]
    public int textureWidth = 1920;
    public int textureHeight = 1080;
    public ImageRotation imageRotation = ImageRotation.HalfTurn;

    [Header("Virtual HMI Cursor")]
    [Tooltip("Show a virtual cursor dot on the 3D WinCC screen when hovering or clicking.")]
    public bool showVirtualCursor = true;
    [Range(0.003f, 0.05f)] public float cursorSize = 0.012f;
    public Color cursorIdleColor = new Color(0f, 0.85f, 1f, 0.9f);
    public Color cursorClickColor = new Color(1f, 0.3f, 0.1f, 1f);
    public Color cursorLongPressColor = new Color(0.2f, 1f, 0.4f, 1f);

    [Header("WinCC Runtime Input")]
    public bool forwardMouseClicksToRuntime = true;
    public bool enableXrInteraction = true;
    public string runtimeProcessName = "HmiRTm";
    public string runtimeWindowTitleContains = string.Empty;
    public bool blockClicksThroughUnityUI = false;
    public bool debugClickLogs = true;

    [Header("Click, Double-Click & Long-Press Timing")]
    [Tooltip("Delay after focusing WinCC and moving cursor before injecting LEFTDOWN so WinCC registers hover.")]
    [Range(0.01f, 0.08f)] public float hoverSettleDelay = 0.025f;
    [Tooltip("Delay after LEFTDOWN/LEFTUP before restoring the OS cursor so WinCC finishes processing the event.")]
    [Range(0.01f, 0.06f)] public float clickSettleDelay = 0.02f;
    [Tooltip("Keep the OS cursor positioned over the WinCC button while holding a long press.")]
    public bool keepCursorOnWinCCWhileHolding = true;
    [Tooltip("Max time in seconds between two clicks to snap coordinates and trigger a WinCC double-click.")]
    [Range(0.15f, 0.8f)] public float doubleClickMaxInterval = 0.45f;
    [Tooltip("Max desktop pixel drift allowed between two clicks to still count as a double-click.")]
    [Range(2, 30)] public int doubleClickPixelSnapRadius = 12;
    [Tooltip("Hold duration in seconds before the virtual cursor indicates an active long press.")]
    [Range(0.15f, 1.5f)] public float longPressVisualThreshold = 0.35f;

    [Header("HMI Alignment & Offset Calibration")]
    public bool captureIncludesTitleBar = true;
    [Range(-0.15f, 0.15f)] public float fineOffsetX = 0f;
    [Range(-0.15f, 0.15f)] public float fineOffsetY = 0f;
    [Range(0f, 0.5f)] public float hmiLeftMargin = 0f;
    [Range(0.5f, 1f)] public float hmiRightMargin = 1f;
    [Range(0f, 0.5f)] public float hmiTopMargin = 0f;
    [Range(0.5f, 1f)] public float hmiBottomMargin = 1f;
    public bool invertHorizontalAxis = false;
    public bool invertVerticalAxis = false;

    // Shared memory resources
    private MemoryMappedFile _mmf;
    private MemoryMappedViewAccessor _view;
    private Texture2D _screenTexture;
    private byte[] _pixelBuffer;
    private int _lastFrameSequence = -1;
    private int _staleFrameCount = 0;

    public Texture ScreenTexture => _screenTexture;
    public bool IsReceivingFrames => _lastFrameSequence >= 0 && _staleFrameCount < MaxStaleFramesBeforeReconnect;

    // Generated overlay quad, collider, material, and virtual cursor
    private GameObject _screenOverlay;
    private Mesh _overlayMesh;
    private MeshCollider _screenCollider;
    private Material _overlayMaterial;
    private GameObject _virtualCursorObj;
    private Material _cursorMaterial;
    private float _appliedRotation;

    // Physical panel bounds in local space
    private Vector3 _panelLocalCenter;
    private Vector3 _panelLocalRightAxis;
    private Vector3 _panelLocalUpAxis;
    private float _panelLocalHalfWidth;
    private float _panelLocalHalfHeight;

    // Active press, long-press, and double-click state
    private bool _isHoldingPress;
    private bool _isXrHoldingPress;
    private bool _xrControllerPressActive;
    private XRInputDevice _xrControllerPressDevice;
    private bool _isPressRoutineRunning;
    private bool _pendingRelease;
    private float _pressStartTime;
    private float _lastClickTime = -10f;
    private IntPtr _pressedRuntimeWindow;
    private IntPtr _unityTopWindow;
    private IntPtr _savedUnityExStyle;
    private bool _hasAppliedClickThrough;
    private bool _savedCursorVisibility;
    private bool _hasSavedCursorPos;

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
    private POINT _savedCursorPos;
    private POINT _lastClickDesktopPt;
    private POINT _lastTargetDesktopPt;
    private Coroutine _pressCoroutine;
    private Coroutine _releaseCoroutine;
#endif

    private XRSimpleInteractable _xrInteractable;

    private const int StatusByteOffset = 64;
    private const int FrameSequenceOffset = 104;
    private const int FrameDataOffset = 256;
    private const int MaxStaleFramesBeforeReconnect = 180;

    private void Start()
    {
        // Prevent Unity from pausing Update() when WinCC temporarily receives input focus during clicks/holds
        Application.runInBackground = true;

#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        // Exclusive Fullscreen blocks desktop window hit-testing; Borderless Fullscreen looks identical and allows pass-through
        if (Screen.fullScreen && Screen.fullScreenMode == FullScreenMode.ExclusiveFullScreen)
            Screen.fullScreenMode = FullScreenMode.FullScreenWindow;
#endif

        if (screenRenderer == null)
            screenRenderer = GetComponent<Renderer>();

        if (textureWidth <= 0 || textureHeight <= 0)
        {
            Debug.LogError("[WinCCScreenReceiver] Texture dimensions must be positive.", this);
            enabled = false;
            return;
        }

        _screenTexture = new Texture2D(textureWidth, textureHeight, TextureFormat.BGRA32, false)
        {
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };
        _pixelBuffer = new byte[textureWidth * textureHeight * 4];

        if (screenRenderer == null)
            Debug.LogError("[WinCCScreenReceiver] Assign the display panel Renderer.", this);
        else
            ConfigureScreenSurface();

        ConnectSharedMemory();
    }

    private void ConfigureScreenSurface()
    {
        MeshFilter meshFilter = screenRenderer.GetComponent<MeshFilter>();
        if (meshFilter == null || meshFilter.sharedMesh == null)
        {
            Debug.LogError("[WinCCScreenReceiver] The display Renderer needs a MeshFilter with a mesh.", this);
            return;
        }

        Bounds bounds = meshFilter.sharedMesh.bounds;
        Vector3 size = bounds.size;
        Transform panelTransform = screenRenderer.transform;

        float[] worldSizes = new float[3];
        for (int axis = 0; axis < 3; axis++)
            worldSizes[axis] = AxisComponent(size, axis) * panelTransform.TransformVector(AxisVector(axis)).magnitude;

        int normalAxis = 0;
        for (int axis = 1; axis < 3; axis++)
        {
            if (worldSizes[axis] < worldSizes[normalAxis])
                normalAxis = axis;
        }

        int firstPlaneAxis = (normalAxis + 1) % 3;
        int secondPlaneAxis = (normalAxis + 2) % 3;
        Vector3 firstDirection = panelTransform.TransformVector(AxisVector(firstPlaneAxis)).normalized;
        Vector3 secondDirection = panelTransform.TransformVector(AxisVector(secondPlaneAxis)).normalized;
        int verticalAxis = Mathf.Abs(Vector3.Dot(firstDirection, Vector3.up)) >= Mathf.Abs(Vector3.Dot(secondDirection, Vector3.up))
            ? firstPlaneAxis
            : secondPlaneAxis;
        int horizontalAxis = verticalAxis == firstPlaneAxis ? secondPlaneAxis : firstPlaneAxis;

        Vector3 horizontalDirection = panelTransform.TransformVector(AxisVector(horizontalAxis)).normalized;
        Vector3 verticalDirection = panelTransform.TransformVector(AxisVector(verticalAxis)).normalized;
        Vector3 planeNormal = Vector3.Cross(horizontalDirection, verticalDirection).normalized;
        Vector3 expectedRight = Vector3.ProjectOnPlane(Vector3.right, planeNormal).normalized;
        if (expectedRight.sqrMagnitude < 0.001f)
            expectedRight = Vector3.ProjectOnPlane(Vector3.forward, planeNormal).normalized;
        Vector3 expectedUp = Vector3.ProjectOnPlane(Vector3.up, planeNormal).normalized;
        float horizontalSign = Vector3.Dot(horizontalDirection, expectedRight) < 0f ? -1f : 1f;
        float verticalSign = expectedUp.sqrMagnitude > 0.001f && Vector3.Dot(verticalDirection, expectedUp) < 0f ? -1f : 1f;

        float panelWidth = worldSizes[horizontalAxis];
        float panelHeight = worldSizes[verticalAxis];
        if (panelWidth <= 0f || panelHeight <= 0f)
        {
            Debug.LogError("[WinCCScreenReceiver] Could not determine the panel's display plane.", this);
            return;
        }

        _appliedRotation = ResolveRotation(panelWidth / panelHeight);
        float localWidth = panelWidth / panelTransform.TransformVector(AxisVector(horizontalAxis)).magnitude;
        float localHeight = panelHeight / panelTransform.TransformVector(AxisVector(verticalAxis)).magnitude;

        Vector3 localCenter = bounds.center;
        Vector3 worldAxisNormal = panelTransform.TransformVector(AxisVector(normalAxis)).normalized;
        Vector3 worldCenter = panelTransform.TransformPoint(bounds.center);
        Camera viewCamera = GetActiveCamera();
        Vector3 viewDirection = viewCamera != null
            ? viewCamera.transform.position - worldCenter
            : panelTransform.forward;
        float faceSign = Vector3.Dot(worldAxisNormal, viewDirection) >= 0f ? 1f : -1f;
        localCenter[normalAxis] += faceSign * (AxisComponent(size, normalAxis) * 0.5f + 0.002f);

        Vector3 horizontal = AxisVector(horizontalAxis) * horizontalSign * (localWidth * 0.5f);
        Vector3 vertical = AxisVector(verticalAxis) * verticalSign * (localHeight * 0.5f);

        _panelLocalCenter = localCenter;
        _panelLocalRightAxis = horizontal.normalized;
        _panelLocalUpAxis = vertical.normalized;
        _panelLocalHalfWidth = horizontal.magnitude;
        _panelLocalHalfHeight = vertical.magnitude;

        Vector3[] vertices =
        {
            localCenter - horizontal - vertical,
            localCenter + horizontal - vertical,
            localCenter + horizontal + vertical,
            localCenter - horizontal + vertical
        };

        Vector2[] uvs = { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
        for (int i = 0; i < uvs.Length; i++)
        {
            Vector2 uv = uvs[i];
            if (_appliedRotation == 1f)
                uv = new Vector2(uv.y, 1f - uv.x);
            else if (_appliedRotation == 2f)
                uv = Vector2.one - uv;
            else if (_appliedRotation == 3f)
                uv = new Vector2(1f - uv.y, uv.x);
            uvs[i] = uv;
        }

        _overlayMesh = new Mesh { name = "WinCC Screen Overlay" };
        _overlayMesh.vertices = vertices;
        _overlayMesh.uv = uvs;
        bool reverseWinding = Vector3.Dot(Vector3.Cross(horizontalDirection * horizontalSign, verticalDirection * verticalSign), viewDirection) < 0f;
        _overlayMesh.triangles = reverseWinding
            ? new[] { 0, 2, 1, 0, 3, 2 }
            : new[] { 0, 1, 2, 0, 2, 3 };
        _overlayMesh.RecalculateBounds();
        _overlayMesh.RecalculateNormals();

        _screenOverlay = new GameObject("WinCC Screen Overlay");
        _screenOverlay.transform.SetParent(panelTransform, false);
        _screenOverlay.AddComponent<MeshFilter>().sharedMesh = _overlayMesh;

        MeshRenderer overlayRenderer = _screenOverlay.AddComponent<MeshRenderer>();
        overlayRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        overlayRenderer.receiveShadows = false;
        overlayRenderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
        overlayRenderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;

        _screenCollider = _screenOverlay.AddComponent<MeshCollider>();
        _screenCollider.sharedMesh = _overlayMesh;

        Shader unlitShader = Shader.Find("Universal Render Pipeline/Unlit");
        if (unlitShader == null)
            unlitShader = Shader.Find("Unlit/Texture");
        if (unlitShader != null)
        {
            _overlayMaterial = new Material(unlitShader) { name = "WinCC Screen (Runtime)" };
            _overlayMaterial.mainTexture = _screenTexture;
            _overlayMaterial.color = Color.white;
            overlayRenderer.sharedMaterial = _overlayMaterial;
        }

        CreateVirtualCursor(unlitShader);
        ConfigureXrInteractable();
    }

    private void CreateVirtualCursor(Shader unlitShader)
    {
        _virtualCursorObj = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        _virtualCursorObj.name = "WinCC Virtual Cursor";
        Destroy(_virtualCursorObj.GetComponent<Collider>());

        MeshRenderer cursorRenderer = _virtualCursorObj.GetComponent<MeshRenderer>();
        cursorRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        cursorRenderer.receiveShadows = false;

        Shader shader = unlitShader != null ? unlitShader : Shader.Find("Unlit/Color");
        if (shader != null)
        {
            _cursorMaterial = new Material(shader) { color = cursorIdleColor };
            cursorRenderer.sharedMaterial = _cursorMaterial;
        }

        _virtualCursorObj.transform.localScale = Vector3.one * cursorSize;
        _virtualCursorObj.SetActive(false);
    }

    private void UpdateVirtualCursor(bool visible, Vector3 worldHitPoint, bool isClicking)
    {
        if (_virtualCursorObj == null)
            return;

        if (!showVirtualCursor || !visible || screenRenderer == null)
        {
            if (_virtualCursorObj.activeSelf)
                _virtualCursorObj.SetActive(false);
            return;
        }

        if (!_virtualCursorObj.activeSelf)
            _virtualCursorObj.SetActive(true);

        Vector3 worldRight = screenRenderer.transform.TransformVector(_panelLocalRightAxis).normalized;
        Vector3 worldUp = screenRenderer.transform.TransformVector(_panelLocalUpAxis).normalized;
        Vector3 normal = Vector3.Cross(worldRight, worldUp).normalized;
        Camera cam = GetActiveCamera();
        if (cam != null && Vector3.Dot(normal, cam.transform.position - worldHitPoint) < 0f)
            normal = -normal;

        _virtualCursorObj.transform.position = worldHitPoint + normal * 0.003f;

        bool isLongPressing = _isHoldingPress && (Time.unscaledTime - _pressStartTime >= longPressVisualThreshold);
        float scaleMultiplier = isLongPressing ? 1.35f : (isClicking ? 1.15f : 1.0f);
        _virtualCursorObj.transform.localScale = Vector3.one * (cursorSize * scaleMultiplier);

        if (_cursorMaterial != null)
        {
            if (isLongPressing)
                _cursorMaterial.color = cursorLongPressColor;
            else if (isClicking)
                _cursorMaterial.color = cursorClickColor;
            else
                _cursorMaterial.color = cursorIdleColor;
        }
    }

    private void ConfigureXrInteractable()
    {
        if (!enableXrInteraction || !XRSettings.isDeviceActive || _screenOverlay == null || _xrInteractable != null)
            return;

        _xrInteractable = _screenOverlay.AddComponent<XRSimpleInteractable>();
        _xrInteractable.colliders.Add(_screenCollider);
        _xrInteractable.selectEntered.AddListener(HandleXrSelectEntered);
        _xrInteractable.selectExited.AddListener(HandleXrSelectExited);
    }

    private void RemoveXrInteractable()
    {
        if (_xrInteractable == null)
            return;

        _xrInteractable.selectEntered.RemoveListener(HandleXrSelectEntered);
        _xrInteractable.selectExited.RemoveListener(HandleXrSelectExited);
        Destroy(_xrInteractable);
        _xrInteractable = null;

        if (_isXrHoldingPress)
        {
            UpdateVirtualCursor(false, Vector3.zero, false);
            OnXrPressUp();
        }
    }

    private void HandleXrSelectEntered(SelectEnterEventArgs args)
    {
        if (!XRSettings.isDeviceActive || !forwardMouseClicksToRuntime || !enableXrInteraction)
            return;

        Vector3 hitWorldPoint = _screenOverlay.transform.position;

        if (args.interactorObject is XRRayInteractor rayInteractor &&
            rayInteractor.TryGetCurrent3DRaycastHit(out RaycastHit rayHit))
        {
            hitWorldPoint = rayHit.point;
        }
        else if (args.interactorObject != null)
        {
            Transform attachTransform = args.interactorObject.GetAttachTransform(_xrInteractable);
            hitWorldPoint = _screenCollider.ClosestPoint(attachTransform.position);
        }

        UpdateVirtualCursor(true, hitWorldPoint, true);
        OnXrPressDown(hitWorldPoint);
    }

    private void HandleXrSelectExited(SelectExitEventArgs args)
    {
        if (_isXrHoldingPress)
        {
            UpdateVirtualCursor(false, Vector3.zero, false);
            OnXrPressUp();
        }
    }

    public void OnXrPressDown(Vector3 worldHitPoint)
    {
        if (!forwardMouseClicksToRuntime || _isHoldingPress || _isPressRoutineRunning)
            return;

        if (TryWorldPointToNormalized(worldHitPoint, out Vector2 topLeftNorm))
        {
            _isXrHoldingPress = true;
            StartHardwarePress(topLeftNorm);
        }
    }

    public void OnXrPressUp()
    {
        if (!_isHoldingPress && !_isPressRoutineRunning)
            return;

        _isXrHoldingPress = false;
        ReleaseHardwarePress();
    }

    private float ResolveRotation(float panelAspect)
    {
        if (imageRotation == ImageRotation.Auto)
            return panelAspect < 1f ? 1f : 0f;

        switch (imageRotation)
        {
            case ImageRotation.Clockwise90: return 1f;
            case ImageRotation.HalfTurn: return 2f;
            case ImageRotation.CounterClockwise90: return 3f;
            default: return 0f;
        }
    }

    private static Vector3 AxisVector(int axis) => axis == 0 ? Vector3.right : (axis == 1 ? Vector3.up : Vector3.forward);
    private static float AxisComponent(Vector3 value, int axis) => axis == 0 ? value.x : (axis == 1 ? value.y : value.z);

    private void ConnectSharedMemory()
    {
        try
        {
            _mmf = MemoryMappedFile.OpenExisting(shmName);
            _view = _mmf.CreateViewAccessor();
            _lastFrameSequence = -1;
            _staleFrameCount = 0;
            Debug.Log("[WinCCScreenReceiver] Connected to Shared Memory!");
        }
        catch
        {
            // Auto-retry in Update
        }
    }

    private void DisconnectSharedMemory()
    {
        _view?.Dispose();
        _view = null;
        _mmf?.Dispose();
        _mmf = null;
        _lastFrameSequence = -1;
        _staleFrameCount = 0;
    }

    private void Update()
    {
        if (XRSettings.isDeviceActive)
            ConfigureXrInteractable();
        else
            RemoveXrInteractable();

        HandlePointerInput();

        if (_view == null)
        {
            if (Time.frameCount % 60 == 0)
                ConnectSharedMemory();
            return;
        }

        try
        {
            byte status = _view.ReadByte(StatusByteOffset);
            int sequenceBefore = _view.ReadInt32(FrameSequenceOffset);
            Thread.MemoryBarrier();

            if (status != 3 || (sequenceBefore & 1) != 0 || sequenceBefore == _lastFrameSequence)
            {
                if (++_staleFrameCount >= MaxStaleFramesBeforeReconnect)
                {
                    DisconnectSharedMemory();
                    ConnectSharedMemory();
                }
                return;
            }

            _view.ReadArray(FrameDataOffset, _pixelBuffer, 0, _pixelBuffer.Length);
            Thread.MemoryBarrier();

            int sequenceAfter = _view.ReadInt32(FrameSequenceOffset);
            if (sequenceBefore != sequenceAfter || (sequenceAfter & 1) != 0)
                return;

            _screenTexture.LoadRawTextureData(_pixelBuffer);
            _screenTexture.Apply(false);
            _lastFrameSequence = sequenceAfter;
            _staleFrameCount = 0;
        }
        catch (Exception ex)
        {
            Debug.LogError($"[WinCCScreenReceiver] Frame update error: {ex.Message}");
            DisconnectSharedMemory();
        }
    }

    private void HandleXrControllerInput()
    {
        if (_xrControllerPressActive)
        {
            bool triggerHeld = _xrControllerPressDevice.isValid && IsControllerTriggerPressed(_xrControllerPressDevice);
            if (!triggerHeld)
            {
                _xrControllerPressActive = false;
                _isXrHoldingPress = false;
                OnXrPressUp();
            }
            return;
        }

        if (!XRSettings.isDeviceActive || !enableXrInteraction || !forwardMouseClicksToRuntime || _screenCollider == null)
            return;

        XRInputDevice leftController = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
        XRInputDevice rightController = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        if (TryGetControllerScreenHit(rightController, out RaycastHit hit, out bool rightTrigger) && rightTrigger)
        {
            BeginXrControllerPress(rightController, hit.point);
            return;
        }

        if (TryGetControllerScreenHit(leftController, out hit, out bool leftTrigger) && leftTrigger)
        {
            BeginXrControllerPress(leftController, hit.point);
            return;
        }

        bool hovering = TryGetControllerScreenHit(rightController, out hit, out _) ||
                        TryGetControllerScreenHit(leftController, out hit, out _);
        UpdateVirtualCursor(hovering, hovering ? hit.point : Vector3.zero, false);
    }

    private bool TryGetControllerScreenHit(XRInputDevice device, out RaycastHit hit, out bool triggerPressed)
    {
        hit = default;
        triggerPressed = false;
        Vector3 position = Vector3.zero;
        Quaternion rotation = Quaternion.identity;
        if (!device.isValid ||
            !device.TryGetFeatureValue(XRCommonUsages.devicePosition, out position) ||
            !device.TryGetFeatureValue(XRCommonUsages.deviceRotation, out rotation))
            return false;

        triggerPressed = IsControllerTriggerPressed(device);
        return _screenCollider.Raycast(new Ray(position, rotation * Vector3.forward), out hit, 20f);
    }

    private static bool IsControllerTriggerPressed(XRInputDevice device)
    {
        if (device.TryGetFeatureValue(XRCommonUsages.triggerButton, out bool buttonPressed))
            return buttonPressed;

        return device.TryGetFeatureValue(XRCommonUsages.trigger, out float triggerValue) && triggerValue >= 0.75f;
    }

    private void BeginXrControllerPress(XRInputDevice device, Vector3 hitPoint)
    {
        _xrControllerPressDevice = device;
        _xrControllerPressActive = true;
        _isXrHoldingPress = true;
        UpdateVirtualCursor(true, hitPoint, true);
        OnXrPressDown(hitPoint);
    }

    private void HandlePointerInput()
    {
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        // Safety guard: ensure Unity never stays click-through if no press/release sequence is active
        if (_hasAppliedClickThrough && !_isHoldingPress && !_isPressRoutineRunning && _releaseCoroutine == null)
            RestoreUnityCursorAndFocus();
#endif

        if (!forwardMouseClicksToRuntime)
        {
            if (_isHoldingPress || _isPressRoutineRunning)
                ForceImmediateRelease();
            UpdateVirtualCursor(false, Vector3.zero, false);
            return;
        }

        if (_isXrHoldingPress)
            return;

        bool isDesktopPressActive = _isHoldingPress || _isPressRoutineRunning;
        if (!TryGetLeftMouseState(isDesktopPressActive, out Vector2 mousePosition, out bool pressed, out bool held, out bool released))
        {
            if (isDesktopPressActive)
                ReleaseHardwarePress();
            UpdateVirtualCursor(false, Vector3.zero, false);
            return;
        }

        bool overUi = !isDesktopPressActive &&
                      blockClicksThroughUnityUI &&
                      EventSystem.current != null &&
                      EventSystem.current.IsPointerOverGameObject();

        Vector2 topLeftNorm = Vector2.zero;
        Vector3 worldHitPoint = Vector3.zero;
        bool isHoveringScreen = !overUi && !isDesktopPressActive && TryGetScreenHit(mousePosition, out topLeftNorm, out worldHitPoint);

        if (isHoveringScreen)
            UpdateVirtualCursor(true, worldHitPoint, pressed);
        else if (isDesktopPressActive && _virtualCursorObj != null && _virtualCursorObj.activeSelf)
            UpdateVirtualCursor(true, _virtualCursorObj.transform.position, true);
        else
            UpdateVirtualCursor(false, Vector3.zero, false);

        if (pressed && !isDesktopPressActive)
        {
            if (overUi)
            {
                if (debugClickLogs)
                    Debug.Log("[WinCCScreenReceiver] Desktop click blocked by Unity UI.", this);
                return;
            }

            if (isHoveringScreen)
            {
                if (debugClickLogs)
                    Debug.Log($"[WinCCScreenReceiver] Desktop click hit panel at ({topLeftNorm.x:F2}, {topLeftNorm.y:F2}).", this);

                StartHardwarePress(topLeftNorm);
            }
            else if (debugClickLogs)
            {
                Camera cam = GetActiveCamera();
                Debug.Log($"[WinCCScreenReceiver] Desktop click missed HMI collider using camera '{(cam != null ? cam.name : "NULL")}'.", this);
            }
        }

        if (isDesktopPressActive && (released || !held))
            ReleaseHardwarePress();
    }

    private bool TryGetScreenHit(Vector2 mousePosition, out Vector2 topLeftNormalized, out Vector3 worldHitPoint)
    {
        topLeftNormalized = Vector2.zero;
        worldHitPoint = Vector3.zero;
        Camera viewCamera = GetActiveCamera();
        if (screenRenderer == null || viewCamera == null ||
            _panelLocalHalfWidth <= 0f || _panelLocalHalfHeight <= 0f)
            return false;

        Ray ray = viewCamera.ScreenPointToRay(mousePosition);
        if (_screenCollider != null && _screenCollider.Raycast(ray, out RaycastHit hit, viewCamera.farClipPlane))
        {
            worldHitPoint = hit.point;
            return TryWorldPointToNormalized(worldHitPoint, out topLeftNormalized);
        }

        Vector3 worldRight = screenRenderer.transform.TransformVector(_panelLocalRightAxis);
        Vector3 worldUp = screenRenderer.transform.TransformVector(_panelLocalUpAxis);
        Vector3 worldNormal = Vector3.Cross(worldRight, worldUp);
        if (worldNormal.sqrMagnitude < 0.000001f)
            return false;

        Plane panelPlane = new Plane(worldNormal, screenRenderer.transform.TransformPoint(_panelLocalCenter));
        if (!panelPlane.Raycast(ray, out float distance) || distance < 0f)
            return false;

        worldHitPoint = ray.GetPoint(distance);
        Vector3 localHit = screenRenderer.transform.InverseTransformPoint(worldHitPoint) - _panelLocalCenter;
        float horizontal = Vector3.Dot(localHit, _panelLocalRightAxis) / _panelLocalHalfWidth;
        float vertical = Vector3.Dot(localHit, _panelLocalUpAxis) / _panelLocalHalfHeight;
        if (Mathf.Abs(horizontal) > 1f || Mathf.Abs(vertical) > 1f)
            return false;

        return TryWorldPointToNormalized(worldHitPoint, out topLeftNormalized);
    }

    private bool TryWorldPointToNormalized(Vector3 worldPoint, out Vector2 topLeftNormalized)
    {
        topLeftNormalized = Vector2.zero;
        if (screenRenderer == null || _panelLocalHalfWidth <= 0f || _panelLocalHalfHeight <= 0f)
            return false;

        Vector3 localHit = screenRenderer.transform.InverseTransformPoint(worldPoint) - _panelLocalCenter;
        float normFromLeft = Mathf.Clamp01((Vector3.Dot(localHit, _panelLocalRightAxis) / _panelLocalHalfWidth) * 0.5f + 0.5f);
        float normFromBottom = Mathf.Clamp01((Vector3.Dot(localHit, _panelLocalUpAxis) / _panelLocalHalfHeight) * 0.5f + 0.5f);

        Vector2 textureUv = new Vector2(normFromLeft, normFromBottom);
        if (_appliedRotation == 1f)
            textureUv = new Vector2(normFromBottom, 1f - normFromLeft);
        else if (_appliedRotation == 2f)
            textureUv = new Vector2(1f - normFromLeft, 1f - normFromBottom);
        else if (_appliedRotation == 3f)
            textureUv = new Vector2(1f - normFromBottom, normFromLeft);

        float u = invertHorizontalAxis ? 1f - textureUv.x : textureUv.x;
        float topLeftV = 1f - textureUv.y;
        float v = invertVerticalAxis ? 1f - topLeftV : topLeftV;

        topLeftNormalized = new Vector2(u, v);
        return true;
    }

    private Camera GetActiveCamera()
    {
        if (raycastCamera != null && raycastCamera.isActiveAndEnabled)
            return raycastCamera;

        Camera bestCam = null;
        float bestDepth = float.MinValue;

        foreach (Camera cam in Camera.allCameras)
        {
            if (!cam.isActiveAndEnabled || cam.targetTexture != null || cam.targetDisplay != 0)
                continue;

            if (cam.depth >= bestDepth)
            {
                bestDepth = cam.depth;
                bestCam = cam;
            }
        }

        if (bestCam != null)
            return bestCam;

        if (Camera.main != null && Camera.main.isActiveAndEnabled)
            return Camera.main;

        return null;
    }

    private static bool TryGetLeftMouseState(bool trackOsHoldState, out Vector2 position, out bool pressed, out bool held, out bool released)
    {
        position = Vector2.zero;
        pressed = false;
        held = false;
        released = false;

        bool gotDevice = false;

#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse != null)
        {
            position = mouse.position.ReadValue();
            pressed = mouse.leftButton.wasPressedThisFrame;
            held = mouse.leftButton.isPressed;
            released = mouse.leftButton.wasReleasedThisFrame;
            gotDevice = true;
        }
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        if (!gotDevice)
        {
            position = Input.mousePosition;
            pressed = Input.GetMouseButtonDown(0);
            held = Input.GetMouseButton(0);
            released = Input.GetMouseButtonUp(0);
            gotDevice = true;
        }
#endif

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        if (trackOsHoldState)
        {
            int primaryVk = GetSystemMetrics(SM_SWAPBUTTON) != 0 ? VkRightButton : VkLeftButton;
            bool osButtonDown = (GetAsyncKeyState(primaryVk) & 0x8000) != 0;
            pressed = false;
            held = osButtonDown;
            released = !osButtonDown;
            return true;
        }
#endif

        return gotDevice;
    }

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
    private void StartHardwarePress(Vector2 topLeftNormalized)
    {
        if (_releaseCoroutine != null)
        {
            StopCoroutine(_releaseCoroutine);
            _releaseCoroutine = null;
        }

        if (_pressCoroutine != null)
        {
            StopCoroutine(_pressCoroutine);
            _pressCoroutine = null;
        }

        _pendingRelease = false;
        _isPressRoutineRunning = true;
        _pressCoroutine = StartCoroutine(BeginHardwarePressRoutine(topLeftNormalized));
    }

    private IEnumerator BeginHardwarePressRoutine(Vector2 topLeftNormalized)
    {
        IntPtr runtimeWindow = FindBestRuntimeWindow();
        if (runtimeWindow == IntPtr.Zero)
        {
            Debug.LogWarning($"[WinCCScreenReceiver] No visible '{runtimeProcessName}' window found. Keep WinCC open (not minimized).", this);
            _isPressRoutineRunning = false;
            _isXrHoldingPress = false;
            _pressCoroutine = null;
            yield break;
        }

        if (!TryMapToDesktopScreenPoint(runtimeWindow, topLeftNormalized, out POINT targetPt))
        {
            _isPressRoutineRunning = false;
            _isXrHoldingPress = false;
            _pressCoroutine = null;
            yield break;
        }

        // Detect double-click and snap coordinates to the exact previous desktop pixel
        float now = Time.unscaledTime;
        float dt = now - _lastClickTime;
        int dx = Mathf.Abs(targetPt.X - _lastClickDesktopPt.X);
        int dy = Mathf.Abs(targetPt.Y - _lastClickDesktopPt.Y);
        bool isDoubleClick = (dt <= doubleClickMaxInterval) &&
                             (dx <= doubleClickPixelSnapRadius) &&
                             (dy <= doubleClickPixelSnapRadius);

        if (isDoubleClick)
        {
            targetPt = _lastClickDesktopPt;
            _lastClickTime = -10f;
        }
        else
        {
            _lastClickTime = now;
            _lastClickDesktopPt = targetPt;
        }

        if (!_hasSavedCursorPos)
        {
            IntPtr currentForeground = GetAncestor(GetForegroundWindow(), GaRoot);
            if (currentForeground != IntPtr.Zero)
                _unityTopWindow = currentForeground;

            GetCursorPos(out _savedCursorPos);
            _savedCursorVisibility = Cursor.visible;
            _hasSavedCursorPos = true;
        }

        Cursor.visible = false;
        ReleaseCapture();

        IntPtr rootRuntimeWindow = GetAncestor(runtimeWindow, GaRoot);
        if (rootRuntimeWindow == IntPtr.Zero)
            rootRuntimeWindow = runtimeWindow;

        // Make Unity's window click-through (while keeping it 100% opaque visually) so Fullscreen
        // mode passes SendInput hardware clicks straight through to WinCC underneath.
        EnableUnityClickThrough(rootRuntimeWindow);

        // Activate WinCC's top-level root window so WinCC processes the press as an active button hold
        ForceFocusWindow(rootRuntimeWindow);
        MoveAndSendHardwareMouse(targetPt.X, targetPt.Y, 0);

        yield return new WaitForSecondsRealtime(hoverSettleDelay);

        // Re-assert WinCC root focus right before LEFTDOWN so WinCC does not consume LEFTDOWN on WM_MOUSEACTIVATE
        ForceFocusWindow(rootRuntimeWindow);
        uint sent = MoveAndSendHardwareMouse(targetPt.X, targetPt.Y, MOUSEEVENTF_LEFTDOWN);
        if (sent == 0 && debugClickLogs)
            Debug.LogError($"[WinCCScreenReceiver] SendInput(LEFTDOWN) failed (error {Marshal.GetLastWin32Error()}). Ensure Unity and WinCC run at the same Administrator privilege level.", this);

        _pressedRuntimeWindow = rootRuntimeWindow;
        _lastTargetDesktopPt = targetPt;
        _pressStartTime = Time.unscaledTime;
        _isHoldingPress = true;
        _isPressRoutineRunning = false;
        _pressCoroutine = null;

        if (debugClickLogs)
        {
            string kind = isDoubleClick ? "DOUBLE-CLICK press" : "press";
            Debug.Log($"[WinCCScreenReceiver] Sent {kind} to WinCC at desktop ({targetPt.X}, {targetPt.Y}).", this);
        }

        if (_pendingRelease)
        {
            yield return new WaitForSecondsRealtime(clickSettleDelay);
            ReleaseHardwarePress();
            yield break;
        }

        if (!keepCursorOnWinCCWhileHolding)
        {
            yield return new WaitForSecondsRealtime(clickSettleDelay);
            if (_isHoldingPress && _hasSavedCursorPos)
                SetCursorPos(_savedCursorPos.X, _savedCursorPos.Y);
        }
    }

    private void ReleaseHardwarePress()
    {
        if (_isPressRoutineRunning && !_isHoldingPress)
        {
            _pendingRelease = true;
            return;
        }

        if (!_isHoldingPress)
            return;

        float heldDuration = Time.unscaledTime - _pressStartTime;

        if (_pressedRuntimeWindow != IntPtr.Zero)
        {
            ForceFocusWindow(_pressedRuntimeWindow);
            uint sent = MoveAndSendHardwareMouse(_lastTargetDesktopPt.X, _lastTargetDesktopPt.Y, MOUSEEVENTF_LEFTUP);
            if (sent == 0 && debugClickLogs)
                Debug.LogError($"[WinCCScreenReceiver] SendInput(LEFTUP) failed (error {Marshal.GetLastWin32Error()}).", this);
        }

        if (debugClickLogs && heldDuration >= longPressVisualThreshold)
            Debug.Log($"[WinCCScreenReceiver] Released LONG PRESS after {heldDuration:F2}s at desktop ({_lastTargetDesktopPt.X}, {_lastTargetDesktopPt.Y}).", this);

        _isHoldingPress = false;
        _isXrHoldingPress = false;
        _pendingRelease = false;
        _pressedRuntimeWindow = IntPtr.Zero;

        if (_releaseCoroutine != null)
            StopCoroutine(_releaseCoroutine);

        _releaseCoroutine = StartCoroutine(FinishReleaseRoutine());
    }

    private IEnumerator FinishReleaseRoutine()
    {
        yield return new WaitForSecondsRealtime(clickSettleDelay);

        RestoreUnityCursorAndFocus();
        _releaseCoroutine = null;
    }

    private void ForceImmediateRelease()
    {
        if (_pressCoroutine != null)
        {
            StopCoroutine(_pressCoroutine);
            _pressCoroutine = null;
        }

        if (_releaseCoroutine != null)
        {
            StopCoroutine(_releaseCoroutine);
            _releaseCoroutine = null;
        }

        if (_isHoldingPress && _pressedRuntimeWindow != IntPtr.Zero)
            MoveAndSendHardwareMouse(_lastTargetDesktopPt.X, _lastTargetDesktopPt.Y, MOUSEEVENTF_LEFTUP);

        _isHoldingPress = false;
        _isXrHoldingPress = false;
        _isPressRoutineRunning = false;
        _pendingRelease = false;
        _pressedRuntimeWindow = IntPtr.Zero;

        RestoreUnityCursorAndFocus();
    }

    /// <summary>
    /// Adds WS_EX_LAYERED | WS_EX_TRANSPARENT with alpha=255 to Unity's window so Unity stays 100% visible
    /// in Fullscreen mode while Windows hit-testing passes SendInput clicks directly through to WinCC.
    /// </summary>
    private void EnableUnityClickThrough(IntPtr rootRuntimeWindow)
    {
        if (_hasAppliedClickThrough || _unityTopWindow == IntPtr.Zero || _unityTopWindow == rootRuntimeWindow)
            return;

        _savedUnityExStyle = GetWindowLongPtr(_unityTopWindow, GwlExStyle);
        long transparentStyle = _savedUnityExStyle.ToInt64() | WsExLayered | WsExTransparent;
        SetWindowLongPtr(_unityTopWindow, GwlExStyle, new IntPtr(transparentStyle));
        SetLayeredWindowAttributes(_unityTopWindow, 0, 255, LwaAlpha);
        _hasAppliedClickThrough = true;
    }

    private void RestoreUnityCursorAndFocus()
    {
        if (_hasAppliedClickThrough && _unityTopWindow != IntPtr.Zero)
        {
            SetWindowLongPtr(_unityTopWindow, GwlExStyle, _savedUnityExStyle);
            _hasAppliedClickThrough = false;
        }

        if (_hasSavedCursorPos)
        {
            SetCursorPos(_savedCursorPos.X, _savedCursorPos.Y);
            Cursor.visible = _savedCursorVisibility;
            _hasSavedCursorPos = false;
        }

        if (_unityTopWindow != IntPtr.Zero)
        {
            ForceFocusWindow(_unityTopWindow);
            _unityTopWindow = IntPtr.Zero;
        }
    }

    private bool TryMapToDesktopScreenPoint(IntPtr runtimeWindow, Vector2 topLeftNormalized, out POINT desktopPt)
    {
        desktopPt = default;

        IntPtr previousDpiContext = SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        try
        {
            float calibratedX = Mathf.Clamp01(Mathf.Lerp(hmiLeftMargin, hmiRightMargin, Mathf.Clamp01(topLeftNormalized.x)) + fineOffsetX);
            float calibratedY = Mathf.Clamp01(Mathf.Lerp(hmiTopMargin, hmiBottomMargin, Mathf.Clamp01(topLeftNormalized.y)) + fineOffsetY);

            IntPtr rootWindow = GetAncestor(runtimeWindow, GaRoot);
            if (captureIncludesTitleBar && rootWindow != IntPtr.Zero && GetWindowRect(rootWindow, out Rect winRect))
            {
                int winWidth = winRect.Right - winRect.Left;
                int winHeight = winRect.Bottom - winRect.Top;
                if (winWidth > 0 && winHeight > 0)
                {
                    desktopPt = new POINT
                    {
                        X = winRect.Left + Mathf.RoundToInt(calibratedX * (winWidth - 1)),
                        Y = winRect.Top + Mathf.RoundToInt(calibratedY * (winHeight - 1))
                    };
                    return true;
                }
            }

            if (!GetClientRect(runtimeWindow, out Rect clientRect))
                return false;

            int clientWidth = clientRect.Right - clientRect.Left;
            int clientHeight = clientRect.Bottom - clientRect.Top;
            if (clientWidth <= 0 || clientHeight <= 0)
                return false;

            desktopPt = new POINT
            {
                X = Mathf.Clamp(Mathf.RoundToInt(calibratedX * (clientWidth - 1)), 0, clientWidth - 1),
                Y = Mathf.Clamp(Mathf.RoundToInt(calibratedY * (clientHeight - 1)), 0, clientHeight - 1)
            };
            return ClientToScreen(runtimeWindow, ref desktopPt);
        }
        finally
        {
            if (previousDpiContext != IntPtr.Zero)
                SetThreadDpiAwarenessContext(previousDpiContext);
        }
    }

    private static void ForceFocusWindow(IntPtr targetHwnd)
    {
        if (targetHwnd == IntPtr.Zero) return;
        IntPtr foregroundHwnd = GetForegroundWindow();
        if (foregroundHwnd == targetHwnd) return;

        uint currentThreadId = GetCurrentThreadId();
        uint foregroundThreadId = foregroundHwnd != IntPtr.Zero ? GetWindowThreadProcessId(foregroundHwnd, out _) : 0;
        uint targetThreadId = GetWindowThreadProcessId(targetHwnd, out _);

        bool attachedForeground = false;
        bool attachedTarget = false;

        if (foregroundThreadId != 0 && foregroundThreadId != currentThreadId)
            attachedForeground = AttachThreadInput(currentThreadId, foregroundThreadId, true);

        if (targetThreadId != 0 && targetThreadId != currentThreadId && targetThreadId != foregroundThreadId)
            attachedTarget = AttachThreadInput(currentThreadId, targetThreadId, true);

        SetForegroundWindow(targetHwnd);
        SetActiveWindow(targetHwnd);

        if (attachedTarget)
            AttachThreadInput(currentThreadId, targetThreadId, false);
        if (attachedForeground)
            AttachThreadInput(currentThreadId, foregroundThreadId, false);
    }

    private static uint MoveAndSendHardwareMouse(int desktopX, int desktopY, uint buttonFlags)
    {
        IntPtr previousDpiContext = SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        try
        {
            SetCursorPos(desktopX, desktopY);

            int vLeft = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int vTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int vWidth = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            int vHeight = GetSystemMetrics(SM_CYVIRTUALSCREEN);

            INPUT[] inputs = new INPUT[1];
            inputs[0].type = INPUT_MOUSE;

            if (vWidth > 1 && vHeight > 1)
            {
                inputs[0].mi.dx = Mathf.RoundToInt(((desktopX - vLeft) * 65535f) / (vWidth - 1));
                inputs[0].mi.dy = Mathf.RoundToInt(((desktopY - vTop) * 65535f) / (vHeight - 1));
                inputs[0].mi.dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK | buttonFlags;
            }
            else
            {
                inputs[0].mi.dwFlags = (buttonFlags == 0 ? MOUSEEVENTF_MOVE : buttonFlags);
            }

            return SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
        }
        finally
        {
            if (previousDpiContext != IntPtr.Zero)
                SetThreadDpiAwarenessContext(previousDpiContext);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public MOUSEINPUT mi; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    private const int VkLeftButton = 0x01;
    private const int VkRightButton = 0x02;
    private const int SM_SWAPBUTTON = 23;
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020L;
    private const long WsExLayered = 0x00080000L;
    private const uint LwaAlpha = 0x00000002;
    private const uint INPUT_MOUSE = 0;
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;
    private const uint GaRoot = 2;
    private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetClientRect(IntPtr hWnd, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr SetActiveWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern IntPtr GetWindowLong32(IntPtr hWnd, int nIndex);

    private static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : GetWindowLong32(hWnd, nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern IntPtr SetWindowLong32(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : SetWindowLong32(hWnd, nIndex, dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int X, int Y);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc enumProc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc enumProc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    private IntPtr FindBestRuntimeWindow()
    {
        string processName = string.IsNullOrWhiteSpace(runtimeProcessName) ? string.Empty : runtimeProcessName.Trim();
        if (processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            processName = processName.Substring(0, processName.Length - 4);
        if (string.IsNullOrEmpty(processName))
            return IntPtr.Zero;

        Process[] processes;
        try { processes = Process.GetProcessesByName(processName); }
        catch { return IntPtr.Zero; }

        var targetPids = new HashSet<uint>();
        foreach (Process p in processes)
        {
            try { targetPids.Add((uint)p.Id); }
            catch { }
            finally { p.Dispose(); }
        }

        if (targetPids.Count == 0)
            return IntPtr.Zero;

        IntPtr bestWindow = IntPtr.Zero;
        int bestArea = 0;

        EnumWindows((topHwnd, _) =>
        {
            GetWindowThreadProcessId(topHwnd, out uint pid);
            if (!targetPids.Contains(pid) || IsIconic(topHwnd))
                return true;

            if (!string.IsNullOrWhiteSpace(runtimeWindowTitleContains))
            {
                var sb = new StringBuilder(256);
                GetWindowText(topHwnd, sb, sb.Capacity);
                if (sb.ToString().IndexOf(runtimeWindowTitleContains, StringComparison.OrdinalIgnoreCase) < 0)
                    return true;
            }

            ConsiderWindow(topHwnd, ref bestWindow, ref bestArea);

            EnumChildWindows(topHwnd, (childHwnd, __) =>
            {
                ConsiderWindow(childHwnd, ref bestWindow, ref bestArea);
                return true;
            }, IntPtr.Zero);

            return true;
        }, IntPtr.Zero);

        return bestWindow;
    }

    private static void ConsiderWindow(IntPtr hWnd, ref IntPtr bestWindow, ref int bestArea)
    {
        if (!IsWindowVisible(hWnd))
            return;

        if (!GetClientRect(hWnd, out Rect rect))
            return;

        int area = (rect.Right - rect.Left) * (rect.Bottom - rect.Top);
        if (area > bestArea)
        {
            bestArea = area;
            bestWindow = hWnd;
        }
    }
#else
    private void StartHardwarePress(Vector2 topLeftNormalized)
    {
        _isXrHoldingPress = false;
    }

    private void ReleaseHardwarePress()
    {
        _isHoldingPress = false;
        _isXrHoldingPress = false;
    }

    private void ForceImmediateRelease()
    {
        _isHoldingPress = false;
        _isXrHoldingPress = false;
    }
#endif

    private void OnDisable()
    {
        _xrControllerPressActive = false;
        ForceImmediateRelease();
        UpdateVirtualCursor(false, Vector3.zero, false);
    }

    private void OnDestroy()
    {
        ForceImmediateRelease();
        RemoveXrInteractable();

        DisconnectSharedMemory();

        if (_virtualCursorObj != null) Destroy(_virtualCursorObj);
        if (_cursorMaterial != null) Destroy(_cursorMaterial);
        if (_screenOverlay != null) Destroy(_screenOverlay);
        if (_overlayMesh != null) Destroy(_overlayMesh);
        if (_overlayMaterial != null) Destroy(_overlayMaterial);
        if (_screenTexture != null) Destroy(_screenTexture);
    }
}