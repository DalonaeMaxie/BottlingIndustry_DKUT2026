using System;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.XR;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

/// <summary>
/// Opens on desktop startup as the Home/Profile Dashboard with instance completion percentage,
/// levels solved, time spent, and runtime performance metrics.
/// </summary>
public class HomeDashboardView : MonoBehaviour
{
    [Header("Dashboard Behavior")]
    [Tooltip("Show the Home / Profile dashboard automatically when the desktop application starts.")]
    [SerializeField] private bool openOnLaunch = true;
    [Tooltip("Show a compact live progress bar in the top-left corner while solving the 3D scene.")]
    [SerializeField] private bool showInPlayHudPill = true;

    [Header("Optional Events")]
    [SerializeField] private UnityEvent onEnterSceneClicked;
    [SerializeField] private UnityEvent<string> onLevelSelected;

    /// <summary>True while the Home View dashboard overlay is open.</summary>
    public static bool IsDashboardOpen { get; private set; }

    private SettingsRecommender recommender;
    private UnityPLCConnectBridge plcBridge;
    private WinCCScreenReceiver screenReceiver;
    private Vector2 scrollPosition;
    private bool confirmReset;
    private bool showPlcConnectionPopup;
    private Vector2 plcPopupScrollPosition;
    private string selectedPlcInstance = string.Empty;
    private string[] availablePlcInstances = Array.Empty<string>();
    private string plcPopupMessage;
    private float nextPlcInstanceRefreshTime;

    private Texture2D backdropTex;
    private Texture2D modalDimTex;
    private Texture2D windowTex;
    private Texture2D cardTex;
    private Texture2D progressBgTex;
    private Texture2D progressFillTex;
    private Texture2D solvedBadgeTex;
    private Texture2D activeBadgeTex;

    private GUIStyle backdropStyle;
    private GUIStyle modalDimStyle;
    private GUIStyle windowStyle;
    private GUIStyle cardStyle;
    private GUIStyle titleStyle;
    private GUIStyle subtitleStyle;
    private GUIStyle sectionHeaderStyle;
    private GUIStyle kpiValueStyle;
    private GUIStyle kpiLabelStyle;
    private GUIStyle bodyStyle;
    private GUIStyle mutedStyle;
    private GUIStyle buttonStyle;
    private GUIStyle primaryButtonStyle;
    private GUIStyle progressBgStyle;
    private GUIStyle progressFillStyle;
    private GUIStyle solvedBadgeStyle;
    private GUIStyle activeBadgeStyle;

    private void Awake()
    {
        EnsureTrackerExists();

        recommender = GetComponent<SettingsRecommender>();
        if (recommender == null)
            recommender = FindAnyObjectByType<SettingsRecommender>();

        plcBridge = FindAnyObjectByType<UnityPLCConnectBridge>();
        screenReceiver = FindAnyObjectByType<WinCCScreenReceiver>();
        if (plcBridge != null)
            selectedPlcInstance = plcBridge.instanceName;

        SetDashboardOpen(openOnLaunch);
    }

    private void OnEnable()
    {
        DesktopSceneNavigation.OnProfileButtonClicked += ToggleDashboard;
    }

    private void OnDisable()
    {
        DesktopSceneNavigation.OnProfileButtonClicked -= ToggleDashboard;
    }

    private void EnsureTrackerExists()
    {
        if (InstanceProgressTracker.Instance == null && FindAnyObjectByType<InstanceProgressTracker>() == null)
            gameObject.AddComponent<InstanceProgressTracker>();
    }

    private void RefreshPlcInstanceChoices()
    {
        nextPlcInstanceRefreshTime = Time.unscaledTime + 1f;
        if (plcBridge == null)
            plcBridge = FindAnyObjectByType<UnityPLCConnectBridge>();

        availablePlcInstances = plcBridge != null
            ? plcBridge.GetAvailableInstanceNames()
            : Array.Empty<string>();
    }

