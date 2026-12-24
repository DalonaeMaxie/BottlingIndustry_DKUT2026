using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.XR;
using UnityEngine.XR.Management;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Provides smooth mouse/keyboard orbit, pan, zoom, top-right Profile/Settings toolbar,
/// and translucent Application & Advanced Settings overlays for the non-XR desktop build camera.
/// </summary>
public class DesktopSceneNavigation : MonoBehaviour
{
    [Header("Mouse Controls")]
    [Tooltip("Mouse button used to orbit. Keep this on right-click so left-click remains available for HMI controls.")]
    [Range(1, 2)]
    [SerializeField] private int orbitMouseButton = 1;
    [Tooltip("Orbit rotation in degrees per mouse pixel.")]
    [Range(0.05f, 1f)]
    [SerializeField] private float orbitSensitivity = 0.2f;
    [Tooltip("Invert vertical mouse orbit direction.")]
    [SerializeField] private bool invertOrbitY = false;
    [Tooltip("Mouse pan speed multiplier.")]
    [Range(0.1f, 3f)]
    [SerializeField] private float panSensitivity = 1f;
    [Tooltip("Scroll-wheel zoom speed multiplier.")]
    [Range(0.05f, 0.5f)]
    [SerializeField] private float zoomSensitivity = 0.15f;

    [Header("Keyboard Navigation")]
    [Tooltip("Scene movement speed while using WASD or the arrow keys.")]
    [Range(1f, 20f)]
    [SerializeField] private float keyboardMoveSpeed = 6f;
    [Tooltip("Movement speed multiplier while holding Shift.")]
    [Range(1f, 5f)]
    [SerializeField] private float sprintMultiplier = 2.5f;

    [Header("Zoom Limits & Smoothing")]
    [Tooltip("Closest camera distance to the orbit pivot.")]
    [Min(0.1f)]
    [SerializeField] private float minDistance = 0.5f;
    [Tooltip("Farthest camera distance from the orbit pivot.")]
    [Min(1f)]
    [SerializeField] private float maxDistance = 100f;
    [Tooltip("How quickly the camera catches up with mouse and keyboard movement.")]
    [Range(2f, 30f)]
    [SerializeField] private float smoothTime = 12f;

    [Header("Toolbar & Settings Overlay")]
    [Tooltip("Optional custom icon for the Profile / Home Dashboard button. Uses a generated profile icon if left empty.")]
    [SerializeField] private Texture2D profileIcon;
    [Tooltip("Optional custom icon for the Settings button. Uses a generated gear icon if left empty.")]
    [SerializeField] private Texture2D settingsIcon;
    [Tooltip("Automatically attach HomeDashboardView and SettingsRecommender if none exist in the scene.")]
    [SerializeField] private bool autoCreateDashboard = true;
    [Tooltip("Automatically save and load user settings via PlayerPrefs.")]
    [SerializeField] private bool persistSettings = true;

    private static readonly HashSet<string> ActiveOverlaySources = new HashSet<string>();
    private static bool legacyExternalOverlayOpen;

    /// <summary>True while the translucent settings screen (main or advanced) is open over the scene.</summary>
    public static bool IsSettingsOpen { get; private set; }

    /// <summary>True while any external overlay (Role Picker, Dashboard, Drawers, etc.) blocks camera and 3D HMI input.</summary>
    public static bool IsExternalOverlayOpen
    {
        get => legacyExternalOverlayOpen || ActiveOverlaySources.Count > 0;
        set => legacyExternalOverlayOpen = value;
    }

    public static void SetOverlaySource(string sourceId, bool active)
    {
        if (string.IsNullOrEmpty(sourceId)) return;
        if (active) ActiveOverlaySources.Add(sourceId);
        else ActiveOverlaySources.Remove(sourceId);
    }

    public static void ClearOverlaySources()
    {
        legacyExternalOverlayOpen = false;
        ActiveOverlaySources.Clear();
    }

    private static bool IsAnyOverlayOpen => IsSettingsOpen || IsExternalOverlayOpen;

    /// <summary>Fired when the user clicks the Profile icon in the top-right toolbar.</summary>
    public static event Action OnProfileButtonClicked;

    /// <summary>Subscribe from other scripts (such as SettingsRecommender) to render inside the main Settings overlay.</summary>
    public static event Action OnDrawCustomSettings;

    private static readonly int[] FrameRatePresets = { 30, 60, 120, 144, -1 }; // -1 = Unlimited
    private static readonly int[] AntiAliasingPresets = { 0, 2, 4, 8 };
    private static readonly string[] AntiAliasingLabels = { "Off", "2x", "4x", "8x" };

    private const string PrefPrefix = "DesktopSceneNav_";

    private Camera sceneCamera;
    private Camera initialCamera;
    private Transform cameraRigRoot;
    private Vector3 cameraLocalPositionInRig;
    private Quaternion cameraLocalRotationInRig;
    private Vector3 initialPosition;
    private Quaternion initialRotation;
    private Vector3 initialCameraLocalPosition;
    private Quaternion initialCameraLocalRotation;
    private Vector3 initialRigPosition;
    private Quaternion initialRigRotation;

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
    private bool showHelp = false;
    private bool showSettings;
    private bool showAdvancedSettings;
    private bool settingsDirty;
    private bool hasAppFocus = true;
    private bool xrModeButtonPressed;
    private Vector2 settingsScrollPosition;
    private Vector2 advancedScrollPosition;

    // Configurable display, performance, and camera state
    private int selectedWindowWidth = 1280;
    private int selectedWindowHeight = 720;
    private bool vsyncEnabled = true;
    private int selectedTargetFps = 60;
    private bool capBackgroundFps = true;
    private float fieldOfView = 60f;
    private AnimationClip industryAnimationClip;
    private Coroutine industryAnimationPlayback;
    private readonly List<IndustryAnimationPoseOffset> industryAnimationPoseOffsets =
        new List<IndustryAnimationPoseOffset>();
    private bool industryAnimationPoseOffsetsInitialized;

    private readonly struct IndustryAnimationPoseOffset
    {
        private readonly Transform target;
        private readonly Vector3 positionOffset;
        private readonly Quaternion rotationOffset;
        private readonly Vector3 scaleOffset;

        public IndustryAnimationPoseOffset(Transform target, Vector3 positionOffset,
            Quaternion rotationOffset, Vector3 scaleOffset)
        {
            this.target = target;
            this.positionOffset = positionOffset;
            this.rotationOffset = rotationOffset;
            this.scaleOffset = scaleOffset;
        }

        public void Apply()
        {
            if (target == null)
                return;

            if (positionOffset.sqrMagnitude > 0.00000001f)
                target.localPosition += positionOffset;
            if (Quaternion.Angle(rotationOffset, Quaternion.identity) > 0.01f)
                target.localRotation = rotationOffset * target.localRotation;
            if (scaleOffset.sqrMagnitude > 0.00000001f)
                target.localScale += scaleOffset;
        }
    }

    // Inspector defaults for "Restore Defaults"
    private float defaultOrbitSensitivity;
    private bool defaultInvertOrbitY;
    private float defaultPanSensitivity;
    private float defaultZoomSensitivity;
    private float defaultKeyboardMoveSpeed;
    private float defaultSprintMultiplier;
    private float defaultSmoothTime;
    private int defaultOrbitMouseButton;
    private float defaultFieldOfView = 60f;
    private int defaultQualityLevel;
    private int defaultAntiAliasing;
    private ShadowQuality defaultShadows;

