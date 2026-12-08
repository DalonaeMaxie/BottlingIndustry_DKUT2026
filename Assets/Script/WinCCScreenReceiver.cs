using System;
using System.Collections;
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
using Debug = UnityEngine.Debug;

/// <summary>
/// Receives live WinCC HMI screen frames from Windows shared memory, renders them onto a 3D panel mesh,
/// and forwards physically mapped mouse clicks from the Unity 3D surface to the running WinCC Runtime window.
/// </summary>
public class WinCCScreenReceiver : MonoBehaviour
{
    /// <summary>
    /// Optional texture-space rotation applied to align the incoming frame with the physical 3D panel orientation.
    /// </summary>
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
    [Tooltip("Enable forwarding left mouse clicks on the 3D display surface to the WinCC window.")]
    public bool forwardMouseClicksToRuntime = true;
    [Tooltip("Process name of the WinCC runtime window that receives clicks (e.g., HmiRTm or WinCCViewerRT).")]
    public string runtimeProcessName = "HmiRTm";
    [Tooltip("Optional window title substring used to select the exact runtime window when multiple exist.")]
    public string runtimeWindowTitleContains = string.Empty;
    [Tooltip("Prevent 3D screen clicks when the cursor is hovering over a Unity 2D UI element.")]
    public bool blockClicksThroughUnityUI = true;
    [Tooltip("Spawn a brief cyan sphere marker on the 3D panel where a click raycast hits.")]
    public bool showClickMarker = true;

    [Header("HMI Viewport Calibration (Bezel Margins)")]
    [Tooltip("Normalized X where the active HMI screen starts inside the WinCC window (0 = far left).")]
    [Range(0f, 0.5f)] public float hmiLeftMargin = 0f;
    [Tooltip("Normalized X where the active HMI screen ends inside the WinCC window (1 = far right).")]
    [Range(0.5f, 1f)] public float hmiRightMargin = 1f;
    [Tooltip("Normalized Y where the active HMI screen starts from the top of the WinCC window (0 = top).")]
    [Range(0f, 0.5f)] public float hmiTopMargin = 0f;
    [Tooltip("Normalized Y where the active HMI screen ends toward the bottom of the WinCC window (1 = bottom).")]
    [Range(0.5f, 1f)] public float hmiBottomMargin = 1f;
    [Tooltip("Flip horizontal click mapping left-to-right if needed.")]
    public bool invertHorizontalAxis = false;
    [Tooltip("Flip vertical click mapping top-to-bottom if needed.")]
    public bool invertVerticalAxis = false;
    [Tooltip("Duration in seconds to hold the left mouse button down so WinCC Runtime polls and registers the press.")]
    [Range(0.01f, 0.25f)] public float clickHoldDuration = 0.05f;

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

    // Physical panel bounds in local space (used so click coordinates stay true regardless of UV rotation)
    private Vector3 _panelLocalCenter;
    private Vector3 _panelLocalRightAxis;
    private Vector3 _panelLocalUpAxis;
    private float _panelLocalHalfWidth;
    private float _panelLocalHalfHeight;

    // Visual feedback marker and click-injection state guard
    private GameObject _clickMarker;
    private float _clickMarkerTimer;
    private bool _isInjectingClick;

    // Shared-memory header byte offsets defined by the external WinCC frame producer
    private const int FrameSequenceOffset = 104;
    private const int FrameDataOffset = 256;

    /// <summary>
    /// Initializes the frame texture, constructs the fitted 3D overlay mesh and collider,
    /// and attempts the initial connection to shared memory.
    /// </summary>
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

        // Allocate a BGRA32 texture matching standard Windows screen capture buffers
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

    /// <summary>
    /// Measures the target panel's local mesh bounds, determines its front-facing plane,
    /// and generates an unlit overlay quad with a matching MeshCollider.
    /// </summary>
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

        // Calculate world-space dimensions along each local axis to identify the thin (normal) axis
        float[] worldSizes = new float[3];
        for (int axis = 0; axis < 3; axis++)
            worldSizes[axis] = AxisComponent(size, axis) * panelTransform.TransformVector(AxisVector(axis)).magnitude;

