using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using UnityEngine.EventSystems;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif
#if UNITY_XR_INTERACTION_TOOLKIT
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
#endif
using Debug = UnityEngine.Debug;

/// <summary>
/// Receives live WinCC HMI frames from shared memory, renders them onto a 3D panel mesh,
/// and forwards hardware-level clicks and long presses from both Desktop Mouse and
/// XR Interaction Toolkit (Ray & Poke) to WinCC Runtime without popping WinCC over Unity.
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

    [Header("Target Renderer")]
    [Tooltip("Renderer whose mesh defines the physical bounds of the 3D HMI display panel.")]
    public Renderer screenRenderer;

    [Header("Screen Resolution")]
    [Tooltip("Width in pixels of each incoming WinCC frame.")]
    public int textureWidth = 1920;
    [Tooltip("Height in pixels of each incoming WinCC frame.")]
    public int textureHeight = 1080;
    [Tooltip("Texture-space rotation used to align the received frame with the panel.")]
    public ImageRotation imageRotation = ImageRotation.HalfTurn;

    [Header("WinCC Runtime Input")]
    [Tooltip("Enable forwarding desktop mouse and XR clicks/long-presses on the 3D panel to WinCC.")]
    public bool forwardMouseClicksToRuntime = true;
    [Tooltip("Automatically attach an XRSimpleInteractable to the 3D screen for VR ray and poke clicks.")]
    public bool enableXrInteraction = true;
    [Tooltip("Process name of the WinCC runtime window that receives input (e.g., HmiRTm).")]
    public string runtimeProcessName = "HmiRTm";
    [Tooltip("Optional window title substring used to select the exact runtime window.")]
    public string runtimeWindowTitleContains = string.Empty;
    [Tooltip("Prevent desktop 3D screen clicks when the cursor is hovering over a Unity UI element.")]
    public bool blockClicksThroughUnityUI = true;

    [Header("HMI Alignment & Offset Calibration")]
    [Tooltip("Enable if the shared-memory capture includes the WinCC title bar.")]
    public bool captureIncludesTitleBar = true;
    [Range(-0.15f, 0.15f)] public float fineOffsetX = 0f;
    [Range(-0.15f, 0.15f)] public float fineOffsetY = 0f;
    [Range(0f, 0.5f)] public float hmiLeftMargin = 0f;
    [Range(0.5f, 1f)] public float hmiRightMargin = 1f;
    [Range(0f, 0.5f)] public float hmiTopMargin = 0f;
    [Range(0.5f, 1f)] public float hmiBottomMargin = 1f;
    public bool invertHorizontalAxis = false;
    public bool invertVerticalAxis = false;

    // Shared memory and texture streaming resources
    private MemoryMappedFile _mmf;
    private MemoryMappedViewAccessor _view;
    private Texture2D _screenTexture;
    private byte[] _pixelBuffer;
    private int _lastFrameSequence = -1;

    // Generated overlay quad, collider, and unlit display material
    private GameObject _screenOverlay;
    private Mesh _overlayMesh;
    private MeshCollider _screenCollider;
    private Material _overlayMaterial;
    private float _appliedRotation;

    // Physical panel bounds in local space (ensures click coordinates stay accurate regardless of UV rotation)
    private Vector3 _panelLocalCenter;
    private Vector3 _panelLocalRightAxis;
    private Vector3 _panelLocalUpAxis;
    private float _panelLocalHalfWidth;
    private float _panelLocalHalfHeight;

    // Active press state and native window that receives the corresponding mouse-up.
    private bool _isHoldingPress;
    private bool _isXrHoldingPress;
    private IntPtr _pressedInputWindow;
    private IntPtr _lastInputCoordinates;

#if UNITY_XR_INTERACTION_TOOLKIT
    private XRSimpleInteractable _xrInteractable;