    private Rect toolbarBounds;
    private static Rect activeToolbarBounds;

    private Texture2D generatedProfileIcon;
    private Texture2D generatedSettingsIcon;

    private GUIStyle panelStyle;
    private GUIStyle backdropStyle;
    private GUIStyle modalStyle;
    private GUIStyle sectionBoxStyle;
    private GUIStyle headerStyle;
    private GUIStyle sectionHeaderStyle;
    private GUIStyle labelStyle;
    private GUIStyle buttonStyle;
    private GUIStyle toolbarButtonStyle;
    private GUIStyle iconButtonStyle;

    private void Awake()
    {
        CacheInspectorDefaults();
        CaptureInitialCameraPose();

        if (persistSettings)
            LoadSettings();

        ApplyFrameRateSettings();

        if (autoCreateDashboard)
            EnsureDefaultComponentsExist();
    }

    private void EnsureDefaultComponentsExist()
    {
        Type dashboardType = Type.GetType("HomeDashboardView, Assembly-CSharp") ?? Type.GetType("HomeDashboardView");
        if (dashboardType != null && FindAnyObjectByType(dashboardType) == null)
            gameObject.AddComponent(dashboardType);

        Type recommenderType = Type.GetType("SettingsRecommender, Assembly-CSharp") ?? Type.GetType("SettingsRecommender");
        if (recommenderType != null && FindAnyObjectByType(recommenderType) == null)
            gameObject.AddComponent(recommenderType);

        if (FindAnyObjectByType<SessionRoleSelectionView>() == null)
            gameObject.AddComponent<SessionRoleSelectionView>();

        if (FindAnyObjectByType<SmallConveyorFinishSetup>() == null)
            gameObject.AddComponent<SmallConveyorFinishSetup>();
    }

    private void Start()
    {
        if (sceneCamera == null)
            sceneCamera = Camera.main != null ? Camera.main : FindAnyObjectByType<Camera>();

        if (sceneCamera != null)
        {
            if (initialCamera != sceneCamera)
                CaptureInitialCameraPose();

            defaultFieldOfView = sceneCamera.fieldOfView;
            if (persistSettings && PlayerPrefs.HasKey(PrefPrefix + "FieldOfView"))
                fieldOfView = Mathf.Clamp(PlayerPrefs.GetFloat(PrefPrefix + "FieldOfView", defaultFieldOfView), 30f, 90f);
            else
                fieldOfView = defaultFieldOfView;

            sceneCamera.fieldOfView = fieldOfView;
        }
    }

    private void CaptureInitialCameraPose()
    {
        sceneCamera = Camera.main != null ? Camera.main : FindAnyObjectByType<Camera>();
        initialCamera = sceneCamera;
        if (sceneCamera == null)
            return;

        Transform cameraTransform = sceneCamera.transform;
        cameraRigRoot = cameraTransform.root != cameraTransform ? cameraTransform.root : null;
        initialPosition = cameraTransform.position;
        initialRotation = cameraTransform.rotation;
        initialCameraLocalPosition = cameraTransform.localPosition;
        initialCameraLocalRotation = cameraTransform.localRotation;
        if (cameraRigRoot != null)
        {
            initialRigPosition = cameraRigRoot.position;
            initialRigRotation = cameraRigRoot.rotation;
            cameraLocalPositionInRig = cameraRigRoot.InverseTransformPoint(cameraTransform.position);
            cameraLocalRotationInRig = Quaternion.Inverse(cameraRigRoot.rotation) * cameraTransform.rotation;
        }
    }

    private void RestoreInitialCameraPose()
    {
        if (sceneCamera == null)
            return;

        if (cameraRigRoot == null)
        {
            sceneCamera.transform.SetPositionAndRotation(initialPosition, initialRotation);
            return;
        }

        cameraRigRoot.SetPositionAndRotation(initialRigPosition, initialRigRotation);
        sceneCamera.transform.localPosition = initialCameraLocalPosition;
        sceneCamera.transform.localRotation = initialCameraLocalRotation;
    }

    private void Update()
    {
        if (WasModeTogglePressed())
            ToggleXrMode();

        if (sceneCamera == null || XRSettings.isDeviceActive)
        {
            orbiting = false;
            panning = false;
            SetSettingsOpen(false);
            return;
        }

        if (!initialized)
            InitializeView();

        bool overUi = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();

        HandleInput(overUi);
        ApplySmoothTransform();
    }

    private void OnApplicationFocus(bool focusStatus)
    {
        hasAppFocus = focusStatus;
        ApplyFrameRateSettings();
    }