        int normalAxis = 0;
        for (int axis = 1; axis < 3; axis++)
        {
            if (worldSizes[axis] < worldSizes[normalAxis])
                normalAxis = axis;
        }

        // Identify which of the two remaining axes corresponds to vertical (up) vs. horizontal (right)
        int firstPlaneAxis = (normalAxis + 1) % 3;
        int secondPlaneAxis = (normalAxis + 2) % 3;
        Vector3 firstDirection = panelTransform.TransformVector(AxisVector(firstPlaneAxis)).normalized;
        Vector3 secondDirection = panelTransform.TransformVector(AxisVector(secondPlaneAxis)).normalized;
        int verticalAxis = Mathf.Abs(Vector3.Dot(firstDirection, Vector3.up)) >= Mathf.Abs(Vector3.Dot(secondDirection, Vector3.up))
            ? firstPlaneAxis
            : secondPlaneAxis;
        int horizontalAxis = verticalAxis == firstPlaneAxis ? secondPlaneAxis : firstPlaneAxis;

        // Determine axis orientation signs relative to the expected viewer orientation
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

        // Offset the overlay slightly in front of the panel surface (2mm) to prevent Z-fighting
        Vector3 localCenter = bounds.center;
        Vector3 worldAxisNormal = panelTransform.TransformVector(AxisVector(normalAxis)).normalized;
        Vector3 worldCenter = panelTransform.TransformPoint(bounds.center);
        Camera viewCamera = GetActiveCamera();
        Vector3 viewDirection = viewCamera != null
            ? viewCamera.transform.position - worldCenter
            : panelTransform.forward;
        float faceSign = Vector3.Dot(worldAxisNormal, viewDirection) >= 0f ? 1f : -1f;
        localCenter[normalAxis] += faceSign * (AxisComponent(size, normalAxis) * 0.5f + 0.002f);

        // Build the four corner vertices of the display quad
        Vector3 horizontal = AxisVector(horizontalAxis) * horizontalSign * (localWidth * 0.5f);
        Vector3 vertical = AxisVector(verticalAxis) * verticalSign * (localHeight * 0.5f);

        // Store the physical 3D bounds so click mapping is independent of UV rotation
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

        // Apply configured texture rotation to the UV coordinates for rendering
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

        // Construct the runtime mesh and ensure triangle winding faces the viewer
        _overlayMesh = new Mesh { name = "WinCC Screen Overlay" };
        _overlayMesh.vertices = vertices;
        _overlayMesh.uv = uvs;
        bool reverseWinding = Vector3.Dot(Vector3.Cross(horizontalDirection * horizontalSign, verticalDirection * verticalSign), viewDirection) < 0f;
        _overlayMesh.triangles = reverseWinding
            ? new[] { 0, 2, 1, 0, 3, 2 }
            : new[] { 0, 1, 2, 0, 2, 3 };
        _overlayMesh.RecalculateBounds();
        _overlayMesh.RecalculateNormals();

        // Create the child overlay GameObject with MeshRenderer and MeshCollider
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

