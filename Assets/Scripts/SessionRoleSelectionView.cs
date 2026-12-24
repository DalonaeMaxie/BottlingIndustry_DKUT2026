using UnityEngine;

public enum SessionRole
{
    Student,
    EducatorScada,
    Professional,
    Enterprise,
    Developer
}

public sealed class SessionRoleSelectionView : MonoBehaviour
{
    private SessionRole? selectedRole;
    private bool roleWorkspaceOpen;
    private int mesTabIndex;
    private string devActionNote = string.Empty;
    private Vector2 pickerScroll;
    private Vector2 workspaceScroll;

    private EducatorMonitoringHost educatorHost;
    private StudentMonitoringClient studentClient;
    private HomeDashboardView homeDashboard;
    private Rect lastRoleBarRect;
    private GUIStyle roleCardStyle;

    public static bool IsChoosingRole { get; private set; }
    public static SessionRole? ActiveRole { get; private set; }
    public static bool ShouldShowStudentHud => !IsChoosingRole && (!ActiveRole.HasValue || ActiveRole.Value == SessionRole.Student);
    public static bool ShouldShowBottlePickup => !IsChoosingRole && (!ActiveRole.HasValue || ActiveRole.Value == SessionRole.Student || ActiveRole.Value == SessionRole.Developer);

    public SessionRole? SelectedRole => selectedRole;

    private static readonly string[] MesTabs = { "Work Orders", "OEE & Takt", "Changeover", "PLC Setpoints" };

    private void Awake()
    {
        homeDashboard = FindAnyObjectByType<HomeDashboardView>();
        educatorHost = FindAnyObjectByType<EducatorMonitoringHost>();
        studentClient = FindAnyObjectByType<StudentMonitoringClient>();
        ShowRolePicker();
    }

    public void ShowRolePicker()
    {
        StopRoleSession();
        IsChoosingRole = true;
        selectedRole = null;
        ActiveRole = null;
        roleWorkspaceOpen = false;
        devActionNote = string.Empty;

        SetHomeDashboard(false);
        if (educatorHost != null) educatorHost.SetDashboardVisible(false);
        if (studentClient != null) studentClient.SetSetupVisible(false);

        DesktopSceneNavigation.ClearOverlaySources();
        DesktopSceneNavigation.SetOverlaySource("RolePicker", true);
    }

    private void SelectRole(SessionRole role)
    {
        StopRoleSession();
        selectedRole = role;
        ActiveRole = role;
        IsChoosingRole = false;
        devActionNote = string.Empty;
        roleWorkspaceOpen = role == SessionRole.Professional || role == SessionRole.Enterprise || role == SessionRole.Developer;

        SetHomeDashboard(false);
        DesktopSceneNavigation.SetOverlaySource("RolePicker", false);
        DesktopSceneNavigation.SetOverlaySource("RoleWorkspace", roleWorkspaceOpen);

        if (educatorHost != null) educatorHost.SetDashboardVisible(false);
        if (studentClient != null) studentClient.SetSetupVisible(false);

        switch (role)
        {
            case SessionRole.Student:
                if (studentClient == null) studentClient = FindAnyObjectByType<StudentMonitoringClient>() ?? gameObject.AddComponent<StudentMonitoringClient>();
                studentClient.enabled = true;
                studentClient.SetSetupVisible(true);
                break;

            case SessionRole.EducatorScada:
                if (educatorHost == null) educatorHost = FindAnyObjectByType<EducatorMonitoringHost>() ?? gameObject.AddComponent<EducatorMonitoringHost>();
                educatorHost.enabled = true;
                educatorHost.SetDashboardVisible(true);
                break;
        }
    }

    private void SetHomeDashboard(bool visible)
    {
        if (homeDashboard == null) homeDashboard = FindAnyObjectByType<HomeDashboardView>();
        if (homeDashboard != null) homeDashboard.SetDashboardOpen(visible);
    }