    private void HandleInput(bool overUi)
    {
#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        Keyboard kb = Keyboard.current;

        if (kb != null)
        {
            if (kb.escapeKey.wasPressedThisFrame)
            {
                if (showAdvancedSettings)
                {
                    showAdvancedSettings = false;
                    return;
                }
                if (showSettings)
                {
                    SetSettingsOpen(false);
                    return;
                }
                if (!IsExternalOverlayOpen && IsFullscreen)
                    SetFullscreen(false);
            }

            if (IsAnyOverlayOpen)
            {
                orbiting = false;
                panning = false;
                return;
            }

            if (kb.rKey.wasPressedThisFrame) ResetView();
            if (kb.fKey.wasPressedThisFrame) SetFullscreen(!IsFullscreen);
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

        if (IsAnyOverlayOpen || mouse == null)
        {
            orbiting = false;
            panning = false;
            return;
        }

        var orbitBtn = orbitMouseButton == 2 ? mouse.middleButton : mouse.rightButton;
        Vector2 pointerPosition = mouse.position.ReadValue();
        bool overControls = overUi || IsPointerOverToolbar(pointerPosition);

        if (orbitBtn.wasPressedThisFrame)
            orbiting = !overControls;
        if (orbitBtn.wasReleasedThisFrame)
            orbiting = false;

        if (mouse.middleButton.wasPressedThisFrame && orbitMouseButton != 2)
            panning = !overControls;
        if (mouse.middleButton.wasReleasedThisFrame)
            panning = false;

        Vector2 mouseDelta = mouse.delta.ReadValue();
        if (orbiting) Orbit(mouseDelta);
        if (panning) Pan(mouseDelta);

        float scroll = mouse.scroll.ReadValue().y / 120f;
        if (Mathf.Abs(scroll) > Mathf.Epsilon && !overControls)
            Zoom(scroll);

#elif ENABLE_LEGACY_INPUT_MANAGER
        if (Input.GetKeyDown(KeyCode.Escape))
        {
            if (showAdvancedSettings)
            {
                showAdvancedSettings = false;
                return;
            }
            if (showSettings)
            {
                SetSettingsOpen(false);
                return;
            }
            if (!IsExternalOverlayOpen && IsFullscreen)
                SetFullscreen(false);
        }

        if (IsAnyOverlayOpen)
        {
            orbiting = false;
            panning = false;
            return;
        }

        if (Input.GetKeyDown(KeyCode.R)) ResetView();
        if (Input.GetKeyDown(KeyCode.F)) SetFullscreen(!IsFullscreen);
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

        bool overControls = overUi || IsPointerOverToolbar(Input.mousePosition);
        if (Input.GetMouseButtonDown(orbitMouseButton))
            orbiting = !overControls;
        if (Input.GetMouseButtonUp(orbitMouseButton))
            orbiting = false;

        if (orbitMouseButton != 2 && Input.GetMouseButtonDown(2)) panning = !overControls;
        if (Input.GetMouseButtonUp(2)) panning = false;

        Vector2 mouseDelta = new Vector2(Input.GetAxis("Mouse X") * 15f, Input.GetAxis("Mouse Y") * 15f);
        if (orbiting) Orbit(mouseDelta);
        if (panning) Pan(mouseDelta);

        float scroll = Input.GetAxis("Mouse ScrollWheel");
        if (Mathf.Abs(scroll) > Mathf.Epsilon && !overControls)
            Zoom(scroll);
#endif
    }

    private void OnGUI()
    {
        if (sceneCamera == null || (!XRSettings.isDeviceActive && SessionRoleSelectionView.IsChoosingRole))
            return;

        InitStyles();

        // Draw toolbar above drawers (-26) and Settings modal (-35) above everything except Role Picker (-45)
        GUI.depth = showSettings ? -35 : -26;

        const float margin = 12f;
        float barWidth = Mathf.Min(640f, Screen.width - margin * 2f);
        const float barHeight = 46f;
        const float iconButtonWidth = 32f;
        float left = Screen.width - barWidth - margin;

        bool showHelpBox = showHelp && !IsAnyOverlayOpen && !XRSettings.isDeviceActive;
        toolbarBounds = new Rect(left, margin, barWidth, showHelpBox ? 172f : barHeight);
        activeToolbarBounds = IsAnyOverlayOpen
            ? new Rect(0f, 0f, Screen.width, Screen.height)
            : toolbarBounds;

        // Compact top-right toolbar
        GUI.Box(new Rect(left, margin, barWidth, barHeight), GUIContent.none, panelStyle);
        GUI.Label(new Rect(left + 12f, margin + 12f, 80f, 22f), "SCENE VIEW", sectionHeaderStyle);

        float settingsLeft = left + barWidth - 10f - iconButtonWidth;
        float profileLeft = settingsLeft - 4f - iconButtonWidth;
        float buttonLeft = left + 94f;
        float availableButtonWidth = Mathf.Max(200f, profileLeft - 6f - buttonLeft - 16f);

        float runWidth = availableButtonWidth * 0.215f;
        float resetWidth = availableButtonWidth * 0.205f;
        float displayWidth = availableButtonWidth * 0.185f;
        float helpWidth = availableButtonWidth * 0.175f;
        float modeWidth = availableButtonWidth - runWidth - resetWidth - displayWidth - helpWidth;

        float runLeft = buttonLeft;
        float resetLeft = runLeft + runWidth + 4f;
        float displayLeft = resetLeft + resetWidth + 4f;
        float helpLeft = displayLeft + displayWidth + 4f;
        float modeLeft = helpLeft + helpWidth + 4f;

        if (!XRSettings.isDeviceActive && GUI.Button(new Rect(runLeft, margin + 8f, runWidth, 30f), "Run Industry", toolbarButtonStyle))
            PlayIndustryAnimation();

        if (!XRSettings.isDeviceActive && GUI.Button(new Rect(resetLeft, margin + 8f, resetWidth, 30f), "Reset Scene", toolbarButtonStyle))
            ResetSceneObjects();

        if (!XRSettings.isDeviceActive && GUI.Button(new Rect(displayLeft, margin + 8f, displayWidth, 30f),
                IsFullscreen ? "Windowed" : "Fullscreen", toolbarButtonStyle))
            SetFullscreen(!IsFullscreen);

        if (!XRSettings.isDeviceActive && GUI.Button(new Rect(helpLeft, margin + 8f, helpWidth, 30f),
                showHelp ? "Close ?" : "? Controls", toolbarButtonStyle))
            showHelp = !showHelp;

        string modeLabel = XRSettings.isDeviceActive ? "Desktop (X)" : "Enter VR (F8)";
        if (GUI.Button(new Rect(modeLeft, margin + 8f, modeWidth, 30f), modeLabel, toolbarButtonStyle))
            ToggleXrMode();

        if (XRSettings.isDeviceActive)
            return;

        // Profile / Home Dashboard Icon Button
        Texture2D pIcon = profileIcon != null ? profileIcon : generatedProfileIcon;
        GUIContent profileContent = pIcon != null
            ? new GUIContent(pIcon, "Profile & Home Dashboard")
            : new GUIContent("P", "Profile & Home Dashboard");

        if (GUI.Button(new Rect(profileLeft, margin + 8f, iconButtonWidth, 30f), profileContent, iconButtonStyle))
        {
            if (showSettings)
                SetSettingsOpen(false);
            OnProfileButtonClicked?.Invoke();
        }

        // Settings Gear Icon Button
        Texture2D sIcon = settingsIcon != null ? settingsIcon : generatedSettingsIcon;
        GUIContent gearContent = sIcon != null
            ? new GUIContent(sIcon, "Settings")
            : new GUIContent("S", "Settings");

        if (GUI.Button(new Rect(settingsLeft, margin + 8f, iconButtonWidth, 30f), gearContent, iconButtonStyle))
            SetSettingsOpen(!showSettings);

        if (showHelpBox)
        {
            GUI.Box(new Rect(left, margin + barHeight + 6f, barWidth, 120f), GUIContent.none, panelStyle);
            GUILayout.BeginArea(new Rect(left + 14f, margin + barHeight + 14f, barWidth - 28f, 106f));
            GUILayout.Label("SCENE NAVIGATION CONTROLS", sectionHeaderStyle);
            GUILayout.Space(4f);
            GUILayout.Label("Right-drag: orbit     ·     Middle-drag: pan     ·     Scroll: zoom", labelStyle);
            GUILayout.Label("WASD / Arrows: move     ·     Q / E: down / up     ·     Shift: sprint", labelStyle);
            GUILayout.Label("R: reset view     ·     F: fullscreen     ·     H: toggle help     ·     Esc: windowed", labelStyle);
            GUILayout.EndArea();
        }

        if (showSettings)
        {
            if (showAdvancedSettings)
                DrawAdvancedSettingsOverlay();
            else
                DrawSettingsOverlay();
        }
    }

    private void DrawSettingsOverlay()
    {
        GUI.Box(new Rect(0f, 0f, Screen.width, Screen.height), GUIContent.none, backdropStyle);

        float modalWidth = Mathf.Min(580f, Screen.width - 40f);
        float modalHeight = Mathf.Min(560f, Screen.height - 40f);
        float modalLeft = (Screen.width - modalWidth) * 0.5f;
        float modalTop = (Screen.height - modalHeight) * 0.5f;

        Rect modalRect = new Rect(modalLeft, modalTop, modalWidth, modalHeight);
        GUI.Box(modalRect, GUIContent.none, modalStyle);
        IndustrialUiTheme.DrawAccentStrip(modalRect, IndustrialUiTheme.AccentStudent, 3f);

        GUILayout.BeginArea(new Rect(modalLeft + 20f, modalTop + 16f, modalWidth - 40f, modalHeight - 32f));

        // Modal Header
        GUILayout.BeginHorizontal();
        GUILayout.Label("Application Settings", headerStyle);
        GUILayout.FlexibleSpace();
        if (GUILayout.Button("✕", buttonStyle, GUILayout.Width(32f), GUILayout.Height(28f)))
            SetSettingsOpen(false);
        GUILayout.EndHorizontal();

        GUILayout.Space(10f);

        settingsScrollPosition = GUILayout.BeginScrollView(settingsScrollPosition);

        // --- 1. Smart Recommendation ---
        if (OnDrawCustomSettings != null)
        {
            BeginSettingsSection("SMART RECOMMENDATION");
            OnDrawCustomSettings.Invoke();
            EndSettingsSection();
        }

        // --- 2. Graphics & Audio ---
        BeginSettingsSection("GRAPHICS & AUDIO");

        string[] qualityNames = QualitySettings.names;
        if (qualityNames != null && qualityNames.Length > 0)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Quality Preset", labelStyle, GUILayout.Width(165f));
            int currentQuality = QualitySettings.GetQualityLevel();
            for (int i = 0; i < qualityNames.Length; i++)
            {
                bool isCurrent = currentQuality == i;
                bool clicked = GUILayout.Toggle(isCurrent, qualityNames[i], buttonStyle, GUILayout.Height(24f));
                if (clicked && !isCurrent)
                {
                    QualitySettings.SetQualityLevel(i, true);
                    MarkSettingsDirty();
                }
            }
            GUILayout.EndHorizontal();
            GUILayout.Space(6f);
        }

        float newVolume = DrawSliderRow("Master Volume", AudioListener.volume, 0f, 1f, "P0");
        if (!Mathf.Approximately(newVolume, AudioListener.volume))
        {
            AudioListener.volume = newVolume;
            MarkSettingsDirty();
        }

        EndSettingsSection();

        // --- 3. Camera Controls ---
        BeginSettingsSection("CAMERA CONTROLS");

        float newFov = DrawSliderRow("Field of View", fieldOfView, 30f, 90f, "F0", "°");
        if (!Mathf.Approximately(newFov, fieldOfView))
        {
            fieldOfView = newFov;
            if (sceneCamera != null)
                sceneCamera.fieldOfView = fieldOfView;
            MarkSettingsDirty();
        }

        orbitSensitivity = DrawTrackedSliderRow("Orbit Sensitivity", orbitSensitivity, 0.05f, 1f, "F2");
        panSensitivity = DrawTrackedSliderRow("Pan Sensitivity", panSensitivity, 0.1f, 3f, "F2");
        zoomSensitivity = DrawTrackedSliderRow("Zoom Sensitivity", zoomSensitivity, 0.05f, 0.5f, "F2");

        GUILayout.Space(4f);
        GUILayout.BeginHorizontal();
        GUILayout.Label("Vertical Orbit Axis", labelStyle, GUILayout.Width(165f));
        bool newInvertY = GUILayout.Toggle(invertOrbitY, invertOrbitY ? "Inverted" : "Standard", buttonStyle, GUILayout.Height(25f));
        if (newInvertY != invertOrbitY)
        {
            invertOrbitY = newInvertY;
            MarkSettingsDirty();
        }
        GUILayout.EndHorizontal();

        EndSettingsSection();

        GUILayout.EndScrollView();

        GUILayout.Space(12f);

        // Footer actions
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Restore Defaults", buttonStyle, GUILayout.Width(135f), GUILayout.Height(32f)))
            RestoreDefaultSettings();

        GUILayout.Space(8f);

        if (GUILayout.Button("Advanced Settings ▸", buttonStyle, GUILayout.Width(160f), GUILayout.Height(32f)))
            showAdvancedSettings = true;

        GUILayout.FlexibleSpace();

        if (GUILayout.Button("Done", IndustrialUiTheme.PrimaryButton, GUILayout.Width(100f), GUILayout.Height(32f)))
            SetSettingsOpen(false);
        GUILayout.EndHorizontal();

        GUILayout.EndArea();
    }

