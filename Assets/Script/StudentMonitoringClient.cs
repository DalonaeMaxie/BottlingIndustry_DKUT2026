using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

public sealed class StudentMonitoringClient : MonoBehaviour
{
    [Header("LAN Host")]
    [SerializeField] private string hostAddress = "127.0.0.1";
    [SerializeField] private int hostPort = 47831;
    [SerializeField] private string sessionToken = string.Empty;
    [SerializeField] private string studentId = string.Empty;
    [SerializeField] private string displayName = string.Empty;
    [SerializeField] private string scenarioId = "bottling_fault_recovery";
    [SerializeField] private float publishIntervalSeconds = 1f;

    [Header("Read-only PLC tag catalog")]
    [Tooltip("Configure PLC output (%Q) addresses from the verified TIA tag table. Disabled/unmapped tags are not sent.")]
    [SerializeField]
    private List<MonitoringTagDefinition> tags = new List<MonitoringTagDefinition>
    {
        new MonitoringTagDefinition { logicalName = "HMI_ErrorsActive", type = MonitoringTagType.Bool, enabled = false },
        new MonitoringTagDefinition { logicalName = "Machine_Running", type = MonitoringTagType.Bool, enabled = false }
    };

    [Header("Submission")]
    [SerializeField] private string tiaArchivePath = string.Empty;
    [SerializeField] private bool showSetup = true;
    [SerializeField] private bool showTagConfiguration;

    private UnityPLCConnectBridge bridge;
    private WinCCScreenReceiver screenReceiver;
    private bool publishing;
    private float nextPublishTime;
    private int sendInProgress;
    private string statusMessage = "Not connected to an educator host.";
    private string lastHmiError;
    private string fileUploadStatus = string.Empty;
    private bool showTokenPlain;
    private bool hasDrawerFocus;
    private Vector2 drawerScroll;

    private const int HmiPreviewWidth = 640;
    private const int HmiPreviewHeight = 360;

    public bool IsPublishing => publishing;
    public bool IsSetupVisible => showSetup;

    private void Awake() => ResolveLocalComponents();
    private void OnEnable() => ResolveLocalComponents();

    private void OnDisable()
    {
        hasDrawerFocus = false;
        DesktopSceneNavigation.SetOverlaySource("StudentDrawer", false);
    }

    private void OnDestroy()
    {
        hasDrawerFocus = false;
        DesktopSceneNavigation.SetOverlaySource("StudentDrawer", false);
    }

    private void ResolveLocalComponents()
    {
        if (bridge == null) bridge = FindAnyObjectByType<UnityPLCConnectBridge>();
        if (screenReceiver == null) screenReceiver = FindAnyObjectByType<WinCCScreenReceiver>();
    }

