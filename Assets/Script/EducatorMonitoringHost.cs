using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

public sealed class EducatorMonitoringHost : MonoBehaviour
{
    [Header("LAN Session")]
    [SerializeField] private int listenPort = 47831;
    [SerializeField] private string scenarioId = "bottling_fault_recovery";
    [SerializeField] private bool showDashboard = true;

    [Header("Host-authored scenario checks")]
    [SerializeField]
    private List<MonitoringScenarioCondition> conditions = new List<MonitoringScenarioCondition>
    {
        new MonitoringScenarioCondition
        {
            stepId = "hmi_errors_clear",
            title = "HMI error tab is clear",
            logicalTag = "HMI_ErrorsActive",
            type = MonitoringTagType.Bool,
            expectedBool = false,
            dwellSeconds = 2f,
            enabled = true
        },
        new MonitoringScenarioCondition
        {
            stepId = "industry_running",
            title = "Production line is running",
            logicalTag = "Machine_Running",
            type = MonitoringTagType.Bool,
            expectedBool = true,
            dwellSeconds = 5f,
            enabled = true
        }
    };

    private readonly ConcurrentQueue<StudentMonitoringPacket> pendingTelemetry = new ConcurrentQueue<StudentMonitoringPacket>();
    private readonly ConcurrentQueue<SubmittedProjectRecord> pendingSubmissions = new ConcurrentQueue<SubmittedProjectRecord>();
    private readonly ConcurrentQueue<string> pendingListenerErrors = new ConcurrentQueue<string>();
    private readonly Dictionary<string, MonitoringStudentRecord> students = new Dictionary<string, MonitoringStudentRecord>(StringComparer.OrdinalIgnoreCase);

    private EducatorMonitoringListener listener;
    private EducatorMonitoringDatabase database;
    private string sessionToken;
    private string sessionId;
    private string statusMessage = "Host stopped.";
    private string selectedStudentId = string.Empty;
    private Vector2 rosterScroll;
    private Vector2 detailScroll;
    private bool showTokenPlain;
    private bool showDbPath;
    private bool showChecks = true;
    private string copyFeedback;
    private float copyFeedbackUntil;

    public IReadOnlyDictionary<string, MonitoringStudentRecord> Students => students;
    public string SessionToken => sessionToken;
    public bool IsDashboardVisible => showDashboard;

    private void Awake()
    {
        sessionToken = CreateSessionToken();
    }

    private void OnDisable() => DesktopSceneNavigation.SetOverlaySource("EducatorConsole", false);

    private void Update()
    {
        while (pendingTelemetry.TryDequeue(out StudentMonitoringPacket packet))
            ProcessTelemetry(packet);

        while (pendingSubmissions.TryDequeue(out SubmittedProjectRecord submission))
            ProcessSubmission(submission);

        while (pendingListenerErrors.TryDequeue(out string listenerError))
        {
            statusMessage = "Rejected or failed LAN request: " + listenerError;
            Debug.LogWarning("[EducatorMonitoringHost] " + statusMessage, this);
        }
    }

    public bool StartHost(out string error)
    {
        error = null;
        if (listener != null) return true;

        if (listenPort < 1024 || listenPort > 65535)
        {
            error = "Choose a TCP port between 1024 and 65535.";
            return false;
        }

        try
        {
            sessionId = Guid.NewGuid().ToString("N");
            sessionToken = CreateSessionToken();
            foreach (MonitoringStudentRecord previousRecord in students.Values)
                if (previousRecord.hmiTexture != null) Destroy(previousRecord.hmiTexture);
            students.Clear();
            selectedStudentId = string.Empty;

            string root = Path.Combine(Application.persistentDataPath, "EducatorMonitoring");
            Directory.CreateDirectory(root);
            database = new EducatorMonitoringDatabase(Path.Combine(root, "educator-monitoring.db"));
            listener = new EducatorMonitoringListener(listenPort, sessionToken, sessionId,
                Path.Combine(root, "StudentSubmissions", sessionId),
                packet => pendingTelemetry.Enqueue(packet),
                record => pendingSubmissions.Enqueue(record),
                errorText => pendingListenerErrors.Enqueue(errorText));
            listener.Start();
            statusMessage = $"Listening on TCP {listenPort}. Share the session token with students on the trusted LAN.";
            return true;
        }
        catch (Exception ex)
        {
            listener?.Dispose();
            listener = null;
            database?.Dispose();
            database = null;
            error = $"Could not start the monitoring host: {ex.Message}";
            statusMessage = error;
            return false;
        }
    }