    private void DrawAdvancedSettingsOverlay()
    {
        GUI.Box(new Rect(0f, 0f, Screen.width, Screen.height), GUIContent.none, backdropStyle);

        float modalWidth = Mathf.Min(600f, Screen.width - 40f);
        float modalHeight = Mathf.Min(560f, Screen.height - 40f);
        float modalLeft = (Screen.width - modalWidth) * 0.5f;
        float modalTop = (Screen.height - modalHeight) * 0.5f;

        Rect modalRect = new Rect(modalLeft, modalTop, modalWidth, modalHeight);
        GUI.Box(modalRect, GUIContent.none, modalStyle);
        IndustrialUiTheme.DrawAccentStrip(modalRect, IndustrialUiTheme.AccentStudent, 3f);

        GUILayout.BeginArea(new Rect(modalLeft + 20f, modalTop + 16f, modalWidth - 40f, modalHeight - 32f));

        // Advanced Panel Header
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("← Back", buttonStyle, GUILayout.Width(72f), GUILayout.Height(28f)))
            showAdvancedSettings = false;
        GUILayout.Space(10f);
        GUILayout.Label("Advanced Settings", headerStyle);
        GUILayout.FlexibleSpace();
        if (GUILayout.Button("✕", buttonStyle, GUILayout.Width(32f), GUILayout.Height(28f)))
            SetSettingsOpen(false);
        GUILayout.EndHorizontal();

        GUILayout.Space(10f);

        advancedScrollPosition = GUILayout.BeginScrollView(advancedScrollPosition);

        // --- 1. Performance & Frame Rate ---
        BeginSettingsSection("PERFORMANCE & FRAME RATE");

        GUILayout.BeginHorizontal();
        GUILayout.Label("VSync", labelStyle, GUILayout.Width(165f));
        bool newVsync = GUILayout.Toggle(vsyncEnabled, vsyncEnabled ? "On (Sync to Monitor)" : "Off (Custom FPS Cap)", buttonStyle, GUILayout.Height(25f));
        if (newVsync != vsyncEnabled)
        {
            vsyncEnabled = newVsync;
            ApplyFrameRateSettings();
            MarkSettingsDirty();
        }
        GUILayout.EndHorizontal();

        GUILayout.Space(4f);
        GUI.enabled = !vsyncEnabled;
        GUILayout.BeginHorizontal();
        GUILayout.Label("Target Frame Rate", labelStyle, GUILayout.Width(165f));
        foreach (int fps in FrameRatePresets)
        {
            string fpsLabel = fps < 0 ? "Unlimited" : $"{fps}";
            bool isSelected = !vsyncEnabled && selectedTargetFps == fps;
            bool clicked = GUILayout.Toggle(isSelected, fpsLabel, buttonStyle, GUILayout.Height(24f));
            if (clicked && !isSelected)
            {
                selectedTargetFps = fps;
                ApplyFrameRateSettings();
                MarkSettingsDirty();
            }
        }
        GUILayout.EndHorizontal();
        GUI.enabled = true;

        GUILayout.Space(4f);
        GUILayout.BeginHorizontal();
        GUILayout.Label("Unfocused Window", labelStyle, GUILayout.Width(165f));
        bool newCapBg = GUILayout.Toggle(capBackgroundFps, capBackgroundFps ? "Throttle to 15 FPS" : "Keep Full FPS", buttonStyle, GUILayout.Height(24f));
        if (newCapBg != capBackgroundFps)
        {
            capBackgroundFps = newCapBg;
            ApplyFrameRateSettings();
            MarkSettingsDirty();
        }
        GUILayout.EndHorizontal();