    private void OnGUI()
    {
        IndustrialUiTheme.EnsureInitialized();

        if (IsChoosingRole)
        {
            GUI.depth = -45;
            DrawRolePicker();
            return;
        }

        GUI.depth = -22;
        if (roleWorkspaceOpen && !DesktopSceneNavigation.IsSettingsOpen && !HomeDashboardView.IsDashboardOpen)
            DrawRoleWorkspace();

        DrawRoleToolbar();
    }

    private void DrawRolePicker()
    {
        GUI.Box(new Rect(0f, 0f, Screen.width, Screen.height), GUIContent.none, IndustrialUiTheme.Backdrop);

        bool compact = Screen.width < 940f || Screen.height < 600f;
        float containerW = Mathf.Min(1020f, Screen.width - 36f);
        float containerH = Mathf.Min(600f, Screen.height - 36f);
        Rect panel = new Rect((Screen.width - containerW) * 0.5f, (Screen.height - containerH) * 0.5f, containerW, containerH);

        GUI.Box(panel, GUIContent.none, IndustrialUiTheme.Window);
        GUILayout.BeginArea(new Rect(panel.x + 26f, panel.y + 22f, panel.width - 52f, panel.height - 44f));

        // Header
        GUILayout.BeginHorizontal();
        GUILayout.BeginVertical();
        GUILayout.Label("ISA-95 DIGITAL TWIN PLATFORM", IndustrialUiTheme.SectionLabel);
        GUILayout.Label("Bottling Industry Digital Twin", IndustrialUiTheme.Title);
        GUILayout.Label("Choose a workspace role to launch into the bottling line.", IndustrialUiTheme.Muted);
        GUILayout.EndVertical();
        GUILayout.FlexibleSpace();
        Rect verBadge = GUILayoutUtility.GetRect(110f, 22f, GUILayout.Width(110f), GUILayout.Height(22f));
        IndustrialUiTheme.DrawBadge(verBadge, "5 ROLE TIERS", new Color(0.055f, 0.647f, 0.914f, 0.16f), IndustrialUiTheme.AccentStudent);
        GUILayout.EndHorizontal();

        GUILayout.Space(18f);

        if (compact)
        {
            pickerScroll = GUILayout.BeginScrollView(pickerScroll);
            DrawRoleCard("Student", "L0–L2", true, IndustrialUiTheme.AccentStudent,
                "Operate the bottling simulation, connect your local PLC, and submit TIA archives.", "Open Student Lab", SessionRole.Student, 0f, 152f);
            GUILayout.Space(10f);
            DrawRoleCard("Educator / SCADA", "L2", true, IndustrialUiTheme.AccentEducator,
                "Host a LAN session, monitor student status & read-only HMI feeds, and export reports.", "Open Educator Console", SessionRole.EducatorScada, 0f, 152f);
            GUILayout.Space(10f);
            DrawRoleCard("Professional / MES", "L3", false, IndustrialUiTheme.AccentProfessional,
                "Production planning, work-order dispatch, changeover & OEE workspace preview.", "Preview MES Workspace", SessionRole.Professional, 0f, 152f);
            GUILayout.Space(10f);
            DrawRoleCard("Enterprise / ERP", "L4", false, IndustrialUiTheme.AccentEnterprise,
                "Customer orders, BOM stock, multi-line capacity & OTIF workspace preview.", "Preview ERP Workspace", SessionRole.Enterprise, 0f, 152f);
            GUILayout.Space(10f);
            DrawRoleCard("Developer", "DEV", false, IndustrialUiTheme.AccentDeveloper,
                "Quick-launch existing I/O Tag Browser, placement reset & future scenario patch tools.", "Open Developer Tools", SessionRole.Developer, 0f, 152f);
            GUILayout.EndScrollView();
        }
        else
        {
            float gap = 14f;
            float innerW = panel.width - 52f;
            float cardW3 = (innerW - gap * 2f) / 3f;
            float cardH = 185f;

            // Row 1: 3 cards
            GUILayout.BeginHorizontal();
            DrawRoleCard("Student", "L0–L2", true, IndustrialUiTheme.AccentStudent,
                "Operate the bottling simulation, connect your local PLCSIM instance, map tags, and upload TIA archives.", "Open Student Lab", SessionRole.Student, cardW3, cardH);
            GUILayout.Space(gap);
            DrawRoleCard("Educator / SCADA", "L2", true, IndustrialUiTheme.AccentEducator,
                "Host a lab session, monitor connected students, view read-only HMI previews, and export evidence ZIPs.", "Open Educator Console", SessionRole.EducatorScada, cardW3, cardH);
            GUILayout.Space(gap);
            DrawRoleCard("Professional / MES", "L3", false, IndustrialUiTheme.AccentProfessional,
                "Production planning, work-order scheduling, OEE & changeover preview. MES services not configured yet.", "Preview MES Workspace", SessionRole.Professional, cardW3, cardH);
            GUILayout.EndHorizontal();

            GUILayout.Space(gap);

            // Row 2: 2 cards
            float cardW2 = (innerW - gap) * 0.5f;
            GUILayout.BeginHorizontal();
            DrawRoleCard("Enterprise / ERP", "L4", false, IndustrialUiTheme.AccentEnterprise,
                "Customer order tracking, BOM inventory, multi-line capacity & OTIF preview. ERP services not configured yet.", "Preview ERP Workspace", SessionRole.Enterprise, cardW2, cardH - 12f);
            GUILayout.Space(gap);
            DrawRoleCard("Developer", "DEV", false, IndustrialUiTheme.AccentDeveloper,
                "Launch existing I/O Tag Browser, PLC diagnostics & placement reset. Patch export & permissions are planned.", "Open Developer Tools", SessionRole.Developer, cardW2, cardH - 12f);
            GUILayout.EndHorizontal();
        }

        GUILayout.FlexibleSpace();
        GUILayout.Label("Workspace selection controls navigation only—it does not authenticate users or enforce server-side PLC permissions.", IndustrialUiTheme.MutedWrap);
        GUILayout.EndArea();
    }

