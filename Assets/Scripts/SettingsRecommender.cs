using System;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.EventSystems;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

public struct RecommendedSettingsProfile
{
    public string HardwareTierLabel;
    public string UsageSummary;
    public FullScreenMode DisplayMode;
    public int WindowWidth;
    public int WindowHeight;
    public bool UseVSync;
    public int TargetFps;
    public bool CapBackgroundFps;
    public int QualityLevel;
    public int AntiAliasing;
    public ShadowQuality Shadows;
    public float OrbitSensitivity;
    public float ZoomSensitivity;
    public float SmoothTime;
}

/// <summary>
/// Profiles desktop hardware, runtime frame timings, and user interaction patterns
/// to recommend and apply optimal settings inside DesktopSceneNavigation's overlay.
/// </summary>
public class SettingsRecommender : MonoBehaviour
{
    [Header("Recommendation Behavior")]
    [Tooltip("Automatically apply hardware-matched settings on first launch before the user saves custom preferences.")]
    [SerializeField] private bool autoApplyOnFirstLaunch = true;
    [Tooltip("Seconds between runtime FPS and usage re-evaluations.")]
    [SerializeField] private float evaluationInterval = 2.0f;

    private DesktopSceneNavigation navigation;
    private ProfilerRecorder mainThreadRecorder;
    private readonly FrameTiming[] frameTimings = new FrameTiming[1];

    // Rolling FPS ring buffer
    private readonly float[] frameDeltaSamples = new float[180];
    private int sampleIndex;
    private int sampleCount;
    private float nextEvalTime;

    // Usage counters
    private float totalActiveSeconds;
    private float cameraMoveSeconds;
    private float hmiInteractionSeconds;
    private int smallScrollCount;
    private int totalScrollCount;
    private int focusLossCount;

    private float appliedFeedbackUntil;
    private GUIStyle richLabelStyle;
    private GUIStyle subtleStyle;
    private GUIStyle applyButtonStyle;

    public RecommendedSettingsProfile CurrentRecommendation { get; private set; }
    public float MeasuredAverageFps { get; private set; } = 60f;
    public double MeasuredCpuMs { get; private set; }
    public double MeasuredGpuMs { get; private set; }

    private void Awake()
    {
        navigation = GetComponent<DesktopSceneNavigation>();
        if (navigation == null)
            navigation = FindAnyObjectByType<DesktopSceneNavigation>();

        CurrentRecommendation = EvaluateRecommendations();
    }

    private void Start()
    {
        if (navigation == null)
            navigation = FindAnyObjectByType<DesktopSceneNavigation>();

        // Apply initial hardware recommendation on first run if no user preferences exist yet
        if (autoApplyOnFirstLaunch && navigation != null && !PlayerPrefs.HasKey("DesktopSceneNav_QualityLevel"))
        {
            navigation.ApplyRecommendedProfile(CurrentRecommendation);
        }
    }