        // Assign an unlit shader so the HMI screen remains crisp and unaffected by scene lighting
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
    }

    /// <summary>
    /// Resolves automatic 90-degree rotation for portrait panels or returns the explicit rotation index.
    /// </summary>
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

    /// <summary>Returns the unit direction vector for local axis index 0 (X), 1 (Y), or 2 (Z).</summary>
    private static Vector3 AxisVector(int axis) => axis == 0 ? Vector3.right : (axis == 1 ? Vector3.up : Vector3.forward);

    /// <summary>Reads the component value for local axis index 0 (X), 1 (Y), or 2 (Z).</summary>
    private static float AxisComponent(Vector3 value, int axis) => axis == 0 ? value.x : (axis == 1 ? value.y : value.z);

    /// <summary>
    /// Opens the existing named shared-memory block created by the WinCC frame producer.
    /// </summary>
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
            // Producer may not have started yet; Update() retries once per second
        }
    }

    /// <summary>
    /// Processes mouse clicks on the 3D screen, updates the click marker, and copies new frames from shared memory.
    /// </summary>
    private void Update()
    {
        HandleMouseInput();
        UpdateClickMarker();

        if (_view == null)
        {
            if (Time.frameCount % 60 == 0) ConnectSharedMemory();
            return;
        }

        try
        {
            // Status byte 3 indicates ready; odd sequence numbers indicate the producer is mid-write
            byte status = _view.ReadByte(64);
            int sequenceBefore = _view.ReadInt32(FrameSequenceOffset);
            if (status != 3 || (sequenceBefore & 1) != 0 || sequenceBefore == _lastFrameSequence)
                return;

            _view.ReadArray(FrameDataOffset, _pixelBuffer, 0, _pixelBuffer.Length);

            // Re-verify sequence number after reading to ensure no torn frame occurred during copy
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

    /// <summary>
    /// Returns the active MainCamera, or falls back to the first enabled camera in the scene.
    /// </summary>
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

    /// <summary>
    /// Detects left mouse clicks, performs a 3D raycast against the screen overlay,
    /// and starts the calibrated click-injection coroutine if hit.
    /// </summary>
    private void HandleMouseInput()
    {
        if (_isInjectingClick || !TryGetLeftMousePressed(out Vector2 mousePosition))
            return;

        bool overUi = blockClicksThroughUnityUI &&
                      EventSystem.current != null &&
                      EventSystem.current.IsPointerOverGameObject();

        if (forwardMouseClicksToRuntime && !overUi)
        {
            if (TryGetScreenHit(mousePosition, out Vector2 topLeftNormalized, out Vector3 worldHitPoint))
            {
                SpawnClickMarker(worldHitPoint);
                StartCoroutine(InjectClickRoutine(topLeftNormalized));
            }
        }
    }

    /// <summary>
    /// Casts a ray onto the 3D HMI MeshCollider and computes normalized screen coordinates
    /// (0,0 = top-left, 1,1 = bottom-right) directly from the 3D physical hit point on the panel,
    /// completely independent of UV rotation.
    /// </summary>
    private bool TryGetScreenHit(Vector2 mousePosition, out Vector2 topLeftNormalized, out Vector3 worldPoint)
    {
        topLeftNormalized = Vector2.zero;
        worldPoint = Vector3.zero;
        Camera viewCamera = GetActiveCamera();
        if (_screenCollider == null || viewCamera == null || _panelLocalHalfWidth <= 0f || _panelLocalHalfHeight <= 0f)
            return false;

        Ray ray = viewCamera.ScreenPointToRay(mousePosition);
        bool hitFound = _screenCollider.Raycast(ray, out RaycastHit hit, viewCamera.farClipPlane);

        // Fallback to backface raycast if camera angle or winding caused a front-face miss
        if (!hitFound && !Physics.queriesHitBackfaces)
        {
            Physics.queriesHitBackfaces = true;
            hitFound = _screenCollider.Raycast(ray, out hit, viewCamera.farClipPlane);
            Physics.queriesHitBackfaces = false;
        }

        if (!hitFound)
            return false;

        worldPoint = hit.point;

        // Project the 3D hit point onto the panel's physical right and up axes in local space
        Vector3 localHit = screenRenderer.transform.InverseTransformPoint(hit.point) - _panelLocalCenter;
        float normFromLeft = Mathf.Clamp01((Vector3.Dot(localHit, _panelLocalRightAxis) / _panelLocalHalfWidth) * 0.5f + 0.5f);
        float normFromBottom = Mathf.Clamp01((Vector3.Dot(localHit, _panelLocalUpAxis) / _panelLocalHalfHeight) * 0.5f + 0.5f);

        // Convert to Windows client space where (0,0) is top-left and (1,1) is bottom-right
        float u = invertHorizontalAxis ? (1f - normFromLeft) : normFromLeft;
        float v = invertVerticalAxis ? normFromBottom : (1f - normFromBottom);

        topLeftNormalized = new Vector2(u, v);
        return true;
    }

    /// <summary>
    /// Displays a temporary cyan indicator sphere at the 3D raycast intersection point on the screen.
    /// </summary>
    private void SpawnClickMarker(Vector3 worldPosition)
    {
        if (!showClickMarker) return;

        if (_clickMarker == null)
        {
            _clickMarker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _clickMarker.name = "HMI_ClickMarker";
            Destroy(_clickMarker.GetComponent<Collider>());
            Renderer r = _clickMarker.GetComponent<Renderer>();
            Shader s = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
            if (s != null)
            {
                r.material = new Material(s) { color = new Color(0.1f, 0.9f, 1f, 0.9f) };
            }
        }

        _clickMarker.transform.position = worldPosition;
        _clickMarker.transform.localScale = Vector3.one * 0.025f;
        _clickMarker.SetActive(true);
        _clickMarkerTimer = 0.25f;
    }

    /// <summary>
    /// Hides the visual click marker once its display timer expires.
    /// </summary>
    private void UpdateClickMarker()
    {
        if (_clickMarker != null && _clickMarker.activeSelf)
        {
            _clickMarkerTimer -= Time.deltaTime;
            if (_clickMarkerTimer <= 0f)
                _clickMarker.SetActive(false);
        }
    }

    /// <summary>
    /// Reads left-button press state and cursor position across both Unity's New Input System and Legacy Input Manager.
    /// </summary>
    private static bool TryGetLeftMousePressed(out Vector2 position)
    {
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse != null)
        {
            position = mouse.position.ReadValue();
            return mouse.leftButton.wasPressedThisFrame;
        }
#elif ENABLE_LEGACY_INPUT_MANAGER
        position = Input.mousePosition;
        return Input.GetMouseButtonDown(0);
#endif
        position = Vector2.zero;
        return false;
    }

    /// <summary>
    /// Briefly brings the WinCC Runtime window to the foreground, moves the OS cursor to the mapped pixel,
    /// holds a left click for clickHoldDuration so WinCC polls it, and restores cursor and Unity focus.
    /// </summary>
    private IEnumerator InjectClickRoutine(Vector2 topLeftNormalized)
    {
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        _isInjectingClick = true;

        IntPtr runtimeWindow = FindBestRuntimeWindow();
        if (runtimeWindow == IntPtr.Zero)
        {
            Debug.LogWarning($"[WinCCScreenReceiver] No visible '{runtimeProcessName}' window found. Keep WinCC Runtime open (not minimized).", this);
            _isInjectingClick = false;
            yield break;
        }

        if (!TryMapNormalizedToRuntimeScreenPoint(runtimeWindow, topLeftNormalized, out POINT targetPt))
        {
            _isInjectingClick = false;
            yield break;
        }

        // Save Unity's window handle and current cursor position so we can restore them afterward
        IntPtr unityWindow = GetForegroundWindow();
        GetCursorPos(out POINT originalCursor);

        // Focus WinCC, position the cursor, and hold the click long enough for WinCC's scan cycle
        ForceFocusWindow(runtimeWindow);
        SetCursorPos(targetPt.X, targetPt.Y);
        yield return new WaitForSecondsRealtime(0.02f);

        mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
        yield return new WaitForSecondsRealtime(clickHoldDuration);
        mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);

        // Return cursor and window focus back to Unity
        SetCursorPos(originalCursor.X, originalCursor.Y);
        if (unityWindow != IntPtr.Zero && unityWindow != runtimeWindow)
            ForceFocusWindow(unityWindow);

        Debug.Log($"[WinCCScreenReceiver] Physical Screen ({topLeftNormalized.x:F2}, {topLeftNormalized.y:F2}) -> Desktop ({targetPt.X}, {targetPt.Y}).", this);
        _isInjectingClick = false;
#else
        Debug.LogError("[WinCCScreenReceiver] Forwarding mouse input to WinCC is supported only on Windows.", this);
        yield break;
#endif
    }

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
    /// <summary>
    /// Converts normalized top-left screen coordinates (0..1) into calibrated, DPI-aware
    /// Windows desktop coordinates inside the target WinCC Runtime client area.
    /// </summary>
    private bool TryMapNormalizedToRuntimeScreenPoint(IntPtr runtimeWindow, Vector2 topLeftNormalized, out POINT targetPt)
    {
        targetPt = default;

        // Temporarily switch thread to Per-Monitor DPI Aware V2 so GetClientRect/ClientToScreen use physical pixels
        IntPtr previousDpiContext = SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        if (previousDpiContext == IntPtr.Zero)
        {
            Debug.LogError("[WinCCScreenReceiver] Could not enable per-monitor DPI awareness for click mapping.", this);
            return false;
        }

        try
        {
            if (!GetClientRect(runtimeWindow, out Rect clientRect))
                return false;

            int clientWidth = clientRect.Right - clientRect.Left;
            int clientHeight = clientRect.Bottom - clientRect.Top;
            if (clientWidth <= 0 || clientHeight <= 0)
                return false;

            // Remap into the configured bezel margin sub-rectangle (default 0..1 = full window)
            float calibratedX = Mathf.Lerp(hmiLeftMargin, hmiRightMargin, Mathf.Clamp01(topLeftNormalized.x));
            float calibratedY = Mathf.Lerp(hmiTopMargin, hmiBottomMargin, Mathf.Clamp01(topLeftNormalized.y));

            targetPt = new POINT
            {
                X = Mathf.Clamp(Mathf.RoundToInt(calibratedX * (clientWidth - 1)), 0, clientWidth - 1),
                Y = Mathf.Clamp(Mathf.RoundToInt(calibratedY * (clientHeight - 1)), 0, clientHeight - 1)
            };
            return ClientToScreen(runtimeWindow, ref targetPt);
        }
        finally
        {
            SetThreadDpiAwarenessContext(previousDpiContext);
        }
    }

    /// <summary>
    /// Attaches thread input queues briefly so Windows permits SetForegroundWindow across processes.
    /// </summary>
    private static void ForceFocusWindow(IntPtr targetHwnd)
    {
        IntPtr foregroundHwnd = GetForegroundWindow();
        if (foregroundHwnd == targetHwnd) return;

        uint currentThreadId = GetCurrentThreadId();
        uint foregroundThreadId = GetWindowThreadProcessId(foregroundHwnd, out _);

        if (foregroundThreadId != currentThreadId)
        {
            AttachThreadInput(currentThreadId, foregroundThreadId, true);
            SetForegroundWindow(targetHwnd);
            AttachThreadInput(currentThreadId, foregroundThreadId, false);
        }
        else
        {
            SetForegroundWindow(targetHwnd);
        }
    }

    // Win32 API structures, constants, and P/Invoke declarations for window lookup and mouse injection
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetClientRect(IntPtr hWnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int X, int Y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint dwFlags, int dx, int dy, uint dwData, UIntPtr dwExtraInfo);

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

    /// <summary>
    /// Enumerates visible top-level and child windows belonging to runtimeProcessName
    /// and selects the largest client surface (the active HMI canvas).
    /// </summary>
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

    /// <summary>
    /// Evaluates whether a candidate window handle is visible and larger than the current best match.
    /// </summary>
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

    /// <summary>
    /// Cleans up shared-memory handles and runtime-generated meshes, materials, textures, and markers.
    /// </summary>
    private void OnDestroy()
    {
        _view?.Dispose();
        _mmf?.Dispose();

        if (_clickMarker != null) Destroy(_clickMarker);
        if (_screenOverlay != null) Destroy(_screenOverlay);
        if (_overlayMesh != null) Destroy(_overlayMesh);
        if (_overlayMaterial != null) Destroy(_overlayMaterial);
        if (_screenTexture != null) Destroy(_screenTexture);
    }
}