    private void Update()
    {
        if (XRSettings.isDeviceActive)
        {
            SetDashboardOpen(false);
            return;
        }

        if (showPlcConnectionPopup && Time.unscaledTime >= nextPlcInstanceRefreshTime)
            RefreshPlcInstanceChoices();

#if ENABLE_INPUT_SYSTEM
        Keyboard kb = Keyboard.current;
        if (kb != null && !DesktopSceneNavigation.IsSettingsOpen)
        {
            if (showPlcConnectionPopup && kb.escapeKey.wasPressedThisFrame)
            {
                showPlcConnectionPopup = false;
                return;
            }

            if (kb.tabKey.wasPressedThisFrame)
                ToggleDashboard();
        }
#elif ENABLE_LEGACY_INPUT_MANAGER
        if (!DesktopSceneNavigation.IsSettingsOpen)
        {
            if (showPlcConnectionPopup && Input.GetKeyDown(KeyCode.Escape))
            {
                showPlcConnectionPopup = false;
                return;
            }

            if (Input.GetKeyDown(KeyCode.Tab))
                ToggleDashboard();
        }
#endif
    }

    public void ToggleDashboard()
    {
        SetDashboardOpen(!IsDashboardOpen);
    }

    public void SetDashboardOpen(bool open)
    {
        IsDashboardOpen = open;
        DesktopSceneNavigation.IsExternalOverlayOpen = open;
        if (!open)
        {
            confirmReset = false;
            showPlcConnectionPopup = false;
        }
    }

    private void OnGUI()
    {
        if (XRSettings.isDeviceActive || DesktopSceneNavigation.IsSettingsOpen)
            return;

        InstanceProgressTracker tracker = InstanceProgressTracker.Instance;
        if (tracker == null)
            return;

        InitStyles();

        // Draw above standard scene/PLCSim overlays (depth 0), while keeping top-right toolbar (-20) clickable
        GUI.depth = -10;

        if (IsDashboardOpen)
        {
            DrawFullDashboard(tracker);
        }
        else if (showInPlayHudPill)
        {
            DrawTopLeftHudPill(tracker);
        }
    }

    private void DrawTopLeftHudPill(InstanceProgressTracker tracker)
    {
        const float margin = 12f;
        const float pillWidth = 430f;
        const float pillHeight = 46f;

        GUI.Box(new Rect(margin, margin, pillWidth, pillHeight), GUIContent.none, windowStyle);

        if (GUI.Button(new Rect(margin + 8f, margin + 8f, 84f, 30f), "Dashboard", buttonStyle))
        {
            SetDashboardOpen(true);
            return;
        }

        float pct = tracker.OverallCompletionPercent;
        string summary =
            $"<b>{pct:F0}%</b> Solved   •   " +
            $"Levels: <b>{tracker.SolvedLevelsCount}/{tracker.TotalLevelsCount}</b>   •   " +
            $"Time: <b>{InstanceProgressTracker.FormatDuration(tracker.TotalTimeSpentSeconds)}</b>";

        GUI.Label(new Rect(margin + 102f, margin + 8f, pillWidth - 112f, 18f), summary, bodyStyle);
        DrawProgressBar(new Rect(margin + 102f, margin + 30f, pillWidth - 114f, 7f), pct / 100f);
    }