#endif

    // Shared-memory header byte offsets defined by the external WinCC frame producer
    private const int FrameSequenceOffset = 104;
    private const int FrameDataOffset = 256;

    private void Start()
    {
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

        ConfigureXrInteractable();
    }

    /// <summary>
    /// Attaches an XRSimpleInteractable to the overlay mesh so both XR Ray Interactors
    /// and XR Poke Interactors can trigger WinCC presses and holds natively.
    /// </summary>
    private void ConfigureXrInteractable()
    {
#if UNITY_XR_INTERACTION_TOOLKIT
        if (!enableXrInteraction || _screenOverlay == null)
            return;

        _xrInteractable = _screenOverlay.AddComponent<XRSimpleInteractable>();
        _xrInteractable.colliders.Add(_screenCollider);
        _xrInteractable.selectEntered.AddListener(HandleXrSelectEntered);
        _xrInteractable.selectExited.AddListener(HandleXrSelectExited);
#endif
    }

#if UNITY_XR_INTERACTION_TOOLKIT
    private void HandleXrSelectEntered(SelectEnterEventArgs args)
    {
        if (!forwardMouseClicksToRuntime || !enableXrInteraction)
            return;

        Vector3 hitWorldPoint = _screenOverlay.transform.position;

        // 1. Check if interactor is an XRRayInteractor and extract exact raycast hit point
        if (args.interactorObject is XRRayInteractor rayInteractor &&
            rayInteractor.TryGetCurrent3DRaycastHit(out RaycastHit rayHit))
        {
            hitWorldPoint = rayHit.point;
        }
        // 2. Fallback for XRPokeInteractor or direct collider interactor: project attach transform onto screen plane
        else if (args.interactorObject != null)
        {
            Transform attachTransform = args.interactorObject.GetAttachTransform(_xrInteractable);
            hitWorldPoint = _screenCollider.ClosestPoint(attachTransform.position);
        }

        OnXrPressDown(hitWorldPoint);
    }

    private void HandleXrSelectExited(SelectExitEventArgs args)
    {
        if (_isXrHoldingPress)
            OnXrPressUp();
    }