    public void StopHost()
    {
        listener?.Dispose();
        listener = null;
        database?.Dispose();
        database = null;
        statusMessage = "Host stopped. Recorded telemetry and archives remain on this PC.";
    }

    public void SetDashboardVisible(bool visible)
    {
        showDashboard = visible;
        DesktopSceneNavigation.SetOverlaySource("EducatorConsole", visible);
    }

    private void ProcessTelemetry(StudentMonitoringPacket packet)
    {
        if (packet == null || string.IsNullOrWhiteSpace(packet.studentId) ||
            !string.Equals(packet.sessionId, sessionId, StringComparison.Ordinal))
            return;

        DateTime receivedUtc = DateTime.UtcNow;
        packet.observedUtc = receivedUtc.ToString("o", CultureInfo.InvariantCulture);
        packet.scenarioId = scenarioId;

        if (!students.TryGetValue(packet.studentId, out MonitoringStudentRecord record))
        {
            record = new MonitoringStudentRecord();
            students.Add(packet.studentId, record);
        }

        record.packet = packet;
        record.lastSeenUtc = receivedUtc;
        if (!record.scenarioStartedUtc.HasValue && packet.plcConnected)
            record.scenarioStartedUtc = receivedUtc;
        if ((!packet.hmiAvailable || string.IsNullOrEmpty(packet.hmiJpegBase64)) && record.hmiTexture != null)
        {
            Destroy(record.hmiTexture);
            record.hmiTexture = null;
        }
        if (packet.hmiAvailable && !string.IsNullOrEmpty(packet.hmiJpegBase64))
        {
            try
            {
                byte[] jpeg = Convert.FromBase64String(packet.hmiJpegBase64);
                if (jpeg.Length <= 1024 * 1024)
                {
                    if (record.hmiTexture == null)
                        record.hmiTexture = new Texture2D(2, 2, TextureFormat.RGB24, false);
                    record.hmiTexture.LoadImage(jpeg, false);
                }
            }
            catch (Exception ex)
            {
                packet.clientError = AppendError(packet.clientError, "Invalid HMI preview: " + ex.Message);
            }
        }

        EvaluateScenario(record, receivedUtc);
        try { database?.SaveStudent(packet, BuildScenarioStateJson(record)); }
        catch (Exception ex)
        {
            statusMessage = "SQLite write failed: " + ex.Message;
            Debug.LogError("[EducatorMonitoringHost] " + statusMessage, this);
        }

        if (record.scenarioCompletedUtc.HasValue)
            statusMessage = $"{packet.displayName} met all configured scenario checks.";
        else if (IsConfigured("hmi_errors_clear") && IsStepComplete(record, "hmi_errors_clear"))
            statusMessage = $"HMI error-clear condition confirmed for {packet.displayName}.";
    }

    private void ProcessSubmission(SubmittedProjectRecord submission)
    {
        if (!string.Equals(submission.sessionId, sessionId, StringComparison.Ordinal)) return;
        if (!students.TryGetValue(submission.studentId, out MonitoringStudentRecord record))
        {
            record = new MonitoringStudentRecord { lastSeenUtc = DateTime.UtcNow };
            students.Add(submission.studentId, record);
        }
        record.submittedFileName = submission.fileName;
        record.submittedFilePath = submission.filePath;
        record.submittedSha256 = submission.sha256;
        record.submittedFileLength = submission.fileLength;
        try
        {
            database?.SaveSubmission(submission);
            statusMessage = $"Received '{submission.fileName}' from {submission.displayName}.";
        }
        catch (Exception ex)
        {
            statusMessage = "Could not record TIA archive metadata: " + ex.Message;
            Debug.LogError("[EducatorMonitoringHost] " + statusMessage, this);
        }
    }