    private void DrawFullDashboard(InstanceProgressTracker tracker)
    {
        // Translucent backdrop over the 3D scene and background panels
        GUI.Box(new Rect(0f, 0f, Screen.width, Screen.height), GUIContent.none, backdropStyle);

        float width = Mathf.Min(860f, Screen.width - 48f);
        float height = Mathf.Min(620f, Screen.height - 96f);
        float left = (Screen.width - width) * 0.5f;
        float top = Mathf.Max(66f, (Screen.height - height) * 0.5f);

        GUI.Box(new Rect(left, top, width, height), GUIContent.none, windowStyle);

        // Disable underlying dashboard controls while the PLC popup is active to prevent IMGUI click-through
        GUI.enabled = !showPlcConnectionPopup;

        GUILayout.BeginArea(new Rect(left + 24f, top + 20f, width - 48f, height - 40f));

        // --- Header ---
        GUILayout.BeginHorizontal();
        GUILayout.BeginVertical();
        GUILayout.Label("PROFILE & HOME — INSTANCE PROGRESS DASHBOARD", subtitleStyle);
        GUILayout.Label(tracker.Data.instanceName, titleStyle);
        GUILayout.EndVertical();

        GUILayout.FlexibleSpace();

        if (plcBridge == null)
            plcBridge = FindAnyObjectByType<UnityPLCConnectBridge>();

        string plcBtnLabel = (plcBridge != null && plcBridge.isConnected)
            ? "PLC: Connected"
            : "PLC Connection";

        if (GUILayout.Button(plcBtnLabel, buttonStyle, GUILayout.Width(138f), GUILayout.Height(36f)))
        {
            selectedPlcInstance = plcBridge != null ? plcBridge.instanceName : string.Empty;
            plcPopupMessage = null;
            showPlcConnectionPopup = true;
            RefreshPlcInstanceChoices();
        }

        GUILayout.Space(8f);

        string actionLabel = tracker.IsInstanceComplete
            ? "Inspect Solved Scene"
            : (tracker.CompletedStepsCount > 0 ? "Resume Solving  ▶" : "Enter Scene  ▶");

        if (GUILayout.Button(actionLabel, primaryButtonStyle, GUILayout.Width(175f), GUILayout.Height(36f)))
        {
            SetDashboardOpen(false);
            onEnterSceneClicked?.Invoke();
        }
        GUILayout.EndHorizontal();

        GUILayout.Space(12f);

        // --- Overall Instance Completion Bar ---
        GUILayout.BeginVertical(cardStyle);
        GUILayout.BeginHorizontal();
        GUILayout.Label("Overall Instance Completion", sectionHeaderStyle);
        GUILayout.FlexibleSpace();
        GUILayout.Label(
            $"{tracker.OverallCompletionPercent:F1}%  ({tracker.CompletedStepsCount} of {tracker.TotalStepsCount} steps)",
            sectionHeaderStyle
        );
        GUILayout.EndHorizontal();

        GUILayout.Space(6f);
        Rect overallBarRect = GUILayoutUtility.GetRect(100f, 14f, GUILayout.ExpandWidth(true));
        DrawProgressBar(overallBarRect, tracker.OverallCompletionPercent / 100f);

        GUILayout.Space(6f);
        LevelProgressRecord activeLevel = tracker.CurrentActiveLevel;
        string statusLine = tracker.IsInstanceComplete
            ? "All levels in this instance have been solved."
            : (activeLevel != null ? $"Current Objective: <b>{activeLevel.title}</b>" : "Ready to begin.");
        GUILayout.Label(statusLine, bodyStyle);
        GUILayout.EndVertical();

        GUILayout.Space(10f);

        // --- 4 KPI Summary Cards ---
        GUILayout.BeginHorizontal();
        DrawKpiCard(
            "LEVELS SOLVED",
            $"{tracker.SolvedLevelsCount} / {tracker.TotalLevelsCount}",
            tracker.TotalLevelsCount > 0
                ? $"{(tracker.SolvedLevelsCount * 100f / tracker.TotalLevelsCount):F0}% of stages complete"
                : "No stages configured"
        );
        GUILayout.Space(8f);
        DrawKpiCard(
            "TOTAL TIME SPENT",
            InstanceProgressTracker.FormatDuration(tracker.TotalTimeSpentSeconds),
            $"This session: {InstanceProgressTracker.FormatDuration(tracker.SessionTimeSeconds)}"
        );
        GUILayout.Space(8f);
        DrawKpiCard(
            "AVG SOLVE PACE",
            tracker.SolvedLevelsCount > 0
                ? InstanceProgressTracker.FormatDuration(tracker.AverageSecondsPerSolvedLevel)
                : "--:--",
            $"Sessions logged: {tracker.Data.sessionCount}"
        );
        GUILayout.Space(8f);

        string fpsText = recommender != null
            ? $"{recommender.MeasuredAverageFps:F0} FPS"
            : $"{(1f / Mathf.Max(0.001f, Time.smoothDeltaTime)):F0} FPS";
        DrawKpiCard(
            "ACCURACY & RUNTIME",
            $"{tracker.AccuracyPercent:F0}%",
            $"Frame rate: {fpsText}"
        );
        GUILayout.EndHorizontal();

        GUILayout.Space(12f);

        // --- Levels & Milestones Breakdown ---
        GUILayout.Label("Levels & Stages Breakdown", sectionHeaderStyle);
        GUILayout.Space(4f);

        scrollPosition = GUILayout.BeginScrollView(scrollPosition);
        for (int i = 0; i < tracker.Levels.Count; i++)
        {
            DrawLevelRow(tracker, tracker.Levels[i]);
            GUILayout.Space(6f);
        }
        GUILayout.EndScrollView();

        GUILayout.Space(10f);

        // --- Footer Actions ---
        GUILayout.BeginHorizontal();
        if (!confirmReset)
        {
            if (GUILayout.Button("Reset Progress", buttonStyle, GUILayout.Width(135f), GUILayout.Height(30f)))
                confirmReset = true;
        }
        else
        {
            if (GUILayout.Button("Confirm Reset?", buttonStyle, GUILayout.Width(135f), GUILayout.Height(30f)))
            {
                tracker.ResetProgress();
                confirmReset = false;
            }
            GUILayout.Space(4f);
            if (GUILayout.Button("Cancel", buttonStyle, GUILayout.Width(75f), GUILayout.Height(30f)))
                confirmReset = false;
        }

        GUILayout.FlexibleSpace();
        GUILayout.Label("Click the top-right Profile icon or press Tab to return here anytime", mutedStyle);
        GUILayout.EndHorizontal();

        GUILayout.EndArea();

        GUI.enabled = true;

        if (showPlcConnectionPopup)
            DrawPlcConnectionPopup(new Rect(left, top, width, height));
    }