    private void DrawRoleCard(string title, string tier, bool isLive, Color accent, string description, string buttonText, SessionRole role, float width, float height)
    {
        if (roleCardStyle == null || roleCardStyle.normal.background == null)
            roleCardStyle = new GUIStyle(IndustrialUiTheme.Card) { margin = new RectOffset(0, 0, 0, 0) };

        if (width > 0f)
            GUILayout.BeginVertical(roleCardStyle, GUILayout.Width(width), GUILayout.Height(height));
        else
            GUILayout.BeginVertical(roleCardStyle, GUILayout.ExpandWidth(true), GUILayout.Height(height));

        // Top badges row
        GUILayout.BeginHorizontal();
        Rect tierRect = GUILayoutUtility.GetRect(48f, 18f, GUILayout.Width(48f), GUILayout.Height(18f));
        IndustrialUiTheme.DrawBadge(tierRect, tier, new Color(accent.r, accent.g, accent.b, 0.18f), accent);
        GUILayout.FlexibleSpace();
        Rect statusRect = GUILayoutUtility.GetRect(60f, 18f, GUILayout.Width(60f), GUILayout.Height(18f));
        if (isLive)
            IndustrialUiTheme.DrawBadge(statusRect, "LIVE", new Color(0.063f, 0.725f, 0.506f, 0.18f), IndustrialUiTheme.AccentEducator);
        else
            IndustrialUiTheme.DrawBadge(statusRect, "PREVIEW", new Color(0.961f, 0.620f, 0.043f, 0.18f), IndustrialUiTheme.AccentProfessional);
        GUILayout.EndHorizontal();

        GUILayout.Space(8f);
        GUILayout.Label(title, IndustrialUiTheme.Heading);
        GUILayout.Space(4f);
        GUILayout.Label(description, IndustrialUiTheme.MutedWrap);
        GUILayout.FlexibleSpace();

        GUIStyle btnStyle = isLive ? IndustrialUiTheme.PrimaryButton : IndustrialUiTheme.ButtonNoWrap;
        if (GUILayout.Button(buttonText, btnStyle, GUILayout.Height(34f)))
            SelectRole(role);

        GUILayout.EndVertical();

        Rect cardRect = GUILayoutUtility.GetLastRect();
        if (Event.current.type == EventType.Repaint)
            IndustrialUiTheme.DrawAccentStrip(cardRect, accent, 3f);
    }