    private void EvaluateScenario(MonitoringStudentRecord record, DateTime nowUtc)
    {
        if (record.packet == null || conditions == null) return;
        int enabledCount = 0;
        int completeCount = 0;
        for (int i = 0; i < conditions.Count; i++)
        {
            MonitoringScenarioCondition condition = conditions[i];
            if (condition == null || !condition.enabled || string.IsNullOrWhiteSpace(condition.logicalTag)) continue;
            enabledCount++;

            MonitoringTagValue value = FindTag(record.packet, condition.logicalTag);
            bool matches = ValueMatches(condition, value);
            if (!matches)
            {
                record.conditionSinceUtc.Remove(condition.stepId);
                if (record.completedConditionIds.Remove(condition.stepId))
                {
                    record.stepEvidence.Add(new MonitoringStepEvidence
                    {
                        stepId = condition.stepId,
                        title = condition.title,
                        logicalTag = condition.logicalTag,
                        satisfied = false,
                        observedUtc = nowUtc.ToString("o", CultureInfo.InvariantCulture),
                        dwellSeconds = 0
                    });
                }
                record.scenarioCompletedUtc = null;
                continue;
            }

            if (!record.conditionSinceUtc.TryGetValue(condition.stepId, out DateTime since))
            {
                record.conditionSinceUtc[condition.stepId] = nowUtc;
                since = nowUtc;
            }

            if ((nowUtc - since).TotalSeconds >= Math.Max(0f, condition.dwellSeconds) &&
                record.completedConditionIds.Add(condition.stepId))
            {
                record.stepEvidence.Add(new MonitoringStepEvidence
                {
                    stepId = condition.stepId,
                    title = condition.title,
                    logicalTag = condition.logicalTag,
                    satisfied = true,
                    observedUtc = nowUtc.ToString("o", CultureInfo.InvariantCulture),
                    dwellSeconds = (nowUtc - since).TotalSeconds
                });
            }

            if (record.completedConditionIds.Contains(condition.stepId)) completeCount++;
        }

        if (enabledCount > 0 && completeCount == enabledCount && !record.scenarioCompletedUtc.HasValue)
        {
            record.scenarioCompletedUtc = nowUtc;
            if (!record.scenarioStartedUtc.HasValue) record.scenarioStartedUtc = record.lastSeenUtc;
        }

        record.completedSteps = new List<string>(record.completedConditionIds).ToArray();
    }

    private static bool ValueMatches(MonitoringScenarioCondition condition, MonitoringTagValue value)
    {
        if (value == null || value.type != condition.type) return false;
        switch (condition.type)
        {
            case MonitoringTagType.Bool: return value.boolValue == condition.expectedBool;
            case MonitoringTagType.Byte: return value.byteValue == (byte)Mathf.Clamp(Mathf.RoundToInt(condition.expectedFloat), 0, 255);
            case MonitoringTagType.Float: return Mathf.Abs(value.floatValue - condition.expectedFloat) <= Mathf.Max(0f, condition.floatTolerance);
            default: return false;
        }
    }

    private bool IsConfigured(string stepId)
    {
        if (conditions == null) return false;
        for (int i = 0; i < conditions.Count; i++)
            if (conditions[i] != null && conditions[i].enabled && conditions[i].stepId == stepId) return true;
        return false;
    }

    private static bool IsStepComplete(MonitoringStudentRecord record, string stepId) => record.completedConditionIds.Contains(stepId);

    private static MonitoringTagValue FindTag(StudentMonitoringPacket packet, string logicalName)
    {
        if (packet.tags == null) return null;
        for (int i = 0; i < packet.tags.Length; i++)
            if (packet.tags[i] != null && string.Equals(packet.tags[i].logicalName, logicalName, StringComparison.Ordinal))
                return packet.tags[i];
        return null;
    }

    private static string BuildScenarioStateJson(MonitoringStudentRecord record) => JsonUtility.ToJson(new ScenarioStateSnapshot
    {
        completedSteps = record.completedSteps,
        evidence = record.stepEvidence.ToArray(),
        startedUtc = record.scenarioStartedUtc.HasValue ? record.scenarioStartedUtc.Value.ToString("o") : string.Empty,
        completedUtc = record.scenarioCompletedUtc.HasValue ? record.scenarioCompletedUtc.Value.ToString("o") : string.Empty
    });

    [Serializable]
    private sealed class ScenarioStateSnapshot
    {
        public string[] completedSteps;
        public MonitoringStepEvidence[] evidence;
        public string startedUtc;
        public string completedUtc;
    }