    private void DrawPlcConnectionPopup(Rect dashboardBounds)
    {
        // Dim the underlying dashboard while the PLC modal is active
        GUI.Box(dashboardBounds, GUIContent.none, modalDimStyle);

        float width = Mathf.Min(560f, Mathf.Max(240f, Screen.width - 32f));
        float height = Mathf.Min(540f, Mathf.Max(240f, Screen.height - 32f));
        Rect popup = new Rect((Screen.width - width) * 0.5f, (Screen.height - height) * 0.5f, width, height);
        GUI.Box(popup, GUIContent.none, windowStyle);
        GUILayout.BeginArea(new Rect(popup.x + 22f, popup.y + 18f, popup.width - 44f, popup.height - 36f));

        GUILayout.BeginHorizontal();
        GUILayout.Label("PLC INSTANCE & CONNECTION", sectionHeaderStyle);
        GUILayout.FlexibleSpace();
        if (GUILayout.Button("Close", buttonStyle, GUILayout.Width(72f), GUILayout.Height(28f)))
            showPlcConnectionPopup = false;
        GUILayout.EndHorizontal();
        GUILayout.Space(10f);
        plcPopupScrollPosition = GUILayout.BeginScrollView(plcPopupScrollPosition,
            GUILayout.Height(popup.height - 92f), GUILayout.ExpandWidth(true));

        if (plcBridge == null)
            plcBridge = FindAnyObjectByType<UnityPLCConnectBridge>();
        if (screenReceiver == null)
            screenReceiver = FindAnyObjectByType<WinCCScreenReceiver>();

        if (plcBridge == null)
        {
            GUILayout.Label("PLC connection bridge is not available in this scene.", bodyStyle);
        }
        else
        {
            GUILayout.BeginVertical(cardStyle);
            GUILayout.Label($"PLCSimUnity executable: {(plcBridge.serviceExeFound ? "Found" : "Not found")}", bodyStyle);
            string helperStatus = !plcBridge.serviceAlive
                ? "Not running"
                : (plcBridge.OwnsServiceProcess ? "Running (managed by this app)" : "Running (external process)");
            GUILayout.Label($"Background helper process: {helperStatus}", bodyStyle);
            GUILayout.Label($"Shared memory: {(plcBridge.SharedMemoryConnected ? "Connected" : "Disconnected")}", bodyStyle);
            GUILayout.Label($"PLC system connection: {(plcBridge.isConnected ? "Connected / ready" : "Not ready")}", bodyStyle);
            GUILayout.Label($"Status byte: {plcBridge.statusByte}    CPU state: {plcBridge.plcOperatingState}", mutedStyle);
            GUILayout.EndVertical();

            GUILayout.Space(6f);
            GUILayout.Label("WinCC SCREEN", sectionHeaderStyle);
            Texture screenTexture = screenReceiver != null ? screenReceiver.ScreenTexture : null;
            if (screenTexture != null && screenReceiver.IsReceivingFrames)
            {
                Rect previewRect = GUILayoutUtility.GetRect(200f, 150f, GUILayout.ExpandWidth(true));
                GUI.DrawTexture(previewRect, screenTexture, ScaleMode.ScaleToFit, false);
                GUILayout.Label("Live screen feed is updating.", mutedStyle);
            }
            else
            {
                GUILayout.Label(screenReceiver == null
                    ? "WinCC screen receiver is not available in this scene."
                    : "No live screen frame received. Check that the control center / telemetry screen is running.", mutedStyle);
            }

            GUILayout.Space(6f);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Running PLCSIM Advanced instances", sectionHeaderStyle);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Refresh", buttonStyle, GUILayout.Width(76f), GUILayout.Height(26f)))
            {
                if (plcBridge != null)
                {
                    availablePlcInstances = plcBridge.RefreshAvailableInstanceNames();
                    nextPlcInstanceRefreshTime = Time.unscaledTime + 1f;
                }
                else
                {
                    RefreshPlcInstanceChoices();
                }
                plcPopupMessage = availablePlcInstances.Length > 0
                    ? $"Found {availablePlcInstances.Length} running instance(s)."
                    : "No running instances were reported by PLCSIM Advanced. Confirm the virtual PLC is started, then refresh.";
            }
            GUILayout.EndHorizontal();
            if (availablePlcInstances.Length > 0)
            {
                int selectedIndex = Array.FindIndex(availablePlcInstances, name =>
                    string.Equals(name, selectedPlcInstance, StringComparison.OrdinalIgnoreCase));
                int nextIndex = GUILayout.SelectionGrid(selectedIndex, availablePlcInstances, 3, buttonStyle,
                    GUILayout.Height(Mathf.Max(56f, 36f * Mathf.Ceil(availablePlcInstances.Length / 3f))));
                if (nextIndex >= 0 && nextIndex < availablePlcInstances.Length)
                    selectedPlcInstance = availablePlcInstances[nextIndex];
            }
            else
            {
                GUILayout.Label("No running instances detected. Start a virtual PLC in PLCSIM Advanced and refresh.", mutedStyle);
            }