    private void DrawRoleToolbar()
    {
        SessionRole role = selectedRole ?? SessionRole.Student;
        string roleName = GetRoleName(role);
        Color accent = GetRoleAccent(role);

        string toggleLabel = null;
        if (role == SessionRole.Student && studentClient != null)
            toggleLabel = studentClient.IsSetupVisible ? "Hide Publisher" : "Show Publisher";
        else if (role == SessionRole.EducatorScada && educatorHost != null)
            toggleLabel = educatorHost.IsDashboardVisible ? "Hide Console" : "Show Console";
        else if (role == SessionRole.Professional || role == SessionRole.Enterprise || role == SessionRole.Developer)
            toggleLabel = roleWorkspaceOpen ? "Plant View" : "Workspace";

        float nameW = Mathf.Max(80f, IndustrialUiTheme.BodyBold.CalcSize(new GUIContent(roleName)).x + 4f);
        float toggleW = toggleLabel != null ? Mathf.Max(104f, IndustrialUiTheme.ButtonNoWrap.CalcSize(new GUIContent(toggleLabel)).x + 18f) : 0f;
        float changeW = 102f;
        float gap = 8f;
        float totalW = 14f + 10f + 8f + nameW + (toggleLabel != null ? gap + toggleW : 0f) + gap + changeW + 12f;
        const float height = 42f;

        lastRoleBarRect = new Rect(Screen.width - totalW - 12f, Screen.height - height - 12f, totalW, height);
        DesktopSceneNavigation.SetOverlaySource("RoleToolbar", lastRoleBarRect.Contains(Event.current.mousePosition));

        GUI.Box(lastRoleBarRect, GUIContent.none, IndustrialUiTheme.TopBar);

        float x = lastRoleBarRect.x + 12f;
        IndustrialUiTheme.DrawStatusDot(new Rect(x, lastRoleBarRect.y + (height - 10f) * 0.5f, 10f, 10f), accent);
        x += 18f;

        GUI.Label(new Rect(x, lastRoleBarRect.y, nameW, height), roleName, IndustrialUiTheme.BodyBold);
        x += nameW + gap;

        if (toggleLabel != null)
        {
            if (GUI.Button(new Rect(x, lastRoleBarRect.y + 6f, toggleW, height - 12f), toggleLabel, IndustrialUiTheme.ButtonNoWrap))
            {
                if (role == SessionRole.Student && studentClient != null)
                {
                    bool next = !studentClient.IsSetupVisible;
                    studentClient.SetSetupVisible(next);
                }
                else if (role == SessionRole.EducatorScada && educatorHost != null)
                {
                    bool next = !educatorHost.IsDashboardVisible;
                    educatorHost.SetDashboardVisible(next);
                }
                else
                {
                    roleWorkspaceOpen = !roleWorkspaceOpen;
                    DesktopSceneNavigation.SetOverlaySource("RoleWorkspace", roleWorkspaceOpen);
                }
            }
            x += toggleW + gap;
        }

        if (GUI.Button(new Rect(x, lastRoleBarRect.y + 6f, changeW, height - 12f), "Change role", IndustrialUiTheme.ButtonNoWrap))
            ShowRolePicker();
    }