    public bool ExportDeliverable(string studentId, out string outputPath, out string error)
    {
        outputPath = null; error = null;
        if (!students.TryGetValue(studentId, out MonitoringStudentRecord record) || record.packet == null)
        {
            error = "No student session data is available to export.";
            return false;
        }
        if (string.IsNullOrEmpty(record.submittedFilePath) || !File.Exists(record.submittedFilePath))
        {
            error = "This student has not submitted a TIA Portal archive.";
            return false;
        }

        try
        {
            string deliverables = Path.Combine(Application.persistentDataPath, "Deliverables");
            Directory.CreateDirectory(deliverables);
            string safeId = MonitoringWireProtocol.SafeStudentId(studentId);
            string timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            outputPath = Path.Combine(deliverables, safeId + "-" + timestamp + ".zip");

            var report = new StudentCompletionReport
            {
                sessionId = record.packet.sessionId,
                studentId = studentId,
                displayName = record.packet.displayName,
                scenarioId = record.packet.scenarioId,
                reportGeneratedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                scenarioStartedUtc = record.scenarioStartedUtc.HasValue ? record.scenarioStartedUtc.Value.ToString("o", CultureInfo.InvariantCulture) : string.Empty,
                scenarioCompletedUtc = record.scenarioCompletedUtc.HasValue ? record.scenarioCompletedUtc.Value.ToString("o", CultureInfo.InvariantCulture) : string.Empty,
                elapsedSeconds = record.scenarioStartedUtc.HasValue && record.scenarioCompletedUtc.HasValue
                    ? (record.scenarioCompletedUtc.Value - record.scenarioStartedUtc.Value).TotalSeconds : -1,
                completedSteps = record.completedSteps,
                stepEvidence = record.stepEvidence.ToArray(),
                latestTelemetryUtc = record.lastSeenUtc.ToString("o", CultureInfo.InvariantCulture),
                latestTelemetryFresh = (DateTime.UtcNow - record.lastSeenUtc).TotalSeconds <= 5,
                submittedProjectFile = record.submittedFileName,
                submittedProjectSha256 = record.submittedSha256,
                latestPlcConnected = record.packet.plcConnected,
                latestHmiAvailable = record.packet.hmiAvailable,
                latestClientError = record.packet.clientError,
                tags = record.packet.tags
            };

            using (var file = new FileStream(outputPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
            {
                WriteZipEntry(archive, "completion-report.json", JsonUtility.ToJson(report, true));
                WriteZipEntry(archive, "completion-report.md", BuildMarkdownReport(report));
                archive.CreateEntryFromFile(record.submittedFilePath, "TIA-Project/" + MonitoringWireProtocol.SafeFileName(record.submittedFileName), System.IO.Compression.CompressionLevel.NoCompression);
            }
            statusMessage = "Deliverable package created: " + outputPath;
            return true;
        }
        catch (Exception ex)
        {
            error = "Could not create deliverable package: " + ex.Message;
            outputPath = null;
            return false;
        }
    }

    [Serializable]
    private sealed class StudentCompletionReport
    {
        public string sessionId; public string studentId; public string displayName; public string scenarioId;
        public string reportGeneratedUtc; public string scenarioStartedUtc; public string scenarioCompletedUtc;
        public double elapsedSeconds; public string[] completedSteps; public MonitoringStepEvidence[] stepEvidence;
        public string latestTelemetryUtc; public bool latestTelemetryFresh; public string submittedProjectFile;
        public string submittedProjectSha256; public bool latestPlcConnected; public bool latestHmiAvailable;
        public string latestClientError; public MonitoringTagValue[] tags;
    }

    private static string BuildMarkdownReport(StudentCompletionReport report)
    {
        var text = new StringBuilder();
        text.AppendLine("# Student Scenario Completion").AppendLine();
        text.AppendLine("- Student: " + report.displayName + " (`" + report.studentId + "`)");
        text.AppendLine("- Scenario: " + report.scenarioId);
        text.AppendLine("- Session ID: " + report.sessionId);
        text.AppendLine("- Report generated (UTC): " + report.reportGeneratedUtc);
        text.AppendLine("- Scenario started (UTC): " + (string.IsNullOrEmpty(report.scenarioStartedUtc) ? "Not recorded" : report.scenarioStartedUtc));
        text.AppendLine("- Scenario completed (UTC): " + (string.IsNullOrEmpty(report.scenarioCompletedUtc) ? "Not completed" : report.scenarioCompletedUtc));
        text.AppendLine("- Elapsed seconds: " + (report.elapsedSeconds < 0 ? "Not verified" : report.elapsedSeconds.ToString("F1", CultureInfo.InvariantCulture)));
        text.AppendLine("- PLC connected at last report: " + report.latestPlcConnected);
        text.AppendLine("- HMI feed available at last report: " + report.latestHmiAvailable);
        text.AppendLine("- Latest telemetry (UTC): " + report.latestTelemetryUtc + (report.latestTelemetryFresh ? " (fresh)" : " (stale)"));
        text.AppendLine("- Submitted TIA archive: " + report.submittedProjectFile);
        text.AppendLine("- Archive SHA-256: " + report.submittedProjectSha256).AppendLine();
        text.AppendLine("## Scenario step evidence (host receipt times, UTC)");
        if (report.stepEvidence == null || report.stepEvidence.Length == 0)
            text.AppendLine("No configured step conditions were verified.");
        else
            for (int i = 0; i < report.stepEvidence.Length; i++)
            {
                MonitoringStepEvidence step = report.stepEvidence[i];
                text.AppendLine($"- {(step.satisfied ? "PASS" : "REVOKED")}: {step.title} — {step.logicalTag} at {step.observedUtc} (dwell {step.dwellSeconds.ToString("F1", CultureInfo.InvariantCulture)}s)");
            }
        text.AppendLine().AppendLine("## Latest PLC tag evidence");
        if (report.tags != null)
            foreach (MonitoringTagValue tag in report.tags)
            {
                if (tag == null) continue;
                string value = tag.type == MonitoringTagType.Bool ? tag.boolValue.ToString() :
                    tag.type == MonitoringTagType.Byte ? tag.byteValue.ToString(CultureInfo.InvariantCulture) :
                    tag.floatValue.ToString("G", CultureInfo.InvariantCulture);
                text.AppendLine($"- {tag.logicalName} ({tag.type}): {value}");
            }
        text.AppendLine().AppendLine("## Student-reported client error");
        text.AppendLine(string.IsNullOrEmpty(report.latestClientError) ? "None reported" : report.latestClientError).AppendLine();
        text.AppendLine("The educator host evaluates the configured tags; it does not inspect or execute the submitted PLC program.");
        return text.ToString();
    }

    private static void WriteZipEntry(ZipArchive archive, string name, string content)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name, System.IO.Compression.CompressionLevel.Optimal);
        using (Stream stream = entry.Open())
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            writer.Write(content);
    }