#endif

    /// <summary>
    /// Public XR entry point: converts a 3D world-space hit point on the HMI screen into
    /// normalized screen coordinates and begins a hardware press/hold on WinCC.
    /// </summary>
    public void OnXrPressDown(Vector3 worldHitPoint)
    {
        if (!forwardMouseClicksToRuntime || _isHoldingPress)
            return;

        if (TryWorldPointToNormalized(worldHitPoint, out Vector2 topLeftNorm))
        {
            _isXrHoldingPress = true;
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
            BeginHardwarePress(topLeftNorm);
#endif
        }
    }

    /// <summary>
    /// Public XR entry point: releases an active press/hold triggered from VR.
    /// </summary>
    public void OnXrPressUp()
    {
        if (!_isHoldingPress)
            return;

        _isXrHoldingPress = false;
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        ReleaseHardwarePress();
#endif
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
            Debug.Log("[WinCCScreenReceiver] Connected to Shared Memory!");
        }
        catch
        {
            // Auto-retry in Update
        }
    }

    private void Update()
    {
        HandlePointerInput();

        if (_view == null)
        {
            if (Time.frameCount % 60 == 0) ConnectSharedMemory();
            return;
        }

        try
        {
            byte status = _view.ReadByte(64);
            int sequenceBefore = _view.ReadInt32(FrameSequenceOffset);
            if (status != 3 || (sequenceBefore & 1) != 0 || sequenceBefore == _lastFrameSequence)
                return;

            _view.ReadArray(FrameDataOffset, _pixelBuffer, 0, _pixelBuffer.Length);

            int sequenceAfter = _view.ReadInt32(FrameSequenceOffset);
            if (sequenceBefore != sequenceAfter || (sequenceAfter & 1) != 0)
                return;

            _screenTexture.LoadRawTextureData(_pixelBuffer);
            _screenTexture.Apply(false);
            _lastFrameSequence = sequenceAfter;
        }
        catch (Exception ex)
        {
            Debug.LogError($"[WinCCScreenReceiver] Frame update error: {ex.Message}");
        }
    }

    private void HandlePointerInput()
    {
        // Do not let desktop mouse polling cancel an active VR trigger/poke hold
        if (_isXrHoldingPress)
            return;

        if (!TryGetLeftMouseState(out Vector2 mousePosition, out bool pressed, out bool released))
        {
            if (_isHoldingPress)
                ReleaseHardwarePress();
            return;
        }

        if (!forwardMouseClicksToRuntime)
        {
            if (_isHoldingPress)
                ReleaseHardwarePress();
            return;
        }

        bool overUi = blockClicksThroughUnityUI &&
                      EventSystem.current != null &&
                      EventSystem.current.IsPointerOverGameObject();

        if (pressed && !overUi && !_isHoldingPress)
        {
            if (TryGetScreenHit(mousePosition, out Vector2 topLeftNorm))
            {
                BeginHardwarePress(topLeftNorm);
            }
        }

        if (_isHoldingPress && released)
        {
            ReleaseHardwarePress();
        }
    }

    private bool TryGetScreenHit(Vector2 mousePosition, out Vector2 topLeftNormalized)
    {
        topLeftNormalized = Vector2.zero;
        Camera viewCamera = GetActiveCamera();
        if (_screenCollider == null || viewCamera == null)
            return false;

        Ray ray = viewCamera.ScreenPointToRay(mousePosition);
        bool hitFound = _screenCollider.Raycast(ray, out RaycastHit hit, viewCamera.farClipPlane);

        if (!hitFound && !Physics.queriesHitBackfaces)
        {
            Physics.queriesHitBackfaces = true;
            hitFound = _screenCollider.Raycast(ray, out hit, viewCamera.farClipPlane);
            Physics.queriesHitBackfaces = false;
        }

        if (!hitFound)
            return false;

        return TryWorldPointToNormalized(hit.point, out topLeftNormalized);
    }

    /// <summary>
    /// Converts any 3D world-space hit point on the HMI display into normalized top-left coordinates (0..1).
    /// Shared by both Desktop camera raycasting and VR XR Ray/Poke interactors.
    /// </summary>
    private bool TryWorldPointToNormalized(Vector3 worldPoint, out Vector2 topLeftNormalized)
    {
        topLeftNormalized = Vector2.zero;
        if (screenRenderer == null || _panelLocalHalfWidth <= 0f || _panelLocalHalfHeight <= 0f)
            return false;

        Vector3 localHit = screenRenderer.transform.InverseTransformPoint(worldPoint) - _panelLocalCenter;
        float normFromLeft = Mathf.Clamp01((Vector3.Dot(localHit, _panelLocalRightAxis) / _panelLocalHalfWidth) * 0.5f + 0.5f);
        float normFromBottom = Mathf.Clamp01((Vector3.Dot(localHit, _panelLocalUpAxis) / _panelLocalHalfHeight) * 0.5f + 0.5f);

        float u = invertHorizontalAxis ? (1f - normFromLeft) : normFromLeft;
        float v = invertVerticalAxis ? normFromBottom : (1f - normFromBottom);

        topLeftNormalized = new Vector2(u, v);
        return true;
    }

    private Camera GetActiveCamera()
    {
        if (Camera.main != null && Camera.main.isActiveAndEnabled)
            return Camera.main;

        foreach (Camera cam in Camera.allCameras)
        {
            if (cam.isActiveAndEnabled)
                return cam;
        }
        return null;
    }

    private static bool TryGetLeftMouseState(out Vector2 position, out bool pressed, out bool released)
    {
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse != null)
        {
            position = mouse.position.ReadValue();
            pressed = mouse.leftButton.wasPressedThisFrame;
            released = mouse.leftButton.wasReleasedThisFrame;
            return true;
        }
#elif ENABLE_LEGACY_INPUT_MANAGER
        position = Input.mousePosition;
        pressed = Input.GetMouseButtonDown(0);
        released = Input.GetMouseButtonUp(0);
        return true;