    private void Update()
    {
        if (!publishing || Time.unscaledTime < nextPublishTime || Interlocked.CompareExchange(ref sendInProgress, 1, 0) != 0)
            return;

        nextPublishTime = Time.unscaledTime + Mathf.Clamp(publishIntervalSeconds, 0.5f, 10f);
        try
        {
            StudentMonitoringPacket packet = BuildPacket();
            Task.Run(() => SendTelemetry(packet));
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref sendInProgress, 0);
            statusMessage = "Could not prepare monitoring data: " + ex.Message;
        }
    }

    private StudentMonitoringPacket BuildPacket()
    {
        ResolveLocalComponents();
        var values = new List<MonitoringTagValue>();
        if (bridge != null && bridge.IsConnected && tags != null)
        {
            int outputLength = bridge.OutputBuffer != null ? bridge.OutputBuffer.Length : 0;
            for (int i = 0; i < tags.Count; i++)
            {
                MonitoringTagDefinition def = tags[i];
                if (def == null || !def.enabled || string.IsNullOrWhiteSpace(def.logicalName)) continue;
                if (def.byteOffset < 0 || def.byteOffset >= outputLength) continue;

                var value = new MonitoringTagValue { logicalName = def.logicalName.Trim(), type = def.type };
                switch (def.type)
                {
                    case MonitoringTagType.Bool:
                        if (def.bitIndex < 0 || def.bitIndex > 7) continue;
                        value.boolValue = bridge.ReadOutputBit(def.byteOffset, def.bitIndex);
                        break;
                    case MonitoringTagType.Byte:
                        value.byteValue = bridge.ReadOutputByte(def.byteOffset);
                        break;
                    case MonitoringTagType.Float:
                        if (def.byteOffset + 3 >= outputLength) continue;
                        value.floatValue = bridge.ReadOutputFloat(def.byteOffset);
                        break;
                    default:
                        continue;
                }
                values.Add(value);
            }
        }

        string hmiImage = TryCaptureHmiPreview(out bool hmiAvailable);
        return new StudentMonitoringPacket
        {
            studentId = MonitoringWireProtocol.SafeStudentId(studentId),
            displayName = string.IsNullOrWhiteSpace(displayName) ? studentId : displayName.Trim(),
            scenarioId = scenarioId,
            observedUtc = DateTime.UtcNow.ToString("o"),
            plcConnected = bridge != null && bridge.IsConnected,
            helperRunning = bridge != null && bridge.serviceAlive,
            plcState = bridge != null ? bridge.plcOperatingState : (byte)0,
            hmiAvailable = hmiAvailable,
            clientError = lastHmiError,
            tags = values.ToArray(),
            hmiJpegBase64 = hmiImage
        };
    }

    private string TryCaptureHmiPreview(out bool available)
    {
        available = false;
        if (screenReceiver == null || !screenReceiver.IsReceivingFrames) return string.Empty;
        Texture source = screenReceiver.ScreenTexture;
        if (source == null) return string.Empty;

        RenderTexture target = null;
        Texture2D preview = null;
        RenderTexture previous = RenderTexture.active;
        try
        {
            target = RenderTexture.GetTemporary(HmiPreviewWidth, HmiPreviewHeight, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(source, target);
            RenderTexture.active = target;
            preview = new Texture2D(HmiPreviewWidth, HmiPreviewHeight, TextureFormat.RGB24, false);
            preview.ReadPixels(new Rect(0, 0, HmiPreviewWidth, HmiPreviewHeight), 0, 0, false);
            preview.Apply(false, false);
            byte[] jpeg = preview.EncodeToJPG(55);
            if (jpeg.Length > 1024 * 1024)
                throw new InvalidDataException("Compressed HMI preview exceeded 1 MB.");
            lastHmiError = null;
            available = true;
            return Convert.ToBase64String(jpeg);
        }
        catch (Exception ex)
        {
            lastHmiError = "HMI preview capture failed: " + ex.Message;
            return string.Empty;
        }
        finally
        {
            RenderTexture.active = previous;
            if (target != null) RenderTexture.ReleaseTemporary(target);
            if (preview != null) Destroy(preview);
        }
    }

    private void SendTelemetry(StudentMonitoringPacket packet)
    {
        try
        {
            var frame = new MonitoringFrame { messageType = "telemetry", sessionToken = sessionToken, telemetry = packet };
            byte[] payload = Encoding.UTF8.GetBytes(JsonUtility.ToJson(frame));
            using (var client = new TcpClient())
            {
                client.SendTimeout = 10000;
                client.ReceiveTimeout = 10000;
                client.Connect(hostAddress, hostPort);
                using (NetworkStream stream = client.GetStream())
                {
                    MonitoringWireProtocol.WriteFrame(stream, payload);
                    if (!MonitoringWireProtocol.TryReadFrame(stream, out byte[] response) || Encoding.UTF8.GetString(response) != "OK")
                        throw new IOException("Educator host did not acknowledge the telemetry packet.");
                }
            }
            statusMessage = "Last sent at " + DateTime.UtcNow.ToString("T");
        }
        catch (Exception ex)
        {
            statusMessage = "Connection failed: " + ex.Message;
        }
        finally
        {
            Interlocked.Exchange(ref sendInProgress, 0);
        }
    }

    public void StartPublishing()
    {
        try
        {
            studentId = MonitoringWireProtocol.SafeStudentId(studentId);
            if (string.IsNullOrWhiteSpace(hostAddress) || string.IsNullOrWhiteSpace(sessionToken))
                throw new InvalidOperationException("Enter the educator host IP and session token.");
            if (hostPort < 1024 || hostPort > 65535)
                throw new InvalidOperationException("Choose a TCP port between 1024 and 65535.");
            if (string.IsNullOrWhiteSpace(displayName))
                displayName = studentId;
            publishing = true;
            nextPublishTime = 0f;
            statusMessage = "Connecting to educator monitoring host...";
        }
        catch (Exception ex)
        {
            statusMessage = ex.Message;
        }
    }

    public void StopPublishing()
    {
        publishing = false;
        statusMessage = "Monitoring stopped.";
    }

    public void SetSetupVisible(bool visible)
    {
        showSetup = visible;
        if (!visible)
        {
            hasDrawerFocus = false;
            DesktopSceneNavigation.SetOverlaySource("StudentDrawer", false);
        }
    }

    public void UploadTiaArchive()
    {
        if (Interlocked.CompareExchange(ref sendInProgress, 1, 0) != 0)
        {
            fileUploadStatus = "A send is in progress; try again shortly.";
            return;
        }

        try
        {
            string path = (tiaArchivePath ?? string.Empty).Trim().Trim('"');
            if (!File.Exists(path))
                throw new FileNotFoundException("Select an existing .zapXX or .zip archive.", path);
            FileInfo file = new FileInfo(path);
            if (file.Length <= 0 || file.Length > MonitoringWireProtocol.MaximumDeliverableBytes)
                throw new InvalidDataException("Archive must be between 1 byte and 2 GB.");

            var upload = new DeliverableFrame
            {
                messageType = "deliverable",
                sessionToken = sessionToken,
                studentId = MonitoringWireProtocol.SafeStudentId(studentId),
                displayName = string.IsNullOrWhiteSpace(displayName) ? studentId : displayName.Trim(),
                fileName = Path.GetFileName(path),
                fileLength = file.Length
            };
            Task.Run(() => SendArchive(path, upload));
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref sendInProgress, 0);
            fileUploadStatus = ex.Message;
        }
    }

    private void SendArchive(string path, DeliverableFrame upload)
    {
        try
        {
            byte[] metadata = Encoding.UTF8.GetBytes(JsonUtility.ToJson(upload));
            using (var client = new TcpClient())
            {
                client.SendTimeout = 120000;
                client.ReceiveTimeout = 120000;
                client.Connect(hostAddress, hostPort);
                using (NetworkStream network = client.GetStream())
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    MonitoringWireProtocol.WriteFrame(network, metadata);
                    byte[] buffer = new byte[64 * 1024];
                    int read;
                    while ((read = file.Read(buffer, 0, buffer.Length)) > 0)
                        network.Write(buffer, 0, read);
                    network.Flush();
                    if (!MonitoringWireProtocol.TryReadFrame(network, out byte[] response))
                        throw new IOException("Host closed before acknowledging archive.");
                    string result = Encoding.UTF8.GetString(response);
                    if (!result.StartsWith("OK|", StringComparison.Ordinal))
                        throw new IOException("Host rejected archive: " + result);
                    fileUploadStatus = "Uploaded · SHA-256 " + IndustrialUiTheme.TruncateMiddle(result.Substring(3), 8, 6);
                }
            }
        }
        catch (Exception ex)
        {
            fileUploadStatus = "Upload failed: " + ex.Message;
        }
        finally
        {
            Interlocked.Exchange(ref sendInProgress, 0);
        }
    }

    private void OnGUI()
    {
        if (!showSetup || SessionRoleSelectionView.IsChoosingRole || DesktopSceneNavigation.IsSettingsOpen ||
            HomeDashboardView.IsDashboardOpen || HomeDashboardView.IsTagBrowserPanelOpen)
        {
            DesktopSceneNavigation.SetOverlaySource("StudentDrawer", false);
            return;
        }

        IndustrialUiTheme.EnsureInitialized();
        GUI.depth = -22;

        float width = Mathf.Min(390f, Screen.width - 24f);
        float top = 66f;
        float height = Mathf.Max(220f, Screen.height - top - 66f);
        Rect area = new Rect(Screen.width - width - 12f, top, width, height);

        bool over = area.Contains(Event.current.mousePosition);
        if (Event.current.type == EventType.MouseDown)
            hasDrawerFocus = over;
        DesktopSceneNavigation.SetOverlaySource("StudentDrawer", over || hasDrawerFocus);

        GUI.Box(area, GUIContent.none, IndustrialUiTheme.Window);
        IndustrialUiTheme.DrawAccentStrip(area, IndustrialUiTheme.AccentStudent, 3f);

        GUILayout.BeginArea(new Rect(area.x + 14f, area.y + 12f, area.width - 28f, area.height - 24f));

        // Header
        GUILayout.BeginHorizontal();
        Rect dotRect = GUILayoutUtility.GetRect(10f, 10f, GUILayout.Width(10f), GUILayout.Height(26f));
        IndustrialUiTheme.DrawStatusDot(new Rect(dotRect.x, dotRect.y + 8f, 10f, 10f),
            publishing ? IndustrialUiTheme.AccentEducator : IndustrialUiTheme.TextMuted);
        GUILayout.Space(4f);
        GUILayout.Label("Session Publisher", IndustrialUiTheme.Heading);
        GUILayout.FlexibleSpace();
        if (GUILayout.Button("Hide", IndustrialUiTheme.ButtonNoWrap, GUILayout.Width(58f), GUILayout.Height(26f)))
            SetSetupVisible(false);
        GUILayout.EndHorizontal();

        GUILayout.Space(8f);
        drawerScroll = GUILayout.BeginScrollView(drawerScroll, GUILayout.ExpandHeight(true));

        // Step 1: Connect
        GUILayout.BeginVertical(IndustrialUiTheme.Card);
        GUILayout.Label("1 · CONNECT TO LAB HOST", IndustrialUiTheme.SectionLabel);
        GUILayout.Space(4f);

        GUILayout.BeginHorizontal();
        GUILayout.BeginVertical(GUILayout.ExpandWidth(true));
        GUILayout.Label("Student ID", IndustrialUiTheme.Muted);
        studentId = GUILayout.TextField(studentId, IndustrialUiTheme.Field, GUILayout.Height(26f));
        GUILayout.EndVertical();
        GUILayout.Space(6f);
        GUILayout.BeginVertical(GUILayout.ExpandWidth(true));
        GUILayout.Label("Display Name", IndustrialUiTheme.Muted);
        displayName = GUILayout.TextField(displayName, IndustrialUiTheme.Field, GUILayout.Height(26f));
        GUILayout.EndVertical();
        GUILayout.EndHorizontal();

        GUILayout.Space(4f);
        GUILayout.BeginHorizontal();
        GUILayout.BeginVertical(GUILayout.ExpandWidth(true));
        GUILayout.Label("Host IPv4 / Hostname", IndustrialUiTheme.Muted);
        hostAddress = GUILayout.TextField(hostAddress, IndustrialUiTheme.Field, GUILayout.Height(26f));
        GUILayout.EndVertical();
        GUILayout.Space(6f);
        GUILayout.BeginVertical(GUILayout.Width(78f));
        GUILayout.Label("Port", IndustrialUiTheme.Muted);
        string portText = GUILayout.TextField(hostPort.ToString(CultureInfo.InvariantCulture), IndustrialUiTheme.Field, GUILayout.Height(26f));
        if (int.TryParse(portText, out int parsedPort)) hostPort = parsedPort;
        GUILayout.EndVertical();
        GUILayout.EndHorizontal();

        GUILayout.Space(4f);
        GUILayout.Label("Session Token", IndustrialUiTheme.Muted);
        GUILayout.BeginHorizontal();
        sessionToken = showTokenPlain
            ? GUILayout.TextField(sessionToken, IndustrialUiTheme.Field, GUILayout.Height(26f))
            : GUILayout.PasswordField(sessionToken, '*', IndustrialUiTheme.Field, GUILayout.Height(26f));
        if (GUILayout.Button(showTokenPlain ? "Hide" : "Show", IndustrialUiTheme.ButtonNoWrap, GUILayout.Width(54f), GUILayout.Height(26f)))
            showTokenPlain = !showTokenPlain;
        GUILayout.EndHorizontal();

        GUILayout.Space(4f);
        GUILayout.Label("Scenario ID", IndustrialUiTheme.Muted);
        scenarioId = GUILayout.TextField(scenarioId, IndustrialUiTheme.Field, GUILayout.Height(26f));

        GUILayout.Space(6f);
        GUILayout.Label(statusMessage, IndustrialUiTheme.MutedWrap);
        GUILayout.Space(6f);

        if (!publishing)
        {
            if (GUILayout.Button("Join / Send Monitoring", IndustrialUiTheme.PrimaryButton, GUILayout.Height(32f)))
                StartPublishing();
        }
        else if (GUILayout.Button("Stop Monitoring", IndustrialUiTheme.DangerButton, GUILayout.Height(32f)))
        {
            StopPublishing();
        }
        GUILayout.EndVertical();

        GUILayout.Space(8f);

        // Step 2: Tag Mapping
        GUILayout.BeginVertical(IndustrialUiTheme.Card);
        GUILayout.BeginHorizontal();
        GUILayout.Label("2 · PLC TAG MAPPING", IndustrialUiTheme.SectionLabel);
        GUILayout.FlexibleSpace();
        GUILayout.Label($"{CountEnabledTags()} active", IndustrialUiTheme.Muted);
        GUILayout.EndHorizontal();
        GUILayout.Space(4f);
        if (GUILayout.Button(showTagConfiguration ? "Hide Tag Mapping" : "Configure PLC Tags", IndustrialUiTheme.ButtonNoWrap, GUILayout.Height(28f)))
            showTagConfiguration = !showTagConfiguration;
        if (showTagConfiguration)
            DrawTagConfiguration();
        GUILayout.EndVertical();

        GUILayout.Space(8f);

        // Step 3: Archive Submission
        GUILayout.BeginVertical(IndustrialUiTheme.Card);
        GUILayout.Label("3 · SUBMIT TIA ARCHIVE", IndustrialUiTheme.SectionLabel);
        GUILayout.Space(4f);
        GUILayout.Label("Path (.zapXX or .zip)", IndustrialUiTheme.Muted);
        tiaArchivePath = GUILayout.TextField(tiaArchivePath, IndustrialUiTheme.Field, GUILayout.Height(26f));
        GUILayout.Space(6f);
        if (GUILayout.Button("Upload Archive to Educator", IndustrialUiTheme.SuccessButton, GUILayout.Height(30f)))
            UploadTiaArchive();
        if (!string.IsNullOrEmpty(fileUploadStatus))
        {
            GUILayout.Space(4f);
            GUILayout.Label(fileUploadStatus, IndustrialUiTheme.MutedWrap);
        }
        GUILayout.Space(4f);
        GUILayout.Label("HMI frames are read-only; educator has no PLC/HMI command path.", IndustrialUiTheme.MutedWrap);
        GUILayout.EndVertical();

        GUILayout.EndScrollView();
        GUILayout.EndArea();
    }

    private void DrawTagConfiguration()
    {
        GUILayout.Space(6f);
        for (int i = 0; i < tags.Count; i++)
        {
            MonitoringTagDefinition tag = tags[i];
            if (tag == null) continue;
            GUILayout.BeginVertical(IndustrialUiTheme.CardSubtle);
            GUILayout.BeginHorizontal();
            tag.enabled = GUILayout.Toggle(tag.enabled, string.Empty, GUILayout.Width(20f));
            tag.logicalName = GUILayout.TextField(tag.logicalName, IndustrialUiTheme.Field, GUILayout.ExpandWidth(true), GUILayout.Height(24f));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            tag.type = (MonitoringTagType)GUILayout.SelectionGrid((int)tag.type, new[] { "Bool", "Byte", "Float" }, 3, IndustrialUiTheme.ButtonNoWrap, GUILayout.Height(24f));
            GUILayout.Label("B", IndustrialUiTheme.Muted, GUILayout.Width(12f));
            string byteOffset = GUILayout.TextField(tag.byteOffset.ToString(CultureInfo.InvariantCulture), IndustrialUiTheme.Field, GUILayout.Width(36f), GUILayout.Height(24f));
            if (int.TryParse(byteOffset, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedOffset))
                tag.byteOffset = Mathf.Max(0, parsedOffset);
            if (tag.type == MonitoringTagType.Bool)
            {
                GUILayout.Label("b", IndustrialUiTheme.Muted, GUILayout.Width(10f));
                string bitIndex = GUILayout.TextField(tag.bitIndex.ToString(CultureInfo.InvariantCulture), IndustrialUiTheme.Field, GUILayout.Width(28f), GUILayout.Height(24f));
                if (int.TryParse(bitIndex, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedBit))
                    tag.bitIndex = Mathf.Clamp(parsedBit, 0, 7);
            }
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
            GUILayout.Space(4f);
        }
        if (GUILayout.Button("+ Add Tag", IndustrialUiTheme.ButtonNoWrap, GUILayout.Height(26f)))
            tags.Add(new MonitoringTagDefinition { logicalName = "New_Tag", type = MonitoringTagType.Bool, enabled = false });
    }

    private int CountEnabledTags()
    {
        int count = 0;
        for (int i = 0; i < tags.Count; i++)
            if (tags[i] != null && tags[i].enabled) count++;
        return count;
    }
}

