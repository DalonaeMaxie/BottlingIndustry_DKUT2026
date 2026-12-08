using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.XR;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>Provides smooth mouse/keyboard orbit, pan, zoom, and UI controls for the non-XR build camera.</summary>
public class DesktopSceneNavigation : MonoBehaviour
{
    [Header("Mouse Controls")]
    [Tooltip("0 = Left, 1 = Right, 2 = Middle")]
    [SerializeField] private int orbitMouseButton = 1;
    [SerializeField] private float orbitSensitivity = 0.25f;
    [SerializeField] private float panSensitivity = 1f;
    [SerializeField] private float zoomSensitivity = 0.15f;

    [Header("Keyboard Navigation")]
    [SerializeField] private float keyboardMoveSpeed = 6f;
    [SerializeField] private float sprintMultiplier = 2.5f;

    [Header("Zoom Limits & Smoothing")]
    [SerializeField] private float minDistance = 0.5f;
    [SerializeField] private float maxDistance = 100f;
    [SerializeField] private float smoothTime = 12f;

    private Camera sceneCamera;
    private Vector3 initialPosition;
    private Quaternion initialRotation;

    private Vector3 targetPivot;
    private Vector3 currentPivot;
    private float targetDistance;
    private float currentDistance;
    private float targetYaw;
    private float currentYaw;
    private float targetPitch;
    private float currentPitch;

    private bool initialized;
    private bool orbiting;
    private bool panning;
    private bool showHelp = true;
    private GUIStyle panelStyle;
    private GUIStyle labelStyle;
    private GUIStyle buttonStyle;

    private void Start()
    {
        sceneCamera = Camera.main;
        if (sceneCamera == null)
            sceneCamera = FindFirstObjectByType<Camera>();
    }

    private void Update()
    {
        if (sceneCamera == null || XRSettings.isDeviceActive)
        {
            orbiting = false;
            panning = false;
            return;
        }

        if (!initialized)
            InitializeView();

        bool overUi = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();

        HandleInput(overUi);
        ApplySmoothTransform();
    }

    private void HandleInput(bool overUi)
    {
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        Keyboard kb = Keyboard.current;

        if (kb != null)
        {
            if (kb.rKey.wasPressedThisFrame) ResetView();
            if (kb.fKey.wasPressedThisFrame) SetFullscreen(!Screen.fullScreen);
            if (kb.hKey.wasPressedThisFrame) showHelp = !showHelp;

            Vector3 moveInput = Vector3.zero;
            if (kb.wKey.isPressed || kb.upArrowKey.isPressed) moveInput.z += 1f;
            if (kb.sKey.isPressed || kb.downArrowKey.isPressed) moveInput.z -= 1f;
            if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) moveInput.x += 1f;
            if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) moveInput.x -= 1f;
            if (kb.eKey.isPressed) moveInput.y += 1f;
            if (kb.qKey.isPressed) moveInput.y -= 1f;

            if (moveInput.sqrMagnitude > 0f)
            {
                float speed = keyboardMoveSpeed * (kb.leftShiftKey.isPressed ? sprintMultiplier : 1f);
                MovePivotKeyboard(moveInput.normalized * (speed * Time.deltaTime));
            }
        }

        if (mouse == null) return;

        bool altHeld = kb != null && (kb.leftAltKey.isPressed || kb.rightAltKey.isPressed);
        var orbitBtn = orbitMouseButton == 0 ? mouse.leftButton
                     : orbitMouseButton == 2 ? mouse.middleButton : mouse.rightButton;

        if (orbitBtn.wasPressedThisFrame || (altHeld && mouse.leftButton.wasPressedThisFrame))
            orbiting = !overUi;
        if (orbitBtn.wasReleasedThisFrame || mouse.leftButton.wasReleasedThisFrame)
            orbiting = false;

        if (mouse.middleButton.wasPressedThisFrame)
            panning = !overUi;
        if (mouse.middleButton.wasReleasedThisFrame)
            panning = false;

        Vector2 mouseDelta = mouse.delta.ReadValue();
        if (orbiting) Orbit(mouseDelta);
        if (panning) Pan(mouseDelta);

        float scroll = mouse.scroll.ReadValue().y / 120f;
        if (Mathf.Abs(scroll) > Mathf.Epsilon && !overUi)
            Zoom(scroll);