    private static string CreateSessionToken()
    {
        byte[] bytes = new byte[24];
        using (var random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
        var result = new StringBuilder(bytes.Length * 2);
        for (int i = 0; i < bytes.Length; i++) result.Append(bytes[i].ToString("x2"));
        return result.ToString();
    }

    private static string AppendError(string current, string next) => string.IsNullOrEmpty(current) ? next : current + "\n" + next;

    private void OnGUI()
    {
        if (!showDashboard || SessionRoleSelectionView.IsChoosingRole || DesktopSceneNavigation.IsSettingsOpen ||
            HomeDashboardView.IsDashboardOpen || HomeDashboardView.IsTagBrowserPanelOpen)
        {
            DesktopSceneNavigation.SetOverlaySource("EducatorConsole", false);
            return;
        }

        IndustrialUiTheme.EnsureInitialized();
        DesktopSceneNavigation.SetOverlaySource("EducatorConsole", true);
        GUI.depth = -22;

        float top = 66f;
        float bottomMargin = 66f;
        Rect area = new Rect(12f, top, Screen.width - 24f, Mathf.Max(280f, Screen.height - top - bottomMargin));
        GUI.Box(area, GUIContent.none, IndustrialUiTheme.Window);
        IndustrialUiTheme.DrawAccentStrip(area, IndustrialUiTheme.AccentEducator, 3f);

        GUILayout.BeginArea(new Rect(area.x + 18f, area.y + 14f, area.width - 36f, area.height - 26f));

        // Top Console Header
        bool isRunning = listener != null;
        GUILayout.BeginHorizontal();
        Rect dotSlot = GUILayoutUtility.GetRect(12f, 28f, GUILayout.Width(12f), GUILayout.Height(28f));
        IndustrialUiTheme.DrawStatusDot(new Rect(dotSlot.x, dotSlot.y + 9f, 10f, 10f),
            isRunning ? IndustrialUiTheme.AccentEducator : IndustrialUiTheme.TextMuted);
        GUILayout.Space(4f);
        GUILayout.Label("Educator Monitoring Console", IndustrialUiTheme.Title);
        GUILayout.Space(10f);
        Rect stateBadge = GUILayoutUtility.GetRect(108f, 22f, GUILayout.Width(108f), GUILayout.Height(22f));
        IndustrialUiTheme.DrawBadge(stateBadge, isRunning ? $"LIVE · {listenPort}" : "STOPPED",
            isRunning ? new Color(0.063f, 0.725f, 0.506f, 0.18f) : new Color(0.58f, 0.64f, 0.72f, 0.18f),
            isRunning ? IndustrialUiTheme.AccentEducator : IndustrialUiTheme.TextMuted);

        GUILayout.FlexibleSpace();

        if (GUILayout.Button(showDbPath ? "Hide DB Path" : "SQLite Path", IndustrialUiTheme.ButtonNoWrap, GUILayout.Height(30f)))
            showDbPath = !showDbPath;
        GUILayout.Space(6f);
        if (!isRunning)
        {
            if (GUILayout.Button("Start LAN Host", IndustrialUiTheme.SuccessButton, GUILayout.Width(134f), GUILayout.Height(30f)))
                if (!StartHost(out string error)) statusMessage = error;
        }
        else if (GUILayout.Button("Stop Host", IndustrialUiTheme.DangerButton, GUILayout.Width(110f), GUILayout.Height(30f)))
        {
            StopHost();
        }
        GUILayout.Space(6f);
        if (GUILayout.Button("Hide", IndustrialUiTheme.ButtonNoWrap, GUILayout.Width(64f), GUILayout.Height(30f)))
            SetDashboardVisible(false);
        GUILayout.EndHorizontal();

        // Session Token & ID Strip (never overflows right border)
        GUILayout.Space(6f);
        GUILayout.BeginHorizontal(IndustrialUiTheme.CardSubtle);
        string dispSession = string.IsNullOrEmpty(sessionId) ? "Not started" : IndustrialUiTheme.TruncateMiddle(sessionId, 8, 6);
        string dispToken = showTokenPlain ? sessionToken : IndustrialUiTheme.TruncateMiddle(sessionToken, 6, 4);
        GUILayout.Label($"<b>Session:</b> {dispSession}   ·   <b>TCP:</b> {listenPort}   ·   <b>Token:</b> {dispToken}", IndustrialUiTheme.Body);
        GUILayout.FlexibleSpace();
        if (!string.IsNullOrEmpty(copyFeedback) && Time.unscaledTime < copyFeedbackUntil)
            GUILayout.Label(copyFeedback, IndustrialUiTheme.Muted);
        if (GUILayout.Button(showTokenPlain ? "Mask" : "Reveal", IndustrialUiTheme.ButtonNoWrap, GUILayout.Width(64f), GUILayout.Height(24f)))
            showTokenPlain = !showTokenPlain;
        if (GUILayout.Button("Copy Token", IndustrialUiTheme.PrimaryButton, GUILayout.Width(94f), GUILayout.Height(24f)))
        {
            GUIUtility.systemCopyBuffer = sessionToken ?? string.Empty;
            copyFeedback = "Copied!";
            copyFeedbackUntil = Time.unscaledTime + 2.2f;
        }
        GUILayout.EndHorizontal();

        if (showDbPath)
        {
            GUILayout.Space(3f);
            GUILayout.Label("DB: " + Path.Combine(Application.persistentDataPath, "EducatorMonitoring", "educator-monitoring.db"), IndustrialUiTheme.Mono);
        }

        GUILayout.Space(4f);
        GUILayout.Label(statusMessage, IndustrialUiTheme.Muted);
        GUILayout.Space(6f);

        // Collapsible Scenario Checks
        int enabledCount = CountEnabledConditions();
        GUILayout.BeginVertical(IndustrialUiTheme.Card);
        GUILayout.BeginHorizontal();
        GUILayout.Label($"SCENARIO ACCEPTANCE CHECKS  ·  {enabledCount} ENABLED", IndustrialUiTheme.SectionLabel);
        GUILayout.FlexibleSpace();
        if (GUILayout.Button(showChecks ? "Collapse" : "Edit Checks", IndustrialUiTheme.ButtonNoWrap, GUILayout.Width(92f), GUILayout.Height(22f)))
            showChecks = !showChecks;
        GUILayout.EndHorizontal();

        if (showChecks)
        {
            GUILayout.Space(6f);
            for (int i = 0; i < conditions.Count; i++)
            {
                MonitoringScenarioCondition c = conditions[i];
                if (c == null) continue;
                GUILayout.BeginHorizontal();
                c.enabled = GUILayout.Toggle(c.enabled, string.Empty, GUILayout.Width(20f));
                GUILayout.Label(c.title, IndustrialUiTheme.Body, GUILayout.Width(175f));
                c.logicalTag = GUILayout.TextField(c.logicalTag, IndustrialUiTheme.Field, GUILayout.MinWidth(130f), GUILayout.MaxWidth(200f), GUILayout.Height(24f));
                if (c.type == MonitoringTagType.Bool)
                    c.expectedBool = GUILayout.Toggle(c.expectedBool, c.expectedBool ? "True" : "False", IndustrialUiTheme.ButtonNoWrap, GUILayout.Width(64f), GUILayout.Height(24f));
                else
                    GUILayout.Label("= " + c.expectedFloat.ToString("G", CultureInfo.InvariantCulture), IndustrialUiTheme.Muted, GUILayout.Width(80f));
                GUILayout.Label($"Dwell {c.dwellSeconds:F0}s", IndustrialUiTheme.Muted, GUILayout.Width(68f));
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }
            GUILayout.Label("Missing/unmapped tags never count as success. Verify addresses against each student's TIA tag table.", IndustrialUiTheme.MutedWrap);
        }
        GUILayout.EndVertical();

        GUILayout.Space(8f);

        // Two-Column Roster + Details
        float rosterW = Mathf.Clamp(area.width * 0.28f, 220f, 320f);
        GUILayout.BeginHorizontal(GUILayout.ExpandHeight(true));
        DrawRoster(rosterW);
        GUILayout.Space(10f);
        DrawStudentDetails(Mathf.Max(260f, area.width - rosterW - 56f));
        GUILayout.EndHorizontal();

        GUILayout.EndArea();
    }

    private int CountEnabledConditions()
    {
        int n = 0;
        for (int i = 0; i < conditions.Count; i++)
            if (conditions[i] != null && conditions[i].enabled) n++;
        return n;
    }

    private void DrawRoster(float width)
    {
        GUILayout.BeginVertical(IndustrialUiTheme.Card, GUILayout.Width(width), GUILayout.ExpandHeight(true));
        GUILayout.Label($"STUDENTS ({students.Count})", IndustrialUiTheme.SectionLabel);
        GUILayout.Space(6f);

        rosterScroll = GUILayout.BeginScrollView(rosterScroll, GUILayout.ExpandHeight(true));
        if (students.Count == 0)
        {
            GUILayout.Label("No students connected yet. Start the LAN host and share the token.", IndustrialUiTheme.MutedWrap);
        }
        else
        {
            foreach (KeyValuePair<string, MonitoringStudentRecord> entry in students)
            {
                MonitoringStudentRecord record = entry.Value;
                string name = record.packet != null ? record.packet.displayName : entry.Key;
                bool fresh = (DateTime.UtcNow - record.lastSeenUtc).TotalSeconds <= 5.0;
                bool plc = record.packet != null && record.packet.plcConnected;
                bool selected = string.Equals(selectedStudentId, entry.Key, StringComparison.OrdinalIgnoreCase);

                string badge = (fresh ? "LIVE" : "STALE") + (plc ? " · PLC" : "");
                if (GUILayout.Button($"{name}   [{badge}]", selected ? IndustrialUiTheme.PrimaryButton : IndustrialUiTheme.Button, GUILayout.Height(34f)))
                    selectedStudentId = entry.Key;
                GUILayout.Space(4f);
            }
        }
        GUILayout.EndScrollView();
        GUILayout.EndVertical();
    }

    private void DrawStudentDetails(float availWidth)
    {
        GUILayout.BeginVertical(IndustrialUiTheme.Card, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
        if (string.IsNullOrEmpty(selectedStudentId) || !students.TryGetValue(selectedStudentId, out MonitoringStudentRecord record))
        {
            GUILayout.Label("INSPECTION DETAILS", IndustrialUiTheme.SectionLabel);
            GUILayout.Space(12f);
            GUILayout.Label("Select a connected student on the left to inspect PLC status, read-only HMI feed, tag evidence, and submitted TIA archives.", IndustrialUiTheme.MutedWrap);
            GUILayout.EndVertical();
            return;
        }

        StudentMonitoringPacket packet = record.packet;
        detailScroll = GUILayout.BeginScrollView(detailScroll, GUILayout.ExpandHeight(true));

        GUILayout.BeginHorizontal();
        GUILayout.Label($"{packet.displayName}  ({selectedStudentId})", IndustrialUiTheme.Heading);
        GUILayout.FlexibleSpace();
        GUILayout.Label(FormatElapsed(record), IndustrialUiTheme.Muted);
        GUILayout.EndHorizontal();

        GUILayout.Space(6f);
        GUILayout.BeginHorizontal();
        DrawTinyStatus("PLC", packet.plcConnected);
        DrawTinyStatus("HELPER", packet.helperRunning);
        DrawTinyStatus("HMI FEED", packet.hmiAvailable);
        GUILayout.Label($"CPU: {packet.plcState}", IndustrialUiTheme.Muted);
        GUILayout.FlexibleSpace();
        GUILayout.EndHorizontal();

        GUILayout.Space(6f);
        GUILayout.Label($"<b>Verified checks:</b> {(record.completedSteps.Length == 0 ? "None" : string.Join(", ", record.completedSteps))}", IndustrialUiTheme.BodyWrap);
        GUILayout.Label($"<b>TIA archive:</b> {(string.IsNullOrEmpty(record.submittedFileName) ? "Not submitted" : record.submittedFileName)}", IndustrialUiTheme.MutedWrap);
        if (!string.IsNullOrEmpty(packet.clientError))
            GUILayout.Label("<b>Client error:</b> " + packet.clientError, IndustrialUiTheme.BodyWrap);

        if (record.hmiTexture != null)
        {
            GUILayout.Space(8f);
            float imgW = Mathf.Clamp(availWidth - 40f, 180f, 480f);
            float imgH = imgW * record.hmiTexture.height / Mathf.Max(1f, record.hmiTexture.width);
            GUILayout.Label(record.hmiTexture, GUILayout.Width(imgW), GUILayout.Height(imgH));
        }

        GUILayout.Space(8f);
        GUILayout.Label("LATEST MONITORED TAGS", IndustrialUiTheme.SectionLabel);
        GUILayout.Space(4f);
        if (packet.tags != null && packet.tags.Length > 0)
        {
            for (int i = 0; i < packet.tags.Length; i++)
            {
                MonitoringTagValue tag = packet.tags[i];
                if (tag == null) continue;
                string value = tag.type == MonitoringTagType.Bool ? tag.boolValue.ToString() :
                    tag.type == MonitoringTagType.Byte ? tag.byteValue.ToString(CultureInfo.InvariantCulture) :
                    tag.floatValue.ToString("G", CultureInfo.InvariantCulture);
                GUILayout.BeginHorizontal(IndustrialUiTheme.CardSubtle);
                GUILayout.Label(tag.logicalName, IndustrialUiTheme.Body);
                GUILayout.FlexibleSpace();
                GUILayout.Label($"{value}  ({tag.type})", IndustrialUiTheme.Mono);
                GUILayout.EndHorizontal();
                GUILayout.Space(2f);
            }
        }
        else
        {
            GUILayout.Label("No mapped output tags received.", IndustrialUiTheme.Muted);
        }

        if (!string.IsNullOrEmpty(record.submittedFilePath) && File.Exists(record.submittedFilePath))
        {
            GUILayout.Space(10f);
            if (GUILayout.Button("Export Completion Report + TIA Archive", IndustrialUiTheme.SuccessButton, GUILayout.Height(34f)))
            {
                if (ExportDeliverable(selectedStudentId, out string path, out string error))
                    statusMessage = "Deliverable saved to " + path;
                else
                    statusMessage = error;
            }
        }

        GUILayout.EndScrollView();
        GUILayout.EndVertical();
    }

    private static void DrawTinyStatus(string label, bool ok)
    {
        Rect r = GUILayoutUtility.GetRect(82f, 20f, GUILayout.Width(82f), GUILayout.Height(20f));
        IndustrialUiTheme.DrawBadge(r, label,
            ok ? new Color(0.063f, 0.725f, 0.506f, 0.18f) : new Color(0.937f, 0.267f, 0.267f, 0.18f),
            ok ? IndustrialUiTheme.AccentEducator : IndustrialUiTheme.StatusError);
        GUILayout.Space(4f);
    }

    private static string FormatElapsed(MonitoringStudentRecord record)
    {
        if (!record.scenarioStartedUtc.HasValue) return "Not started";
        DateTime end = record.scenarioCompletedUtc ?? record.lastSeenUtc;
        return $"{(end - record.scenarioStartedUtc.Value).TotalSeconds:F0}s" + (record.scenarioCompletedUtc.HasValue ? " (complete)" : " (active)");
    }

    private void OnDestroy()
    {
        DesktopSceneNavigation.SetOverlaySource("EducatorConsole", false);
        StopHost();
        foreach (MonitoringStudentRecord record in students.Values)
            if (record.hmiTexture != null) Destroy(record.hmiTexture);
    }
}