        EndSettingsSection();

        // --- 2. Rendering & Shadows ---
        BeginSettingsSection("RENDERING & SHADOWS");

        GUILayout.BeginHorizontal();
        GUILayout.Label("Anti-Aliasing (MSAA)", labelStyle, GUILayout.Width(165f));
        int currentAa = QualitySettings.antiAliasing;
        for (int i = 0; i < AntiAliasingPresets.Length; i++)
        {
            int aaVal = AntiAliasingPresets[i];
            bool isCurrent = currentAa == aaVal;
            bool clicked = GUILayout.Toggle(isCurrent, AntiAliasingLabels[i], buttonStyle, GUILayout.Height(24f));
            if (clicked && !isCurrent)
            {
                QualitySettings.antiAliasing = aaVal;
                MarkSettingsDirty();
            }
        }
        GUILayout.EndHorizontal();

        GUILayout.Space(4f);
        GUILayout.BeginHorizontal();
        GUILayout.Label("Shadows", labelStyle, GUILayout.Width(165f));
        DrawShadowButton("All", ShadowQuality.All);
        DrawShadowButton("Hard Only", ShadowQuality.HardOnly);
        DrawShadowButton("Off", ShadowQuality.Disable);
        GUILayout.EndHorizontal();

        EndSettingsSection();

        // --- 3. Navigation & Input Tuning ---
        BeginSettingsSection("NAVIGATION & INPUT TUNING");

        smoothTime = DrawTrackedSliderRow("Camera Smoothing", smoothTime, 2f, 30f, "F0");
        keyboardMoveSpeed = DrawTrackedSliderRow("Keyboard Move Speed", keyboardMoveSpeed, 1f, 20f, "F1");
        sprintMultiplier = DrawTrackedSliderRow("Sprint Multiplier", sprintMultiplier, 1f, 5f, "F1");

        GUILayout.Space(4f);
        GUILayout.BeginHorizontal();
        GUILayout.Label("Orbit Mouse Button", labelStyle, GUILayout.Width(165f));
        string orbitButtonLabel = orbitMouseButton == 2 ? "Middle Click" : "Right Click";
        if (GUILayout.Button(orbitButtonLabel, buttonStyle, GUILayout.Height(25f)))
        {
            orbitMouseButton = orbitMouseButton == 1 ? 2 : 1;
            MarkSettingsDirty();
        }
        GUILayout.EndHorizontal();

        EndSettingsSection();

        GUILayout.EndScrollView();

        GUILayout.Space(12f);