#elif ENABLE_LEGACY_INPUT_MANAGER
        if (Input.GetKeyDown(KeyCode.R)) ResetView();
        if (Input.GetKeyDown(KeyCode.F)) SetFullscreen(!Screen.fullScreen);
        if (Input.GetKeyDown(KeyCode.H)) showHelp = !showHelp;

        Vector3 moveInput = new Vector3(
            Input.GetAxisRaw("Horizontal"),
            (Input.GetKey(KeyCode.E) ? 1f : 0f) - (Input.GetKey(KeyCode.Q) ? 1f : 0f),
            Input.GetAxisRaw("Vertical")
        );

        if (moveInput.sqrMagnitude > 0f)
        {
            float speed = keyboardMoveSpeed * (Input.GetKey(KeyCode.LeftShift) ? sprintMultiplier : 1f);
            MovePivotKeyboard(moveInput.normalized * (speed * Time.deltaTime));
        }

        bool altHeld = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
        if (Input.GetMouseButtonDown(orbitMouseButton) || (altHeld && Input.GetMouseButtonDown(0)))
            orbiting = !overUi;
        if (Input.GetMouseButtonUp(orbitMouseButton) || Input.GetMouseButtonUp(0))
            orbiting = false;

        if (Input.GetMouseButtonDown(2)) panning = !overUi;
        if (Input.GetMouseButtonUp(2)) panning = false;

        Vector2 mouseDelta = new Vector2(Input.GetAxis("Mouse X") * 15f, Input.GetAxis("Mouse Y") * 15f);
        if (orbiting) Orbit(mouseDelta);
        if (panning) Pan(mouseDelta);

        float scroll = Input.GetAxis("Mouse ScrollWheel");
        if (Mathf.Abs(scroll) > Mathf.Epsilon && !overUi)
            Zoom(scroll);