    private void OnEnable()
    {
        DesktopSceneNavigation.OnDrawCustomSettings += DrawRecommendationCard;
        mainThreadRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "CPU Main Thread Frame Time");
    }

    private void OnDisable()
    {
        DesktopSceneNavigation.OnDrawCustomSettings -= DrawRecommendationCard;
        if (mainThreadRecorder.Valid)
            mainThreadRecorder.Dispose();
    }

    private void OnApplicationFocus(bool hasFocus)
    {
        if (!hasFocus)
            focusLossCount++;
    }

    private void Update()
    {
        // Ignore frame samples while modal overlays are blocking the 3D scene
        if (DesktopSceneNavigation.IsSettingsOpen || DesktopSceneNavigation.IsExternalOverlayOpen)
            return;

        // 1. Record unscaled frame delta for rolling FPS
        frameDeltaSamples[sampleIndex] = Time.unscaledDeltaTime;
        sampleIndex = (sampleIndex + 1) % frameDeltaSamples.Length;
        if (sampleCount < frameDeltaSamples.Length)
            sampleCount++;

        // 2. Capture low-overhead CPU/GPU timings
        FrameTimingManager.CaptureFrameTimings();
        if (FrameTimingManager.GetLatestTimings(1, frameTimings) > 0)
        {
            MeasuredCpuMs = frameTimings[0].cpuFrameTime;
            MeasuredGpuMs = frameTimings[0].gpuFrameTime;
        }
        else if (mainThreadRecorder.Valid && mainThreadRecorder.LastValue > 0)
        {
            MeasuredCpuMs = mainThreadRecorder.LastValue * 1e-6; // ns to ms
        }

        // 3. Track in-play usage behavior
        SampleUsageTelemetry();

        if (Time.unscaledTime >= nextEvalTime)
        {
            nextEvalTime = Time.unscaledTime + evaluationInterval;
            MeasuredAverageFps = ComputeAverageFps();
            CurrentRecommendation = EvaluateRecommendations();
        }
    }

    private void SampleUsageTelemetry()
    {
        float dt = Time.unscaledDeltaTime;
        totalActiveSeconds += dt;

        bool overUi = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
        bool movingCamera = false;

#if ENABLE_INPUT_SYSTEM
        Mouse mouse = Mouse.current;
        Keyboard kb = Keyboard.current;

        if (mouse != null)
        {
            if (mouse.rightButton.isPressed || mouse.middleButton.isPressed)
                movingCamera = true;

            if (mouse.leftButton.isPressed && overUi)
                hmiInteractionSeconds += dt;

            float scroll = Mathf.Abs(mouse.scroll.ReadValue().y / 120f);
            if (scroll > 0.01f)
            {
                totalScrollCount++;
                if (scroll < 0.35f)
                    smallScrollCount++;
                movingCamera = true;
            }
        }

        if (kb != null && (kb.wKey.isPressed || kb.aKey.isPressed || kb.sKey.isPressed ||
            kb.dKey.isPressed || kb.qKey.isPressed || kb.eKey.isPressed))
        {
            movingCamera = true;
        }
#elif ENABLE_LEGACY_INPUT_MANAGER
        if (Input.GetMouseButton(1) || Input.GetMouseButton(2))
            movingCamera = true;

        if (Input.GetMouseButton(0) && overUi)
            hmiInteractionSeconds += dt;

        float scroll = Mathf.Abs(Input.GetAxis("Mouse ScrollWheel"));
        if (scroll > 0.001f)
        {
            totalScrollCount++;
            if (scroll < 0.05f)
                smallScrollCount++;
            movingCamera = true;
        }

        if (Mathf.Abs(Input.GetAxisRaw("Horizontal")) > 0.01f ||
            Mathf.Abs(Input.GetAxisRaw("Vertical")) > 0.01f ||
            Input.GetKey(KeyCode.Q) || Input.GetKey(KeyCode.E))
        {
            movingCamera = true;
        }
#endif

        if (movingCamera)
            cameraMoveSeconds += dt;
    }

    private float ComputeAverageFps()
    {
        if (sampleCount == 0) return 60f;
        float sum = 0f;
        for (int i = 0; i < sampleCount; i++)
            sum += frameDeltaSamples[i];
        return sum > 0.0001f ? sampleCount / sum : 60f;
    }

    public RecommendedSettingsProfile EvaluateRecommendations()
    {
        int vramMb = SystemInfo.graphicsMemorySize;
        int cores = SystemInfo.processorCount;
        string gpuName = SystemInfo.graphicsDeviceName.ToLowerInvariant();
        bool onBattery = SystemInfo.batteryStatus == BatteryStatus.Discharging;
        int nativeW = Screen.currentResolution.width;
        int nativeH = Screen.currentResolution.height;
        int refreshHz = Mathf.Max(60, Mathf.RoundToInt((float)Screen.currentResolution.refreshRateRatio.value));

        bool likelyIntegratedGpu = vramMb <= 2048 ||
                                   gpuName.Contains("intel") ||
                                   gpuName.Contains("uhd") ||
                                   gpuName.Contains("iris") ||
                                   gpuName.Contains("radeon graphics");

        // Classify desktop hardware tier (0 = Low/Integrated, 1 = Mid, 2 = High/Workstation)
        int tier;
        string tierLabel;
        if (likelyIntegratedGpu || cores <= 4)
        {
            tier = 0;
            tierLabel = $"Efficiency ({SystemInfo.graphicsDeviceName}, {vramMb} MB VRAM)";
        }
        else if (vramMb < 6144)
        {
            tier = 1;
            tierLabel = $"Balanced ({SystemInfo.graphicsDeviceName}, {vramMb} MB VRAM)";
        }
        else
        {
            tier = 2;
            tierLabel = $"Workstation ({SystemInfo.graphicsDeviceName}, {vramMb} MB VRAM)";
        }

        // Adjust down if runtime telemetry shows sustained frame drops or GPU bottleneck
        bool runtimeStruggling = sampleCount >= 60 && MeasuredAverageFps < 42f;
        bool gpuBottlenecked = MeasuredGpuMs > 16.6 && MeasuredGpuMs > MeasuredCpuMs * 1.25;
        if ((runtimeStruggling || gpuBottlenecked) && tier > 0)
            tier--;

        // Usage pattern classification
        bool hmiFocused = totalActiveSeconds > 15f && hmiInteractionSeconds > cameraMoveSeconds * 1.5f;
        bool likelyTrackpad = totalScrollCount >= 8 && ((float)smallScrollCount / totalScrollCount) > 0.6f;
        bool frequentMultitasker = focusLossCount >= 2;

        int recWinW = nativeW >= 2560 ? 1920 : (nativeW >= 1920 ? 1600 : 1280);
        int recWinH = nativeW >= 2560 ? 1080 : (nativeW >= 1920 ? 900 : 720);

        int maxQuality = Mathf.Max(0, QualitySettings.names.Length - 1);
        int recQuality = tier == 0 ? 0 : (tier == 1 ? Mathf.Min(1, maxQuality) : maxQuality);

        // HMI text/gauges benefit from MSAA even on mid-tier hardware
        int recAa = tier == 0 ? 0 : (hmiFocused || tier == 2 ? 4 : 2);
        ShadowQuality recShadows = tier == 0 ? ShadowQuality.Disable : (tier == 1 ? ShadowQuality.HardOnly : ShadowQuality.All);

        // Frame rate & VSync recommendation
        bool useVSync = !onBattery && tier >= 1 && refreshHz <= 120;
        int targetFps = onBattery ? 30 : (hmiFocused ? 60 : (refreshHz >= 120 && tier == 2 ? 120 : 60));

        string usageSummary = hmiFocused
            ? "HMI-focused workflow (crisp UI, power-efficient FPS)"
            : (likelyTrackpad ? "Trackpad navigation detected (smoothed sensitivity)" : "3D scene inspection");

        return new RecommendedSettingsProfile
        {
            HardwareTierLabel = tierLabel,
            UsageSummary = usageSummary,
            DisplayMode = frequentMultitasker ? FullScreenMode.Windowed : Screen.fullScreenMode,
            WindowWidth = recWinW,
            WindowHeight = recWinH,
            UseVSync = useVSync,
            TargetFps = targetFps,
            CapBackgroundFps = true,
            QualityLevel = recQuality,
            AntiAliasing = recAa,
            Shadows = recShadows,
            OrbitSensitivity = likelyTrackpad ? 0.14f : 0.20f,
            ZoomSensitivity = likelyTrackpad ? 0.09f : 0.15f,
            SmoothTime = likelyTrackpad ? 15f : 12f
        };
    }

    private void InitGuiStyles()
    {
        if (richLabelStyle != null) return;

        richLabelStyle = new GUIStyle(GUI.skin.label)
        {
            richText = true,
            wordWrap = true,
            fontSize = 12,
            normal = { textColor = new Color(0.92f, 0.94f, 0.96f, 1f) }
        };

        subtleStyle = new GUIStyle(GUI.skin.label)
        {
            richText = true,
            wordWrap = true,
            fontSize = 11,
            normal = { textColor = new Color(0.72f, 0.79f, 0.88f, 1f) }
        };

        applyButtonStyle = new GUIStyle(GUI.skin.button)
        {
            fontSize = 12,
            fontStyle = FontStyle.Bold
        };
    }

    private void DrawRecommendationCard()
    {
        InitGuiStyles();
        RecommendedSettingsProfile rec = CurrentRecommendation;

        GUILayout.Label($"<b>Hardware Tier:</b> {rec.HardwareTierLabel}", richLabelStyle);
        GUILayout.Label($"<b>Detected Pattern:</b> {rec.UsageSummary}", richLabelStyle);

        string fpsDisplay = sampleCount > 0 ? $"{MeasuredAverageFps:F0} FPS" : "Sampling in scene...";
        GUILayout.Label(
            $"Telemetry: {fpsDisplay}  |  " +
            $"CPU {MeasuredCpuMs:F1} ms  |  " +
            $"GPU {(MeasuredGpuMs > 0 ? $"{MeasuredGpuMs:F1} ms" : "N/A")}  |  " +
            $"Monitor {Screen.currentResolution.width}×{Screen.currentResolution.height} @ {Screen.currentResolution.refreshRateRatio.value:F0} Hz",
            subtleStyle
        );

        GUILayout.Space(4f);
        string fpsText = rec.UseVSync ? "VSync On" : $"{rec.TargetFps} FPS Cap";
        string qualityText = QualitySettings.names.Length > rec.QualityLevel ? QualitySettings.names[rec.QualityLevel] : $"Tier {rec.QualityLevel}";
        string shadowText = rec.Shadows == ShadowQuality.Disable ? "Shadows Off" : (rec.Shadows == ShadowQuality.HardOnly ? "Hard Shadows" : "All Shadows");
        GUILayout.Label(
            $"<b>Suggested:</b> Quality: {qualityText}  •  {fpsText}  •  MSAA: {(rec.AntiAliasing == 0 ? "Off" : rec.AntiAliasing + "x")}  •  {shadowText}",
            richLabelStyle
        );

        GUILayout.Space(6f);
        bool showApplied = Time.unscaledTime < appliedFeedbackUntil;
        string btnText = showApplied ? "Recommended Settings Applied ✓" : "Apply Recommended Settings";

        if (GUILayout.Button(btnText, applyButtonStyle, GUILayout.Height(28f)))
        {
            if (navigation == null)
                navigation = FindAnyObjectByType<DesktopSceneNavigation>();

            if (navigation != null)
            {
                navigation.ApplyRecommendedProfile(rec);
                appliedFeedbackUntil = Time.unscaledTime + 2.5f;
            }
        }
    }
}