#endif
        position = Vector2.zero;
        pressed = false;
        released = false;
        return false;
    }

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
    private void BeginHardwarePress(Vector2 topLeftNormalized)
    {
        IntPtr runtimeWindow = FindBestRuntimeWindow();
        if (runtimeWindow == IntPtr.Zero)
        {
            Debug.LogWarning($"[WinCCScreenReceiver] No visible '{runtimeProcessName}' window found.", this);
            _isXrHoldingPress = false;
            return;
        }

        if (!TryMapToDesktopScreenPoint(runtimeWindow, topLeftNormalized, out POINT screenPoint))
        {
            _isXrHoldingPress = false;
            return;
        }

        IntPtr inputWindow = FindInputWindowAtPoint(runtimeWindow, screenPoint);
        if (inputWindow == IntPtr.Zero || !TryMapScreenPointToClient(inputWindow, screenPoint, out POINT clientPoint))
        {
            Debug.LogWarning("[WinCCScreenReceiver] Could not map the HMI hit to a WinCC input window.", this);
            _isXrHoldingPress = false;
            return;
        }

        IntPtr coordinates = PackCoordinates(clientPoint.X, clientPoint.Y);
        if (!PostMessage(inputWindow, WmMouseMove, IntPtr.Zero, coordinates))
        {
            Debug.LogError($"[WinCCScreenReceiver] Could not move the WinCC pointer (error {Marshal.GetLastWin32Error()}).", this);
            _isXrHoldingPress = false;
            return;
        }

        if (!PostMessage(inputWindow, WmLeftButtonDown, MkLeftButton, coordinates))
        {
            Debug.LogError($"[WinCCScreenReceiver] Could not send a WinCC mouse-down event (error {Marshal.GetLastWin32Error()}).", this);
            _isXrHoldingPress = false;
            return;
        }

        _pressedInputWindow = inputWindow;
        _lastInputCoordinates = coordinates;
        _isHoldingPress = true;
    }

    private void ReleaseHardwarePress()
    {
        if (_pressedInputWindow != IntPtr.Zero &&
            !PostMessage(_pressedInputWindow, WmLeftButtonUp, IntPtr.Zero, _lastInputCoordinates))
        {
            Debug.LogError($"[WinCCScreenReceiver] Could not send a WinCC mouse-up event (error {Marshal.GetLastWin32Error()}).", this);
        }

        _pressedInputWindow = IntPtr.Zero;
        _lastInputCoordinates = IntPtr.Zero;
        _isHoldingPress = false;
        _isXrHoldingPress = false;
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

    private IntPtr FindInputWindowAtPoint(IntPtr runtimeWindow, POINT screenPoint)
    {
        IntPtr previousDpiContext = SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        try
        {
            IntPtr inputWindow = WindowFromPoint(screenPoint);
            if (inputWindow == IntPtr.Zero)
                return IntPtr.Zero;

            GetWindowThreadProcessId(runtimeWindow, out uint runtimeProcessId);
            GetWindowThreadProcessId(inputWindow, out uint inputProcessId);
            return runtimeProcessId != 0 && runtimeProcessId == inputProcessId ? inputWindow : IntPtr.Zero;
        }
        finally
        {
            if (previousDpiContext != IntPtr.Zero)
                SetThreadDpiAwarenessContext(previousDpiContext);
        }
    }

    private bool TryMapScreenPointToClient(IntPtr inputWindow, POINT screenPoint, out POINT clientPoint)
    {
        clientPoint = screenPoint;
        IntPtr previousDpiContext = SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        try
        {
            return ScreenToClient(inputWindow, ref clientPoint);
        }
        finally
        {
            if (previousDpiContext != IntPtr.Zero)
                SetThreadDpiAwarenessContext(previousDpiContext);
        }
    }

    private static IntPtr PackCoordinates(int x, int y)
    {
        uint packedCoordinates = (uint)(ushort)x | ((uint)(ushort)y << 16);
        return new IntPtr(unchecked((int)packedCoordinates));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    private const uint GaRoot = 2;
    private const uint WmMouseMove = 0x0200;
    private const uint WmLeftButtonDown = 0x0201;
    private const uint WmLeftButtonUp = 0x0202;
    private static readonly IntPtr MkLeftButton = new IntPtr(0x0001);
    private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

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
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ScreenToClient(IntPtr hWnd, ref POINT point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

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
#endif

    private void OnDestroy()
    {
        if (_isHoldingPress)
            ReleaseHardwarePress();

#if UNITY_XR_INTERACTION_TOOLKIT
        if (_xrInteractable != null)
        {
            _xrInteractable.selectEntered.RemoveListener(HandleXrSelectEntered);
            _xrInteractable.selectExited.RemoveListener(HandleXrSelectExited);
        }
#endif

        _view?.Dispose();
        _mmf?.Dispose();

        if (_screenOverlay != null) Destroy(_screenOverlay);
        if (_overlayMesh != null) Destroy(_overlayMesh);
        if (_overlayMaterial != null) Destroy(_overlayMaterial);
        if (_screenTexture != null) Destroy(_screenTexture);
    }
}