        // Footer actions
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("← Back to Settings", buttonStyle, GUILayout.Width(155f), GUILayout.Height(32f)))
            showAdvancedSettings = false;

        GUILayout.Space(8f);

        if (GUILayout.Button("Restore Defaults", buttonStyle, GUILayout.Width(135f), GUILayout.Height(32f)))
            RestoreDefaultSettings();

        GUILayout.FlexibleSpace();

        if (GUILayout.Button("Done", IndustrialUiTheme.PrimaryButton, GUILayout.Width(100f), GUILayout.Height(32f)))
            SetSettingsOpen(false);
        GUILayout.EndHorizontal();

        GUILayout.EndArea();
    }

    private void BeginSettingsSection(string title)
    {
        GUILayout.BeginVertical(sectionBoxStyle);
        GUILayout.Label(title, sectionHeaderStyle);
        GUILayout.Space(6f);
    }

    private void EndSettingsSection()
    {
        GUILayout.EndVertical();
        GUILayout.Space(10f);
    }

    private void DrawShadowButton(string label, ShadowQuality quality)
    {
        bool isCurrent = QualitySettings.shadows == quality;
        bool clicked = GUILayout.Toggle(isCurrent, label, buttonStyle, GUILayout.Height(24f));
        if (clicked && !isCurrent)
        {
            QualitySettings.shadows = quality;
            MarkSettingsDirty();
        }
    }

    private float DrawTrackedSliderRow(string label, float value, float min, float max, string format, string suffix = "")
    {
        float updated = DrawSliderRow(label, value, min, max, format, suffix);
        if (!Mathf.Approximately(updated, value))
            MarkSettingsDirty();
        return updated;
    }

    private float DrawSliderRow(string label, float value, float min, float max, string format, string suffix = "")
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(label, labelStyle, GUILayout.Width(165f));
        value = GUILayout.HorizontalSlider(value, min, max);
        GUILayout.Space(8f);
        GUILayout.Label(value.ToString(format) + suffix, labelStyle, GUILayout.Width(50f));
        GUILayout.EndHorizontal();
        GUILayout.Space(2f);
        return value;
    }

    private void CacheInspectorDefaults()
    {
        defaultOrbitSensitivity = orbitSensitivity;
        defaultInvertOrbitY = invertOrbitY;
        defaultPanSensitivity = panSensitivity;
        defaultZoomSensitivity = zoomSensitivity;
        defaultKeyboardMoveSpeed = keyboardMoveSpeed;
        defaultSprintMultiplier = sprintMultiplier;
        defaultSmoothTime = smoothTime;
        defaultOrbitMouseButton = orbitMouseButton;
        defaultQualityLevel = QualitySettings.GetQualityLevel();
        defaultAntiAliasing = QualitySettings.antiAliasing;
        defaultShadows = QualitySettings.shadows;
    }

    private void RestoreDefaultSettings()
    {
        orbitSensitivity = defaultOrbitSensitivity;
        invertOrbitY = defaultInvertOrbitY;
        panSensitivity = defaultPanSensitivity;
        zoomSensitivity = defaultZoomSensitivity;
        keyboardMoveSpeed = defaultKeyboardMoveSpeed;
        sprintMultiplier = defaultSprintMultiplier;
        smoothTime = defaultSmoothTime;
        orbitMouseButton = defaultOrbitMouseButton;

        fieldOfView = defaultFieldOfView;
        if (sceneCamera != null)
            sceneCamera.fieldOfView = fieldOfView;

        selectedWindowWidth = Mathf.Min(1280, Screen.currentResolution.width);
        selectedWindowHeight = Mathf.Min(720, Screen.currentResolution.height);
        vsyncEnabled = true;
        selectedTargetFps = 60;
        capBackgroundFps = true;
        ApplyFrameRateSettings();

        QualitySettings.SetQualityLevel(defaultQualityLevel, true);
        QualitySettings.antiAliasing = defaultAntiAliasing;
        QualitySettings.shadows = defaultShadows;
        AudioListener.volume = 1f;

        if (persistSettings)
        {
            DeleteSavedSettings();
            settingsDirty = false;
        }
    }

    private void MarkSettingsDirty()
    {
        settingsDirty = true;
    }

    private void SaveSettings()
    {
        if (!persistSettings || !settingsDirty)
            return;

        if (Screen.fullScreenMode == FullScreenMode.Windowed)
        {
            selectedWindowWidth = Screen.width;
            selectedWindowHeight = Screen.height;
        }

        PlayerPrefs.SetInt(PrefPrefix + "WindowWidth", selectedWindowWidth);
        PlayerPrefs.SetInt(PrefPrefix + "WindowHeight", selectedWindowHeight);
        PlayerPrefs.SetInt(PrefPrefix + "FullScreenMode", (int)Screen.fullScreenMode);
        PlayerPrefs.SetInt(PrefPrefix + "VSync", vsyncEnabled ? 1 : 0);
        PlayerPrefs.SetInt(PrefPrefix + "TargetFps", selectedTargetFps);
        PlayerPrefs.SetInt(PrefPrefix + "CapBackgroundFps", capBackgroundFps ? 1 : 0);

        PlayerPrefs.SetInt(PrefPrefix + "QualityLevel", QualitySettings.GetQualityLevel());
        PlayerPrefs.SetInt(PrefPrefix + "AntiAliasing", QualitySettings.antiAliasing);
        PlayerPrefs.SetInt(PrefPrefix + "Shadows", (int)QualitySettings.shadows);

        PlayerPrefs.SetFloat(PrefPrefix + "FieldOfView", fieldOfView);
        PlayerPrefs.SetFloat(PrefPrefix + "SmoothTime", smoothTime);
        PlayerPrefs.SetFloat(PrefPrefix + "OrbitSensitivity", orbitSensitivity);
        PlayerPrefs.SetInt(PrefPrefix + "InvertOrbitY", invertOrbitY ? 1 : 0);
        PlayerPrefs.SetFloat(PrefPrefix + "PanSensitivity", panSensitivity);
        PlayerPrefs.SetFloat(PrefPrefix + "ZoomSensitivity", zoomSensitivity);
        PlayerPrefs.SetFloat(PrefPrefix + "KeyboardMoveSpeed", keyboardMoveSpeed);
        PlayerPrefs.SetFloat(PrefPrefix + "SprintMultiplier", sprintMultiplier);
        PlayerPrefs.SetInt(PrefPrefix + "OrbitMouseButton", orbitMouseButton);
        PlayerPrefs.SetFloat(PrefPrefix + "MasterVolume", AudioListener.volume);

        PlayerPrefs.Save();
        settingsDirty = false;
    }

    private void LoadSettings()
    {
        selectedWindowWidth = PlayerPrefs.GetInt(PrefPrefix + "WindowWidth", selectedWindowWidth);
        selectedWindowHeight = PlayerPrefs.GetInt(PrefPrefix + "WindowHeight", selectedWindowHeight);

        if (PlayerPrefs.HasKey(PrefPrefix + "FullScreenMode"))
        {
            FullScreenMode savedMode = (FullScreenMode)PlayerPrefs.GetInt(PrefPrefix + "FullScreenMode", (int)Screen.fullScreenMode);
            ApplyDisplayMode(savedMode);
        }

        vsyncEnabled = PlayerPrefs.GetInt(PrefPrefix + "VSync", vsyncEnabled ? 1 : 0) == 1;
        selectedTargetFps = PlayerPrefs.GetInt(PrefPrefix + "TargetFps", selectedTargetFps);
        capBackgroundFps = PlayerPrefs.GetInt(PrefPrefix + "CapBackgroundFps", capBackgroundFps ? 1 : 0) == 1;

        if (PlayerPrefs.HasKey(PrefPrefix + "QualityLevel"))
        {
            int savedQuality = Mathf.Clamp(PlayerPrefs.GetInt(PrefPrefix + "QualityLevel"), 0, Mathf.Max(0, QualitySettings.names.Length - 1));
            QualitySettings.SetQualityLevel(savedQuality, true);
        }

        if (PlayerPrefs.HasKey(PrefPrefix + "AntiAliasing"))
            QualitySettings.antiAliasing = PlayerPrefs.GetInt(PrefPrefix + "AntiAliasing", QualitySettings.antiAliasing);

        if (PlayerPrefs.HasKey(PrefPrefix + "Shadows"))
            QualitySettings.shadows = (ShadowQuality)PlayerPrefs.GetInt(PrefPrefix + "Shadows", (int)QualitySettings.shadows);

        smoothTime = PlayerPrefs.GetFloat(PrefPrefix + "SmoothTime", smoothTime);
        orbitSensitivity = PlayerPrefs.GetFloat(PrefPrefix + "OrbitSensitivity", orbitSensitivity);
        invertOrbitY = PlayerPrefs.GetInt(PrefPrefix + "InvertOrbitY", invertOrbitY ? 1 : 0) == 1;
        panSensitivity = PlayerPrefs.GetFloat(PrefPrefix + "PanSensitivity", panSensitivity);
        zoomSensitivity = PlayerPrefs.GetFloat(PrefPrefix + "ZoomSensitivity", zoomSensitivity);
        keyboardMoveSpeed = PlayerPrefs.GetFloat(PrefPrefix + "KeyboardMoveSpeed", keyboardMoveSpeed);
        sprintMultiplier = PlayerPrefs.GetFloat(PrefPrefix + "SprintMultiplier", sprintMultiplier);
        orbitMouseButton = Mathf.Clamp(PlayerPrefs.GetInt(PrefPrefix + "OrbitMouseButton", orbitMouseButton), 1, 2);
        AudioListener.volume = Mathf.Clamp01(PlayerPrefs.GetFloat(PrefPrefix + "MasterVolume", AudioListener.volume));
    }

    private static void DeleteSavedSettings()
    {
        string[] keys =
        {
            "WindowWidth", "WindowHeight", "FullScreenMode",
            "VSync", "TargetFps", "CapBackgroundFps",
            "QualityLevel", "AntiAliasing", "Shadows",
            "FieldOfView", "SmoothTime", "OrbitSensitivity", "InvertOrbitY",
            "PanSensitivity", "ZoomSensitivity", "KeyboardMoveSpeed",
            "SprintMultiplier", "OrbitMouseButton", "MasterVolume"
        };

        foreach (string key in keys)
            PlayerPrefs.DeleteKey(PrefPrefix + key);

        PlayerPrefs.Save();
    }

    private void ApplyFrameRateSettings()
    {
        if (capBackgroundFps)
            Application.runInBackground = true;

        if (!hasAppFocus && capBackgroundFps)
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 15;
            return;
        }

        if (vsyncEnabled)
        {
            QualitySettings.vSyncCount = 1;
            Application.targetFrameRate = -1;
        }
        else
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = selectedTargetFps;
        }
    }

    private void ApplyDisplayMode(FullScreenMode mode)
    {
        if (mode == FullScreenMode.Windowed)
        {
            int maxW = Screen.currentResolution.width;
            int maxH = Screen.currentResolution.height;
            int width = Mathf.Clamp(selectedWindowWidth, 800, maxW);
            int height = Mathf.Clamp(selectedWindowHeight, 600, maxH);
            Screen.SetResolution(width, height, FullScreenMode.Windowed);
            return;
        }

        if (Screen.fullScreenMode == FullScreenMode.Windowed)
        {
            selectedWindowWidth = Screen.width;
            selectedWindowHeight = Screen.height;
        }

        Resolution display = Screen.currentResolution;
        Screen.SetResolution(display.width, display.height, mode);
    }

    private void SetFullscreen(bool fullscreen)
    {
        ApplyDisplayMode(fullscreen ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed);
        MarkSettingsDirty();
        SaveSettings();
    }

    private void SetSettingsOpen(bool open)
    {
        if (showSettings && !open)
            SaveSettings();

        showSettings = open;
        if (!open)
            showAdvancedSettings = false;

        IsSettingsOpen = open;
        if (open)
        {
            orbiting = false;
            panning = false;
        }
    }

    private void InitStyles()
    {
        IndustrialUiTheme.EnsureInitialized();
        if (panelStyle != null) return;

        if (profileIcon == null && generatedProfileIcon == null)
            generatedProfileIcon = CreateProfileTexture(20);

        if (settingsIcon == null && generatedSettingsIcon == null)
            generatedSettingsIcon = CreateGearTexture(20);

        panelStyle = IndustrialUiTheme.TopBar;
        backdropStyle = IndustrialUiTheme.Backdrop;
        modalStyle = IndustrialUiTheme.Window;
        sectionBoxStyle = IndustrialUiTheme.Card;
        headerStyle = IndustrialUiTheme.Heading;
        sectionHeaderStyle = IndustrialUiTheme.SectionLabel;
        labelStyle = IndustrialUiTheme.Body;

        buttonStyle = new GUIStyle(IndustrialUiTheme.ButtonNoWrap);
        buttonStyle.onNormal.background = IndustrialUiTheme.PrimaryButton.normal.background;
        buttonStyle.onNormal.textColor = Color.white;
        buttonStyle.onHover.background = IndustrialUiTheme.PrimaryButton.hover.background;
        buttonStyle.onHover.textColor = Color.white;
        buttonStyle.onActive.background = IndustrialUiTheme.PrimaryButton.active.background;
        buttonStyle.onActive.textColor = Color.white;

        toolbarButtonStyle = new GUIStyle(buttonStyle) { padding = new RectOffset(6, 6, 4, 4) };
        iconButtonStyle = new GUIStyle(buttonStyle) { padding = new RectOffset(5, 5, 4, 4) };
    }

    private static Texture2D CreateProfileTexture(int size)
    {
        Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        tex.name = "Profile Dashboard Icon";
        tex.hideFlags = HideFlags.HideAndDontSave;
        tex.filterMode = FilterMode.Bilinear;

        float centerX = (size - 1) * 0.5f;
        float headCenterY = size * 0.66f;
        float headRadius = size * 0.19f;
        float bodyCenterY = size * 0.14f;
        float bodyRadiusX = size * 0.36f;
        float bodyRadiusY = size * 0.28f;
        Color iconColor = new Color(0.92f, 0.94f, 0.96f, 1f);

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = x - centerX;
                float dyHead = y - headCenterY;
                bool inHead = (dx * dx + dyHead * dyHead) <= (headRadius * headRadius);

                float nx = dx / bodyRadiusX;
                float ny = (y - bodyCenterY) / bodyRadiusY;
                bool inShoulders = y >= size * 0.12f && (nx * nx + ny * ny) <= 1f;

                tex.SetPixel(x, y, (inHead || inShoulders) ? iconColor : Color.clear);
            }
        }

        tex.Apply();
        return tex;
    }

    private static Texture2D CreateGearTexture(int size)
    {
        Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
        tex.name = "Settings Gear Icon";
        tex.hideFlags = HideFlags.HideAndDontSave;
        tex.filterMode = FilterMode.Bilinear;

        float center = (size - 1) * 0.5f;
        Color iconColor = new Color(0.92f, 0.94f, 0.96f, 1f);

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = x - center;
                float dy = y - center;
                float dist = Mathf.Sqrt(dx * dx + dy * dy);
                float angle = Mathf.Atan2(dy, dx);

                bool inHole = dist < size * 0.16f;
                bool inRing = dist <= size * 0.34f;
                bool inTooth = dist <= size * 0.46f && Mathf.Cos(angle * 8f) > 0.25f;

                tex.SetPixel(x, y, (!inHole && (inRing || inTooth)) ? iconColor : Color.clear);
            }
        }

        tex.Apply();
        return tex;
    }

    private bool IsPointerOverToolbar(Vector2 pointerPosition)
    {
        return IsPointerOverToolbarAt(pointerPosition);
    }

    /// <summary>Lets 3D HMI input avoid treating clicks on the toolbar, settings overlay, or external overlays as screen presses.</summary>
    public static bool IsPointerOverToolbarAt(Vector2 pointerPosition)
    {
        if (IsAnyOverlayOpen)
            return true;

        if (activeToolbarBounds.width <= 0f)
            return false;

        Vector2 guiPosition = new Vector2(pointerPosition.x, Screen.height - pointerPosition.y);
        return activeToolbarBounds.Contains(guiPosition);
    }

    private bool IsFullscreen => Screen.fullScreenMode != FullScreenMode.Windowed;

    private bool WasModeTogglePressed()
    {
        if (XRSettings.isDeviceActive)
        {
            UnityEngine.XR.InputDevice leftController = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            bool buttonPressed = false;
            bool pressed = leftController.isValid
                && leftController.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primaryButton, out buttonPressed)
                && buttonPressed;
            bool pressedThisFrame = pressed && !xrModeButtonPressed;
            xrModeButtonPressed = pressed;
            if (pressedThisFrame)
                return true;
        }
        else
        {
            xrModeButtonPressed = false;
        }

