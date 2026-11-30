using System;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif
using Debug = UnityEngine.Debug;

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
    public string shmName = "PLCSimUnity_SharedMemory";

    [Header("Target Renderer")]
    public Renderer screenRenderer;

    [Header("Screen Resolution")]
    public int textureWidth = 1920;
    public int textureHeight = 1080;
    public ImageRotation imageRotation = ImageRotation.Auto;

    [Header("WinCC Runtime Input")]
    public bool forwardMouseClicksToRuntime = true;
    public string runtimeProcessName = "HmiRTm";
    public string runtimeWindowTitleContains = string.Empty;

    private MemoryMappedFile _mmf;
    private MemoryMappedViewAccessor _view;
    private Texture2D _screenTexture;
    private byte[] _pixelBuffer;
    private int _lastFrameSequence = -1;
    private GameObject _screenOverlay;
    private Mesh _overlayMesh;
    private MeshCollider _screenCollider;
    private Material _overlayMaterial;

    private const int FrameSequenceOffset = 104;
    private const int FrameDataOffset = 256;

    void Start()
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
            Debug.LogError("[WinCCScreenReceiver] The display Renderer needs a MeshFilter with a mesh to determine its size and orientation.", this);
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

        float rotation = ResolveRotation(panelWidth / panelHeight);
        float imageAspect = (float)textureWidth / textureHeight;
        if (rotation == 1f || rotation == 3f)
            imageAspect = 1f / imageAspect;

        float imageHeight = Mathf.Min(panelHeight, panelWidth / imageAspect);
        float imageWidth = imageHeight * imageAspect;
        float localWidth = imageWidth / panelTransform.TransformVector(AxisVector(horizontalAxis)).magnitude;
        float localHeight = imageHeight / panelTransform.TransformVector(AxisVector(verticalAxis)).magnitude;

        Vector3 localCenter = bounds.center;
        Vector3 worldAxisNormal = panelTransform.TransformVector(AxisVector(normalAxis)).normalized;
        Vector3 worldCenter = panelTransform.TransformPoint(bounds.center);
        Camera viewCamera = Camera.main;
        Vector3 viewDirection = viewCamera != null
            ? viewCamera.transform.position - worldCenter
            : panelTransform.forward;
        float faceSign = Vector3.Dot(worldAxisNormal, viewDirection) >= 0f ? 1f : -1f;
        localCenter[normalAxis] += faceSign * (AxisComponent(size, normalAxis) * 0.5f + 0.002f);

        Vector3 horizontal = AxisVector(horizontalAxis) * horizontalSign * (localWidth * 0.5f);
        Vector3 vertical = AxisVector(verticalAxis) * verticalSign * (localHeight * 0.5f);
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
            if (rotation == 1f)
                uv = new Vector2(uv.y, 1f - uv.x);
            else if (rotation == 2f)
                uv = Vector2.one - uv;
            else if (rotation == 3f)
                uv = new Vector2(1f - uv.y, uv.x);
            uv.y = 1f - uv.y;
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
        if (unlitShader == null)
        {
            Debug.LogError("[WinCCScreenReceiver] Could not find a supported unlit texture shader.", this);
            return;
        }

        _overlayMaterial = new Material(unlitShader) { name = "WinCC Screen (Runtime)" };
        _overlayMaterial.mainTexture = _screenTexture;
        _overlayMaterial.color = Color.white;
        overlayRenderer.sharedMaterial = _overlayMaterial;
        Debug.Log($"[WinCCScreenReceiver] Panel measured at {panelWidth:F3} x {panelHeight:F3} world units; fitted display {imageWidth:F3} x {imageHeight:F3}; rotation {(int)rotation}.", this);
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

    private static Vector3 AxisVector(int axis)
    {
        switch (axis)
        {
            case 0: return Vector3.right;
            case 1: return Vector3.up;
            default: return Vector3.forward;
        }
    }

    private static float AxisComponent(Vector3 value, int axis)
    {
        switch (axis)
        {
            case 0: return value.x;
            case 1: return value.y;
            default: return value.z;
        }
    }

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

    void Update()
    {
        HandleMouseClick();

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

    private void HandleMouseClick()
    {
        if (!forwardMouseClicksToRuntime || _screenCollider == null || !TryGetLeftMouseClick(out Vector2 mousePosition))
            return;

        Camera viewCamera = Camera.main;
        if (viewCamera == null)
            return;

        Ray ray = viewCamera.ScreenPointToRay(mousePosition);
        if (!Physics.Raycast(ray, out RaycastHit hit) || hit.collider != _screenCollider)
            return;

        ForwardClick(hit.textureCoord);
    }

    private static bool TryGetLeftMouseClick(out Vector2 position)
    {
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        if (mouse != null && mouse.leftButton.wasPressedThisFrame)
        {
            position = mouse.position.ReadValue();
            return true;
        }
#elif ENABLE_LEGACY_INPUT_MANAGER
        if (Input.GetMouseButtonDown(0))
        {
            position = Input.mousePosition;
            return true;
        }
#endif
        position = Vector2.zero;
        return false;
    }

    private void ForwardClick(Vector2 textureUv)
    {
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        IntPtr runtimeWindow = FindRuntimeWindow();
        if (runtimeWindow == IntPtr.Zero)
        {
            Debug.LogError($"[WinCCScreenReceiver] Could not find a WinCC runtime window for process '{runtimeProcessName}'" +
                (string.IsNullOrWhiteSpace(runtimeWindowTitleContains) ? "." : $" with title containing '{runtimeWindowTitleContains}'."), this);
            return;
        }

        if (!GetClientRect(runtimeWindow, out Rect clientRect))
        {
            Debug.LogError($"[WinCCScreenReceiver] Could not read the WinCC window client area (error {Marshal.GetLastWin32Error()}).", this);
            return;
        }

        int clientWidth = clientRect.Right - clientRect.Left;
        int clientHeight = clientRect.Bottom - clientRect.Top;
        if (clientWidth <= 0 || clientHeight <= 0)
        {
            Debug.LogError("[WinCCScreenReceiver] The WinCC runtime window has an empty client area.", this);
            return;
        }

        int x = Mathf.Clamp(Mathf.RoundToInt(textureUv.x * (clientWidth - 1)), 0, clientWidth - 1);
        int y = Mathf.Clamp(Mathf.RoundToInt((1f - textureUv.y) * (clientHeight - 1)), 0, clientHeight - 1);
        IntPtr coordinates = PackCoordinates(x, y);

        if (!PostMessage(runtimeWindow, WmMouseMove, IntPtr.Zero, coordinates))
        {
            Debug.LogError($"[WinCCScreenReceiver] Could not move the WinCC pointer (error {Marshal.GetLastWin32Error()}).", this);
            return;
        }

        if (!PostMessage(runtimeWindow, WmLeftButtonDown, MkLeftButton, coordinates))
        {
            Debug.LogError($"[WinCCScreenReceiver] Could not send a WinCC mouse-down event (error {Marshal.GetLastWin32Error()}).", this);
            return;
        }

        if (!PostMessage(runtimeWindow, WmLeftButtonUp, IntPtr.Zero, coordinates))
            Debug.LogError($"[WinCCScreenReceiver] Could not send a WinCC mouse-up event (error {Marshal.GetLastWin32Error()}).", this);
#else
        Debug.LogError("[WinCCScreenReceiver] Forwarding mouse clicks to WinCC is supported only on Windows.", this);
#endif
    }

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
    private const uint WmMouseMove = 0x0200;
    private const uint WmLeftButtonDown = 0x0201;
    private const uint WmLeftButtonUp = 0x0202;
    private static readonly IntPtr MkLeftButton = new IntPtr(0x0001);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetClientRect(IntPtr hWnd, out Rect rect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint message, IntPtr wParam, IntPtr lParam);

    private IntPtr FindRuntimeWindow()
    {
        string processName = string.IsNullOrWhiteSpace(runtimeProcessName)
            ? string.Empty
            : runtimeProcessName.Trim();
        if (processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            processName = processName.Substring(0, processName.Length - 4);
        if (string.IsNullOrEmpty(processName))
            return IntPtr.Zero;

        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName(processName);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            Debug.LogError($"[WinCCScreenReceiver] Could not enumerate WinCC runtime processes: {ex.Message}", this);
            return IntPtr.Zero;
        }
        catch (ArgumentException ex)
        {
            Debug.LogError($"[WinCCScreenReceiver] Invalid WinCC runtime process name: {ex.Message}", this);
            return IntPtr.Zero;
        }

        IntPtr matchingWindow = IntPtr.Zero;
        foreach (Process process in processes)
        {
            try
            {
                if (matchingWindow != IntPtr.Zero)
                    continue;

                IntPtr window = process.MainWindowHandle;
                if (window == IntPtr.Zero)
                    continue;

                string title = process.MainWindowTitle;
                if (!string.IsNullOrWhiteSpace(runtimeWindowTitleContains) &&
                    (string.IsNullOrEmpty(title) || title.IndexOf(runtimeWindowTitleContains, StringComparison.OrdinalIgnoreCase) < 0))
                    continue;

                matchingWindow = window;
            }
            catch (InvalidOperationException ex)
            {
                Debug.LogWarning($"[WinCCScreenReceiver] A WinCC process exited while locating its window: {ex.Message}", this);
            }
            finally
            {
                process.Dispose();
            }
        }

        return matchingWindow;
    }

    private static IntPtr PackCoordinates(int x, int y)
    {
        uint packedCoordinates = (uint)(ushort)x | ((uint)(ushort)y << 16);
        return new IntPtr(unchecked((int)packedCoordinates));
    }
#endif

    void OnDestroy()
    {
        _view?.Dispose();
        _mmf?.Dispose();

        if (_screenOverlay != null)
            Destroy(_screenOverlay);
        if (_overlayMesh != null)
            Destroy(_overlayMesh);
        if (_overlayMaterial != null)
            Destroy(_overlayMaterial);
        if (_screenTexture != null)
            Destroy(_screenTexture);
    }
}