/// <summary>
/// Legacy standalone LAN chooser — skipped automatically when SessionRoleSelectionView is active
/// so there is never a duplicate role prompt or duplicate host/student component.
/// </summary>
public sealed class SessionMonitoringLauncher : MonoBehaviour
{
    private EducatorMonitoringHost host;
    private StudentMonitoringClient student;
    private bool showingRoleChooser = true;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (FindAnyObjectByType<SessionRoleSelectionView>() != null ||
            FindAnyObjectByType<SessionMonitoringLauncher>() != null)
            return;

        var root = new GameObject("LAN Session Monitoring");
        DontDestroyOnLoad(root);
        root.AddComponent<SessionMonitoringLauncher>();
    }

    private void Awake()
    {
        host = gameObject.AddComponent<EducatorMonitoringHost>();
        student = gameObject.AddComponent<StudentMonitoringClient>();
        host.enabled = false;
        student.enabled = false;
    }

    private void OnGUI()
    {
        if (!showingRoleChooser || FindAnyObjectByType<SessionRoleSelectionView>() != null)
            return;

        IndustrialUiTheme.EnsureInitialized();
        GUI.depth = -23;
        float width = Mathf.Min(420f, Screen.width - 30f);
        GUILayout.BeginArea(new Rect((Screen.width - width) * 0.5f, 24f, width, 168f), GUIContent.none, IndustrialUiTheme.Window);
        GUILayout.Label("LAN Training Session", IndustrialUiTheme.Heading);
        GUILayout.Label("Choose the monitoring session role for this computer.", IndustrialUiTheme.MutedWrap);
        GUILayout.Space(8f);
        if (GUILayout.Button("Educator — Host and monitor students", IndustrialUiTheme.SuccessButton, GUILayout.Height(34f)))
        {
            showingRoleChooser = false;
            host.enabled = true;
        }
        GUILayout.Space(4f);
        if (GUILayout.Button("Student — Join educator session", IndustrialUiTheme.PrimaryButton, GUILayout.Height(34f)))
        {
            showingRoleChooser = false;
            student.enabled = true;
        }
        GUILayout.EndArea();
    }
}