#if ENABLE_INPUT_SYSTEM
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null && keyboard.f8Key.wasPressedThisFrame)
            return true;
#endif
#if ENABLE_LEGACY_INPUT_MANAGER
        if (Input.GetKeyDown(KeyCode.F8))
            return true;
#endif
        return false;
    }

    private void ToggleXrMode()
    {
        XRManagerSettings manager = XRGeneralSettings.Instance != null
            ? XRGeneralSettings.Instance.Manager
            : null;
        if (manager == null)
        {
            Debug.LogError("[DesktopSceneNavigation] XR mode cannot be changed because XR Management is not configured.", this);
            return;
        }

        if (XRSettings.isDeviceActive)
        {
            manager.StopSubsystems();
            orbiting = false;
            panning = false;
            SetSettingsOpen(false);
            RestoreInitialCameraPose();
            initialized = false;
            Debug.Log("[DesktopSceneNavigation] Switched to desktop camera mode.", this);
            return;
        }

        if (!manager.isInitializationComplete)
            manager.InitializeLoaderSync();

        if (manager.activeLoader == null)
        {
            Debug.LogError("[DesktopSceneNavigation] XR mode could not start because no XR loader is available. Check the OpenXR runtime and headset connection.", this);
            return;
        }

        manager.StartSubsystems();

        if (!XRSettings.isDeviceActive)
            Debug.LogWarning("[DesktopSceneNavigation] XR subsystems started, but no active headset display was detected.", this);
        else
            Debug.Log("[DesktopSceneNavigation] Switched to VR camera mode.", this);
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
        RestoreInitialCameraPose();
        initialPosition = sceneCamera.transform.position;
        initialRotation = sceneCamera.transform.rotation;
        targetDistance = currentDistance = Mathf.Clamp(5f, minDistance, maxDistance);
        targetPivot = currentPivot = initialPosition + (initialRotation * Vector3.forward) * targetDistance;

        Vector3 angles = initialRotation.eulerAngles;
        targetYaw = currentYaw = angles.y;
        targetPitch = currentPitch = NormalizeAngle(angles.x);
        orbiting = false;
        panning = false;
        initialized = true;
        ApplySmoothTransform();
    }

    public void ResetSceneObjects()
    {
        StopIndustryAnimationPlayback();

        ScenePlacementManager placementManager = FindAnyObjectByType<ScenePlacementManager>();
        if (placementManager == null)
            Debug.LogWarning("[DesktopSceneNavigation] Scene object reset is unavailable because the placement manager was not created.");
        else
            placementManager.ResetPlaceableObjects();

        ResetView();
    }

    private void Orbit(Vector2 mouseDelta)
    {
        float ySign = invertOrbitY ? 1f : -1f;
        targetYaw += mouseDelta.x * orbitSensitivity;
        targetPitch = Mathf.Clamp(targetPitch + mouseDelta.y * orbitSensitivity * ySign, -85f, 85f);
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
        currentYaw = Mathf.LerpAngle(currentYaw, targetYaw, t);
        currentPitch = Mathf.LerpAngle(currentPitch, targetPitch, t);

        Quaternion rotation = Quaternion.Euler(currentPitch, currentYaw, 0f);
        Vector3 cameraPosition = currentPivot - rotation * Vector3.forward * currentDistance;
        if (cameraRigRoot == null)
        {
            sceneCamera.transform.SetPositionAndRotation(cameraPosition, rotation);
            return;
        }

        cameraRigRoot.rotation = rotation * Quaternion.Inverse(cameraLocalRotationInRig);
        cameraRigRoot.position = cameraPosition - cameraRigRoot.TransformVector(cameraLocalPositionInRig);
    }

    private void StopIndustryAnimationPlayback()
    {
        if (industryAnimationPlayback == null)
            return;

        StopCoroutine(industryAnimationPlayback);
        industryAnimationPlayback = null;
    }

    private bool TryGetIndustryAnimationRoot(out GameObject industryRoot)
    {
        if (industryAnimationClip == null)
            industryAnimationClip = Resources.Load<AnimationClip>("IndustryAnimation");

        if (industryAnimationClip == null)
        {
            Debug.LogError("Industry animation clip was not found at Resources/IndustryAnimation.anim.", this);
            industryRoot = null;
            return false;
        }

        industryRoot = GameObject.Find("ProductionPlantProject");
        if (industryRoot == null)
        {
            Debug.LogError("ProductionPlantProject was not found in the active scene.", this);
            return false;
        }

        return true;
    }

    private void InitializeIndustryAnimationPoseOffsets(GameObject industryRoot)
    {
        if (industryAnimationPoseOffsetsInitialized)
            return;

        Transform[] transforms = industryRoot.GetComponentsInChildren<Transform>(true);
        Vector3[] originalPositions = new Vector3[transforms.Length];
        Quaternion[] originalRotations = new Quaternion[transforms.Length];
        Vector3[] originalScales = new Vector3[transforms.Length];

        for (int i = 0; i < transforms.Length; i++)
        {
            originalPositions[i] = transforms[i].localPosition;
            originalRotations[i] = transforms[i].localRotation;
            originalScales[i] = transforms[i].localScale;
        }

        industryAnimationClip.SampleAnimation(industryRoot, 0f);
        industryAnimationPoseOffsets.Clear();

        for (int i = 0; i < transforms.Length; i++)
        {
            Transform target = transforms[i];
            if (ShouldAlignIndustryAnimationTransform(target, industryRoot.transform))
            {
                Vector3 positionOffset = originalPositions[i] - target.localPosition;
                Quaternion rotationOffset = originalRotations[i] * Quaternion.Inverse(target.localRotation);
                Vector3 scaleOffset = originalScales[i] - target.localScale;

                if (positionOffset.sqrMagnitude > 0.00000001f ||
                    Quaternion.Angle(rotationOffset, Quaternion.identity) > 0.01f ||
                    scaleOffset.sqrMagnitude > 0.00000001f)
                {
                    industryAnimationPoseOffsets.Add(new IndustryAnimationPoseOffset(
                        target, positionOffset, rotationOffset, scaleOffset));
                }
            }

            target.localPosition = originalPositions[i];
            target.localRotation = originalRotations[i];
            target.localScale = originalScales[i];
        }

        industryAnimationPoseOffsetsInitialized = true;
    }

    private static bool ShouldAlignIndustryAnimationTransform(Transform target, Transform industryRoot)
    {
        if (target.name == "Industrial_Pallet" ||
            (target.parent != null && target.parent.name == "CrateWasher" &&
             target.name.StartsWith("Red_Crate_", StringComparison.Ordinal)))
            return false;

        for (Transform ancestor = target.parent; ancestor != null && ancestor != industryRoot; ancestor = ancestor.parent)
        {
            if (ancestor.name == "PalletedCrates" || ancestor.name == "Sample Bottles")
                return false;
        }

        return true;
    }

    private void ApplyIndustryAnimationPoseOffsets()
    {
        foreach (IndustryAnimationPoseOffset poseOffset in industryAnimationPoseOffsets)
            poseOffset.Apply();
    }

    private void ResetIndustryAnimationToFrameZero()
    {
        if (!TryGetIndustryAnimationRoot(out GameObject industryRoot))
            return;

        InitializeIndustryAnimationPoseOffsets(industryRoot);
        industryAnimationClip.SampleAnimation(industryRoot, 0f);
        ApplyIndustryAnimationPoseOffsets();
    }

    private void PlayIndustryAnimation()
    {
        if (!TryGetIndustryAnimationRoot(out GameObject industryRoot))
            return;

        InitializeIndustryAnimationPoseOffsets(industryRoot);

        if (industryAnimationPlayback != null)
            StopCoroutine(industryAnimationPlayback);

        industryAnimationPlayback = StartCoroutine(PlayIndustryAnimationUnscaled(industryRoot));
    }

    private IEnumerator PlayIndustryAnimationUnscaled(GameObject industryRoot)
    {
        float time = 0f;
        while (industryRoot != null)
        {
            industryAnimationClip.SampleAnimation(industryRoot, time);
            ApplyIndustryAnimationPoseOffsets();
            time += Time.unscaledDeltaTime;
            if (time >= industryAnimationClip.length)
                time = 0f;

            yield return null;
        }

        industryAnimationPlayback = null;
    }

    private static float NormalizeAngle(float angle)
    {
        if (angle > 180f) angle -= 360f;
        return angle;
    }

    private void OnApplicationQuit()
    {
        SaveSettings();
    }

    private void OnDestroy()
    {
        SaveSettings();
        IsSettingsOpen = false;
        showAdvancedSettings = false;
        ClearOverlaySources();
        if (generatedProfileIcon != null) Destroy(generatedProfileIcon);
        if (generatedSettingsIcon != null) Destroy(generatedSettingsIcon);
    }

    public void ApplyRecommendedProfile(RecommendedSettingsProfile rec)
    {
        vsyncEnabled = rec.UseVSync;
        selectedTargetFps = rec.TargetFps;
        capBackgroundFps = rec.CapBackgroundFps;
        ApplyFrameRateSettings();

        QualitySettings.SetQualityLevel(rec.QualityLevel, true);
        QualitySettings.antiAliasing = rec.AntiAliasing;
        QualitySettings.shadows = rec.Shadows;

        orbitSensitivity = rec.OrbitSensitivity;
        zoomSensitivity = rec.ZoomSensitivity;
        smoothTime = rec.SmoothTime;

        MarkSettingsDirty();
        SaveSettings();
    }
}