    private void DrawRoleWorkspace()
    {
        float width = Mathf.Min(880f, Screen.width - 36f);
        float top = 66f;
        float height = Mathf.Clamp(Screen.height - top - 68f, 300f, 540f);
        Rect panel = new Rect((Screen.width - width) * 0.5f, top + Mathf.Max(0f, (Screen.height - top - 68f - height) * 0.35f), width, height);

        SessionRole role = selectedRole ?? SessionRole.Professional;
        Color accent = GetRoleAccent(role);
        string heading = role == SessionRole.Professional ? "Professional / MES Workspace"
            : role == SessionRole.Enterprise ? "Enterprise / ERP Workspace"
            : "Developer Workspace";

        GUI.Box(panel, GUIContent.none, IndustrialUiTheme.Window);
        IndustrialUiTheme.DrawAccentStrip(panel, accent, 3f);

        GUILayout.BeginArea(new Rect(panel.x + 22f, panel.y + 18f, panel.width - 44f, panel.height - 34f));

        // Header
        GUILayout.BeginHorizontal();
        GUILayout.BeginVertical();
        GUILayout.Label(heading, IndustrialUiTheme.Title);
        GUILayout.Label(role == SessionRole.Developer
            ? "Quick access to existing project tools. Authoring export and elevated permissions are not implemented yet."
            : "Preview shell — backend MES/ERP order and telemetry services are not configured in this build.",
            IndustrialUiTheme.Muted);
        GUILayout.EndVertical();
        GUILayout.FlexibleSpace();
        Rect badge = GUILayoutUtility.GetRect(72f, 22f, GUILayout.Width(72f), GUILayout.Height(22f));
        IndustrialUiTheme.DrawBadge(badge, "PREVIEW", new Color(accent.r, accent.g, accent.b, 0.18f), accent);
        GUILayout.EndHorizontal();

        GUILayout.Space(12f);
        workspaceScroll = GUILayout.BeginScrollView(workspaceScroll, GUILayout.ExpandHeight(true));

        if (role == SessionRole.Professional)
            DrawMesPreviewContent();
        else if (role == SessionRole.Enterprise)
            DrawErpPreviewContent();
        else
            DrawDeveloperWorkspaceContent();

        GUILayout.EndScrollView();
        GUILayout.Space(10f);

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Continue to Plant View", IndustrialUiTheme.PrimaryButton, GUILayout.Width(190f), GUILayout.Height(34f)))
        {
            roleWorkspaceOpen = false;
            DesktopSceneNavigation.SetOverlaySource("RoleWorkspace", false);
        }
        GUILayout.FlexibleSpace();
        if (GUILayout.Button("Return to Role Selection", IndustrialUiTheme.ButtonNoWrap, GUILayout.Width(190f), GUILayout.Height(34f)))
            ShowRolePicker();
        GUILayout.EndHorizontal();

        GUILayout.EndArea();
    }

    private void DrawMesPreviewContent()
    {
        GUILayout.BeginHorizontal();
        for (int i = 0; i < MesTabs.Length; i++)
        {
            GUIStyle st = (mesTabIndex == i) ? IndustrialUiTheme.PrimaryButton : IndustrialUiTheme.ButtonNoWrap;
            if (GUILayout.Button(MesTabs[i], st, GUILayout.Height(28f)))
                mesTabIndex = i;
        }
        GUILayout.EndHorizontal();
        GUILayout.Space(12f);

        GUILayout.BeginHorizontal();
        DrawMetricCard("OEE", "--%", "MES service offline");
        GUILayout.Space(8f);
        DrawMetricCard("AVAILABILITY", "--%", "No line feed");
        GUILayout.Space(8f);
        DrawMetricCard("PERFORMANCE", "--%", "No Takt source");
        GUILayout.Space(8f);
        DrawMetricCard("QUALITY", "--%", "No reject tags");
        GUILayout.EndHorizontal();
        GUILayout.Space(10f);

        switch (mesTabIndex)
        {
            case 0:
                DrawStatusCard("Work Orders (Not Connected)", "No MES order service is configured. Once connected, released orders will appear here with SKU, line assignment, target quantity, and progress.");
                break;
            case 1:
                DrawStatusCard("OEE & Takt Tracking (Not Connected)", "Planned vs. actual bottles per minute, downtime attribution, and quality loss require routed PLC counter tags.");
                break;
            case 2:
                DrawStatusCard("SKU Changeover / SMED (Not Connected)", "Changeover timers and setup checklists will track transition loss between bottle formats.");
                break;
            default:
                DrawStatusCard("Allowlisted PLC Setpoints (Blocked)", "No recipe or setpoint writes are available from this preview workspace.");
                break;
        }
    }