#endif
    }

    private void OnGUI()
    {
        if (sceneCamera == null || XRSettings.isDeviceActive)
            return;

        InitStyles();

        const float margin = 14f;
        const float barWidth = 310f;
        const float barHeight = 40f;
        float left = Screen.width - barWidth - margin;

        // Top-Right Action Bar
        GUI.Box(new Rect(left, margin, barWidth, barHeight), GUIContent.none, panelStyle);

        if (GUI.Button(new Rect(left + 8f, margin + 6f, 95f, 28f), "Reset (R)", buttonStyle))
            ResetView();

        string fsLabel = Screen.fullScreen ? "Windowed (F)" : "Fullscreen (F)";
        if (GUI.Button(new Rect(left + 109f, margin + 6f, 115f, 28f), fsLabel, buttonStyle))
            SetFullscreen(!Screen.fullScreen);

        string helpLabel = showHelp ? "Hide (H)" : "Controls (H)";
        if (GUI.Button(new Rect(left + 230f, margin + 6f, 72f, 28f), helpLabel, buttonStyle))
            showHelp = !showHelp;

        // Collapsible Controls Legend
        if (showHelp)
        {
            const float helpHeight = 118f;
            float helpTop = margin + barHeight + 6f;
            GUI.Box(new Rect(left, helpTop, barWidth, helpHeight), GUIContent.none, panelStyle);

            GUILayout.BeginArea(new Rect(left + 12f, helpTop + 8f, barWidth - 24f, helpHeight - 16f));
            GUILayout.Label("<b>Camera Controls</b>", labelStyle);
            GUILayout.Label("• <b>Orbit:</b> Right-Click + Drag (or Alt + Left-Click)", labelStyle);
            GUILayout.Label("• <b>Pan:</b> Middle-Click + Drag", labelStyle);
            GUILayout.Label("• <b>Zoom:</b> Scroll Wheel", labelStyle);
            GUILayout.Label("• <b>Move:</b> WASD / Arrows, Q/E (Up/Down), Shift (Fast)", labelStyle);
            GUILayout.EndArea();
        }
    }

    private void InitStyles()
    {
        if (panelStyle != null) return;

        Texture2D bgTex = new Texture2D(1, 1);
        bgTex.SetPixel(0, 0, new Color(0.1f, 0.12f, 0.15f, 0.85f));
        bgTex.Apply();

        panelStyle = new GUIStyle(GUI.skin.box);
        panelStyle.normal.background = bgTex;

        labelStyle = new GUIStyle(GUI.skin.label);
        labelStyle.richText = true;
        labelStyle.fontSize = 12;
        labelStyle.normal.textColor = new Color(0.92f, 0.94f, 0.96f, 1f);

        buttonStyle = new GUIStyle(GUI.skin.button);
        buttonStyle.fontSize = 12;
    }

    private static void SetFullscreen(bool fullscreen)
    {
        if (fullscreen)
        {
            Resolution display = Screen.currentResolution;
            Screen.SetResolution(display.width, display.height, FullScreenMode.FullScreenWindow);
            return;
        }

        int width = Mathf.Min(1280, Screen.currentResolution.width);
        int height = Mathf.Min(720, Screen.currentResolution.height);
        Screen.SetResolution(width, height, FullScreenMode.Windowed);
    }

    private void InitializeView()
    {
        Transform cam = sceneCamera.transform;
        initialPosition = cam.position;
        initialRotation = cam.rotation;

        targetDistance = currentDistance = Mathf.Clamp(5f, minDistance, maxDistance);
        targetPivot = currentPivot = cam.position + cam.forward * targetDistance;

        Vector3 angles = cam.rotation.eulerAngles;
        targetYaw = currentYaw = angles.y;
        targetPitch = currentPitch = NormalizeAngle(angles.x);
        initialized = true;
    }

    public void ResetView()
    {
        targetDistance = Mathf.Clamp(5f, minDistance, maxDistance);
        targetPivot = initialPosition + (initialRotation * Vector3.forward) * targetDistance;

        Vector3 angles = initialRotation.eulerAngles;
        targetYaw = angles.y;
        targetPitch = NormalizeAngle(angles.x);
    }

    private void Orbit(Vector2 mouseDelta)
    {
        targetYaw += mouseDelta.x * orbitSensitivity;
        targetPitch = Mathf.Clamp(targetPitch - mouseDelta.y * orbitSensitivity, -85f, 85f);
    }

    private void Pan(Vector2 mouseDelta)
    {
        float scale = targetDistance * panSensitivity * 0.0015f;
        Vector3 offset = (-sceneCamera.transform.right * mouseDelta.x
                          - sceneCamera.transform.up * mouseDelta.y) * scale;
        targetPivot += offset;
    }

    private void MovePivotKeyboard(Vector3 localMove)
    {
        Quaternion flatYaw = Quaternion.Euler(0f, targetYaw, 0f);
        Vector3 worldOffset = (flatYaw * Vector3.forward * localMove.z)
                            + (flatYaw * Vector3.right * localMove.x)
                            + (Vector3.up * localMove.y);
        targetPivot += worldOffset;
    }

    private void Zoom(float scroll)
    {
        targetDistance = Mathf.Clamp(targetDistance * Mathf.Exp(-scroll * zoomSensitivity * 10f), minDistance, maxDistance);
    }

    private void ApplySmoothTransform()
    {
        float t = 1f - Mathf.Exp(-smoothTime * Time.deltaTime);
        currentPivot = Vector3.Lerp(currentPivot, targetPivot, t);
        currentDistance = Mathf.Lerp(currentDistance, targetDistance, t);
        currentYaw = Mathf.Lerp(currentYaw, targetYaw, t);
        currentPitch = Mathf.Lerp(currentPitch, targetPitch, t);

        Quaternion rotation = Quaternion.Euler(currentPitch, currentYaw, 0f);
        sceneCamera.transform.SetPositionAndRotation(currentPivot - rotation * Vector3.forward * currentDistance, rotation);
    }

    private static float NormalizeAngle(float angle)
    {
        if (angle > 180f) angle -= 360f;
        return angle;
    }
}