            GUILayout.Label("Instance name (or enter one manually)", sectionHeaderStyle);
            selectedPlcInstance = GUILayout.TextField(selectedPlcInstance ?? string.Empty, GUILayout.Height(26f));
            GUILayout.Space(6f);

            GUI.enabled = !string.IsNullOrWhiteSpace(selectedPlcInstance);
            if (GUILayout.Button("Apply instance and reconnect", primaryButtonStyle, GUILayout.Height(34f)))
            {
                if (plcBridge.TryRestartServiceForInstance(selectedPlcInstance, out string error))
                    plcPopupMessage = $"Applying '{plcBridge.instanceName}'. Waiting for the PLC connection...";
                else
                    plcPopupMessage = error;
            }
            GUI.enabled = true;
        }

        if (!string.IsNullOrEmpty(plcPopupMessage))
        {
            GUILayout.Space(8f);
            GUILayout.Label(plcPopupMessage, mutedStyle);
        }

        GUILayout.EndScrollView();
        GUILayout.EndArea();
    }

    private void DrawKpiCard(string label, string value, string subtext)
    {
        GUILayout.BeginVertical(cardStyle, GUILayout.ExpandWidth(true), GUILayout.Height(78f));
        GUILayout.Label(label, kpiLabelStyle);
        GUILayout.Space(2f);
        GUILayout.Label(value, kpiValueStyle);
        GUILayout.Space(2f);
        GUILayout.Label(subtext, mutedStyle);
        GUILayout.EndVertical();
    }

    private void DrawLevelRow(InstanceProgressTracker tracker, LevelProgressRecord level)
    {
        GUILayout.BeginVertical(cardStyle);

        GUILayout.BeginHorizontal();
        GUILayout.Label($"<b>{level.title}</b>", bodyStyle);
        GUILayout.FlexibleSpace();

        if (level.isSolved)
            GUILayout.Label("SOLVED", solvedBadgeStyle, GUILayout.Width(76f));
        else if (level.isUnlocked)
            GUILayout.Label("IN PROGRESS", activeBadgeStyle, GUILayout.Width(96f));
        else
            GUILayout.Label("LOCKED", mutedStyle, GUILayout.Width(64f));

        GUILayout.EndHorizontal();

        if (!string.IsNullOrEmpty(level.description))
            GUILayout.Label(level.description, mutedStyle);

        GUILayout.Space(6f);

        GUILayout.BeginHorizontal();
        Rect barRect = GUILayoutUtility.GetRect(140f, 10f, GUILayout.Width(210f));
        DrawProgressBar(barRect, level.CompletionRatio);

        GUILayout.Space(10f);
        GUILayout.Label($"Steps: {level.completedSteps}/{level.totalSteps}", bodyStyle, GUILayout.Width(95f));
        GUILayout.Label($"Time: {InstanceProgressTracker.FormatDuration(level.timeSpentSeconds)}", bodyStyle, GUILayout.Width(115f));
        GUILayout.Label($"Errors: {level.mistakesCount}", bodyStyle, GUILayout.Width(75f));

        GUILayout.FlexibleSpace();

        GUI.enabled = !showPlcConnectionPopup && level.isUnlocked && !level.isSolved;
        if (GUILayout.Button("Focus", buttonStyle, GUILayout.Width(68f), GUILayout.Height(22f)))
        {
            tracker.SelectActiveLevel(level.levelId);
            onLevelSelected?.Invoke(level.levelId);
            SetDashboardOpen(false);
        }
        GUI.enabled = !showPlcConnectionPopup;

        GUILayout.EndHorizontal();
        GUILayout.EndVertical();
    }

    private void DrawProgressBar(Rect rect, float normalized)
    {
        normalized = Mathf.Clamp01(normalized);
        GUI.Box(rect, GUIContent.none, progressBgStyle);
        if (normalized > 0.001f)
        {
            Rect fillRect = new Rect(rect.x, rect.y, rect.width * normalized, rect.height);
            GUI.Box(fillRect, GUIContent.none, progressFillStyle);
        }
    }

    private void InitStyles()
    {
        if (windowStyle != null) return;

        backdropTex = CreateSolidTexture("Dashboard Backdrop", new Color(0.02f, 0.04f, 0.07f, 0.78f));
        modalDimTex = CreateSolidTexture("Dashboard Modal Dim", new Color(0.01f, 0.02f, 0.04f, 0.65f));
        windowTex = CreateSolidTexture("Dashboard Window", new Color(0.07f, 0.10f, 0.14f, 0.96f));
        cardTex = CreateSolidTexture("Dashboard Card", new Color(0.11f, 0.15f, 0.21f, 0.88f));
        progressBgTex = CreateSolidTexture("Progress Track", new Color(0.18f, 0.23f, 0.30f, 1f));
        progressFillTex = CreateSolidTexture("Progress Fill", new Color(0.22f, 0.68f, 0.96f, 1f));
        solvedBadgeTex = CreateSolidTexture("Solved Badge", new Color(0.13f, 0.45f, 0.28f, 1f));
        activeBadgeTex = CreateSolidTexture("Active Badge", new Color(0.16f, 0.40f, 0.68f, 1f));

        backdropStyle = new GUIStyle(GUI.skin.box) { normal = { background = backdropTex } };
        modalDimStyle = new GUIStyle(GUI.skin.box) { normal = { background = modalDimTex } };
        windowStyle = new GUIStyle(GUI.skin.box) { normal = { background = windowTex } };
        cardStyle = new GUIStyle(GUI.skin.box)
        {
            normal = { background = cardTex },
            padding = new RectOffset(12, 12, 10, 10)
        };

        titleStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 18,
            fontStyle = FontStyle.Bold,
            normal = { textColor = new Color(0.96f, 0.98f, 1f, 1f) }
        };

        subtitleStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            fontStyle = FontStyle.Bold,
            normal = { textColor = new Color(0.55f, 0.78f, 0.98f, 1f) }
        };

        sectionHeaderStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 13,
            fontStyle = FontStyle.Bold,
            normal = { textColor = new Color(0.90f, 0.94f, 0.98f, 1f) }
        };

        kpiLabelStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 10,
            fontStyle = FontStyle.Bold,
            normal = { textColor = new Color(0.62f, 0.72f, 0.84f, 1f) }
        };

        kpiValueStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 18,
            fontStyle = FontStyle.Bold,
            normal = { textColor = new Color(0.96f, 0.98f, 1f, 1f) }
        };

        bodyStyle = new GUIStyle(GUI.skin.label)
        {
            richText = true,
            fontSize = 12,
            normal = { textColor = new Color(0.92f, 0.94f, 0.96f, 1f) }
        };

        mutedStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = 11,
            normal = { textColor = new Color(0.68f, 0.75f, 0.83f, 1f) }
        };

        buttonStyle = new GUIStyle(GUI.skin.button)
        {
            fontSize = 12,
            fontStyle = FontStyle.Bold
        };

        primaryButtonStyle = new GUIStyle(GUI.skin.button)
        {
            fontSize = 13,
            fontStyle = FontStyle.Bold
        };

        progressBgStyle = new GUIStyle(GUI.skin.box) { normal = { background = progressBgTex } };
        progressFillStyle = new GUIStyle(GUI.skin.box) { normal = { background = progressFillTex } };

        solvedBadgeStyle = new GUIStyle(GUI.skin.box)
        {
            fontSize = 10,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter,
            normal = { background = solvedBadgeTex, textColor = Color.white }
        };

        activeBadgeStyle = new GUIStyle(GUI.skin.box)
        {
            fontSize = 10,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter,
            normal = { background = activeBadgeTex, textColor = Color.white }
        };
    }

    private static Texture2D CreateSolidTexture(string texName, Color color)
    {
        Texture2D tex = new Texture2D(1, 1);
        tex.name = texName;
        tex.hideFlags = HideFlags.HideAndDontSave;
        tex.SetPixel(0, 0, color);
        tex.Apply();
        return tex;
    }

    private void OnDestroy()
    {
        IsDashboardOpen = false;
        DesktopSceneNavigation.IsExternalOverlayOpen = false;
        if (backdropTex != null) Destroy(backdropTex);
        if (modalDimTex != null) Destroy(modalDimTex);
        if (windowTex != null) Destroy(windowTex);
        if (cardTex != null) Destroy(cardTex);
        if (progressBgTex != null) Destroy(progressBgTex);
        if (progressFillTex != null) Destroy(progressFillTex);
        if (solvedBadgeTex != null) Destroy(solvedBadgeTex);
        if (activeBadgeTex != null) Destroy(activeBadgeTex);
    }
}