    private void DrawErpPreviewContent()
    {
        GUILayout.BeginHorizontal();
        DrawMetricCard("OPEN ORDERS", "--", "ERP offline");
        GUILayout.Space(8f);
        DrawMetricCard("OTIF RISK", "--", "No due dates");
        GUILayout.Space(8f);
        DrawMetricCard("BOTTLE STOCK", "--", "BOM unlinked");
        GUILayout.Space(8f);
        DrawMetricCard("UNIT COST", "--", "Cost ledger offline");
        GUILayout.EndHorizontal();
        GUILayout.Space(10f);

        GUILayout.BeginVertical(IndustrialUiTheme.Card);
        GUILayout.Label("CUSTOMER ORDER LEDGER  ·  PREVIEW", IndustrialUiTheme.SectionLabel);
        GUILayout.Space(6f);
        GUILayout.BeginHorizontal(IndustrialUiTheme.CardSubtle);
        GUILayout.Label("Order ID", IndustrialUiTheme.Muted, GUILayout.Width(110f));
        GUILayout.Label("Customer", IndustrialUiTheme.Muted, GUILayout.ExpandWidth(true));
        GUILayout.Label("SKU", IndustrialUiTheme.Muted, GUILayout.Width(120f));
        GUILayout.Label("Line", IndustrialUiTheme.Muted, GUILayout.Width(70f));
        GUILayout.Label("Status", IndustrialUiTheme.Muted, GUILayout.Width(90f));
        GUILayout.EndHorizontal();
        GUILayout.Space(8f);
        GUILayout.Label("ERP order creation, prioritization, BOM consumption, and capacity reports are not connected in this build. This role has zero PLC read or write integration.", IndustrialUiTheme.MutedWrap);
        GUILayout.EndVertical();
    }

    private void DrawDeveloperWorkspaceContent()
    {
        GUILayout.Label("AVAILABLE PROJECT TOOLS", IndustrialUiTheme.SectionLabel);
        GUILayout.Space(4f);
        GUILayout.BeginHorizontal();

        GUILayout.BeginVertical(IndustrialUiTheme.Card, GUILayout.ExpandWidth(true));
        GUILayout.Label("I/O Tag Browser", IndustrialUiTheme.Heading);
        GUILayout.Label("Search, filter, inspect PLC addresses, and export loaded realvirtual signals to Excel.", IndustrialUiTheme.MutedWrap);
        GUILayout.Space(6f);
        if (GUILayout.Button("Open Tag Browser", IndustrialUiTheme.PrimaryButton, GUILayout.Height(30f)))
        {
            roleWorkspaceOpen = false;
            DesktopSceneNavigation.SetOverlaySource("RoleWorkspace", false);
            if (homeDashboard == null) homeDashboard = FindAnyObjectByType<HomeDashboardView>();
            if (homeDashboard != null) homeDashboard.OpenTagBrowser();
        }
        GUILayout.EndVertical();

        GUILayout.Space(10f);

        GUILayout.BeginVertical(IndustrialUiTheme.Card, GUILayout.ExpandWidth(true));
        GUILayout.Label("PLC Diagnostics & Reset", IndustrialUiTheme.Heading);
        GUILayout.Label("Open the PLC connection dashboard or reset placeable bottles and scene objects.", IndustrialUiTheme.MutedWrap);
        GUILayout.Space(6f);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("PLC Dashboard", IndustrialUiTheme.ButtonNoWrap, GUILayout.Height(30f)))
        {
            roleWorkspaceOpen = false;
            DesktopSceneNavigation.SetOverlaySource("RoleWorkspace", false);
            SetHomeDashboard(true);
        }
        if (GUILayout.Button("Reset Objects", IndustrialUiTheme.ButtonNoWrap, GUILayout.Height(30f)))
        {
            ScenePlacementManager pm = FindAnyObjectByType<ScenePlacementManager>();
            if (pm != null)
            {
                pm.ResetPlaceableObjects();
                devActionNote = "Placeable scene objects reset.";
            }
            else
            {
                devActionNote = "ScenePlacementManager not found in active scene.";
            }
        }
        GUILayout.EndHorizontal();
        GUILayout.EndVertical();

        GUILayout.EndHorizontal();

        if (!string.IsNullOrEmpty(devActionNote))
        {
            GUILayout.Space(6f);
            GUILayout.Label(devActionNote, IndustrialUiTheme.Muted);
        }

        GUILayout.Space(12f);
        GUILayout.Label("PLANNED AUTHORING FEATURES", IndustrialUiTheme.SectionLabel);
        GUILayout.Space(4f);
        DrawStatusCard("Scenario Patching & Permissions (Not Implemented)",
            "Runtime prefab whitelisting and scenario_patch.json export are not implemented as role tools yet. Choosing Developer grants no additional PLC write privileges.");
    }

    private void DrawMetricCard(string label, string value, string sub)
    {
        GUILayout.BeginVertical(IndustrialUiTheme.Card, GUILayout.ExpandWidth(true), GUILayout.Height(82f));
        GUILayout.Label(label, IndustrialUiTheme.SectionLabel);
        GUILayout.Space(2f);
        GUILayout.Label(value, IndustrialUiTheme.Title);
        GUILayout.Label(sub, IndustrialUiTheme.Muted);
        GUILayout.EndVertical();
    }

    private void DrawStatusCard(string heading, string message)
    {
        GUILayout.BeginVertical(IndustrialUiTheme.Card);
        GUILayout.Label(heading, IndustrialUiTheme.Heading);
        GUILayout.Space(4f);
        GUILayout.Label(message, IndustrialUiTheme.MutedWrap);
        GUILayout.EndVertical();
        GUILayout.Space(8f);
    }

    private void StopRoleSession()
    {
        if (studentClient != null) studentClient.StopPublishing();
        if (educatorHost != null) educatorHost.StopHost();
    }

    private static string GetRoleName(SessionRole role)
    {
        switch (role)
        {
            case SessionRole.Student: return "Student";
            case SessionRole.EducatorScada: return "Educator / SCADA";
            case SessionRole.Professional: return "Professional / MES";
            case SessionRole.Enterprise: return "Enterprise / ERP";
            case SessionRole.Developer: return "Developer";
            default: return "Workspace";
        }
    }

    private static Color GetRoleAccent(SessionRole role)
    {
        switch (role)
        {
            case SessionRole.Student: return IndustrialUiTheme.AccentStudent;
            case SessionRole.EducatorScada: return IndustrialUiTheme.AccentEducator;
            case SessionRole.Professional: return IndustrialUiTheme.AccentProfessional;
            case SessionRole.Enterprise: return IndustrialUiTheme.AccentEnterprise;
            case SessionRole.Developer: return IndustrialUiTheme.AccentDeveloper;
            default: return IndustrialUiTheme.AccentStudent;
        }
    }

    private void OnDestroy()
    {
        IsChoosingRole = false;
        ActiveRole = null;
        DesktopSceneNavigation.SetOverlaySource("RolePicker", false);
        DesktopSceneNavigation.SetOverlaySource("RoleWorkspace", false);
        DesktopSceneNavigation.SetOverlaySource("RoleToolbar", false);
    }
}