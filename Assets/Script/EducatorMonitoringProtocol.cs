using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

[Serializable]
public sealed class MonitoringTagDefinition
{
    public string logicalName = string.Empty;
    public MonitoringTagType type;
    public int byteOffset;
    [Range(0, 7)] public int bitIndex;
    public bool enabled;
}

public enum MonitoringTagType
{
    Bool,
    Byte,
    Float
}

[Serializable]
public sealed class MonitoringTagValue
{
    public string logicalName;
    public MonitoringTagType type;
    public bool boolValue;
    public byte byteValue;
    public float floatValue;
}

[Serializable]
public sealed class StudentMonitoringPacket
{
    public string sessionId;
    public string studentId;
    public string displayName;
    public string scenarioId;
    public string observedUtc;
    public bool plcConnected;
    public bool helperRunning;
    public byte plcState;
    public bool hmiAvailable;
    public string clientError;
    public MonitoringTagValue[] tags;
    public string hmiJpegBase64;
}

[Serializable]
public sealed class MonitoringFrame
{
    public string messageType;
    public string sessionToken;
    public StudentMonitoringPacket telemetry;
}

[Serializable]
public sealed class DeliverableFrame
{
    public string messageType;
    public string sessionToken;
    public string studentId;
    public string displayName;
    public string fileName;
    public long fileLength;
}

[Serializable]
public sealed class MonitoringScenarioCondition
{
    public string stepId = string.Empty;
    public string title = string.Empty;
    public string logicalTag = string.Empty;
    public MonitoringTagType type;
    public bool expectedBool;
    public float expectedFloat;
    public float floatTolerance = 0.01f;
    public float dwellSeconds = 1f;
    public bool enabled;
}

[Serializable]
public sealed class MonitoringStepEvidence
{
    public string stepId;
    public string title;
    public string logicalTag;
    public bool satisfied;
    public string observedUtc;
    public double dwellSeconds;
}

public sealed class MonitoringStudentRecord
{
    public StudentMonitoringPacket packet;
    public DateTime lastSeenUtc;
    public string[] completedSteps = Array.Empty<string>();
    public List<MonitoringStepEvidence> stepEvidence = new List<MonitoringStepEvidence>();
    public DateTime? scenarioStartedUtc;
    public DateTime? scenarioCompletedUtc;
    public string submittedFileName = string.Empty;
    public string submittedFilePath = string.Empty;
    public string submittedSha256 = string.Empty;
    public long submittedFileLength;
    public Texture2D hmiTexture;
    internal readonly Dictionary<string, DateTime> conditionSinceUtc = new Dictionary<string, DateTime>(StringComparer.Ordinal);
    internal readonly HashSet<string> completedConditionIds = new HashSet<string>(StringComparer.Ordinal);
}

internal static class MonitoringWireProtocol
{
    public const int MaximumFrameBytes = 2 * 1024 * 1024;
    public const long MaximumDeliverableBytes = 2L * 1024 * 1024 * 1024;

    public static bool TryReadFrame(NetworkStream stream, out byte[] payload)
    {
        payload = null;
        byte[] header = new byte[4];
        if (!ReadExact(stream, header, 0, header.Length))
            return false;

        int length = IPAddress.NetworkToHostOrder(BitConverter.ToInt32(header, 0));
        if (length <= 0 || length > MaximumFrameBytes)
            throw new InvalidDataException("Monitoring frame length is invalid or exceeds the configured limit.");

        payload = new byte[length];
        return ReadExact(stream, payload, 0, length);
    }

    public static void WriteFrame(NetworkStream stream, byte[] payload)
    {
        if (payload == null || payload.Length == 0 || payload.Length > MaximumFrameBytes)
            throw new InvalidDataException("Monitoring frame is empty or exceeds the configured limit.");

        byte[] header = BitConverter.GetBytes(IPAddress.HostToNetworkOrder(payload.Length));
        stream.Write(header, 0, header.Length);
        stream.Write(payload, 0, payload.Length);
        stream.Flush();
    }

    public static bool ReadExact(Stream stream, byte[] buffer, int offset, int count)
    {
        int readTotal = 0;
        while (readTotal < count)
        {
            int read = stream.Read(buffer, offset + readTotal, count - readTotal);
            if (read == 0)
                return false;
            readTotal += read;
        }
        return true;
    }

    public static string SafeFileName(string fileName)
    {
        string name = Path.GetFileName(fileName ?? string.Empty);
        foreach (char invalid in Path.GetInvalidFileNameChars())
            name = name.Replace(invalid, '_');
        if (string.IsNullOrWhiteSpace(name) || name == "." || name == "..")
            throw new InvalidDataException("The submitted file name is invalid.");
        return name;
    }

    public static string SafeStudentId(string studentId)
    {
        string value = (studentId ?? string.Empty).Trim();
        if (value.Length < 1 || value.Length > 64)
            throw new InvalidDataException("Student ID must contain between 1 and 64 characters.");
        foreach (char c in value)
        {
            if (!(char.IsLetterOrDigit(c) || c == '-' || c == '_'))
                throw new InvalidDataException("Student ID may contain only letters, digits, hyphens, and underscores.");
        }
        return value;
    }

    public static string ComputeSha256(string path)
    {
        using (var stream = File.OpenRead(path))
        using (var sha = SHA256.Create())
        {
            byte[] hash = sha.ComputeHash(stream);
            var result = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
                result.Append(hash[i].ToString("x2"));
            return result.ToString();
        }
    }
}

internal sealed class EducatorMonitoringListener : IDisposable
{
    private readonly TcpListener listener;
    private readonly string sessionToken;
    private readonly string sessionId;
    private readonly string submissionRoot;
    private readonly Action<StudentMonitoringPacket> onTelemetry;
    private readonly Action<SubmittedProjectRecord> onSubmission;
    private readonly Action<string> onProtocolError;
    private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
    private readonly SemaphoreSlim connectionLimit = new SemaphoreSlim(12, 12);
    private Task acceptTask;

    public int Port { get; }

    public EducatorMonitoringListener(int port, string token, string activeSessionId, string submissionDirectory,
        Action<StudentMonitoringPacket> telemetryCallback, Action<SubmittedProjectRecord> submissionCallback,
        Action<string> protocolErrorCallback)
    {
        Port = port;
        sessionToken = token;
        sessionId = activeSessionId;
        submissionRoot = submissionDirectory;
        onTelemetry = telemetryCallback;
        onSubmission = submissionCallback;
        onProtocolError = protocolErrorCallback;
        listener = new TcpListener(IPAddress.Any, port);
    }

    public void Start()
    {
        listener.Start(32);
        acceptTask = Task.Run((Action)AcceptLoop);
    }

    private void AcceptLoop()
    {
        while (!cancellation.IsCancellationRequested)
        {
            TcpClient client = null;
            try
            {
                client = listener.AcceptTcpClient();
                client.ReceiveTimeout = 15000;
                client.SendTimeout = 15000;
                if (!connectionLimit.Wait(0))
                {
                    client.Close();
                    continue;
                }

                TcpClient accepted = client;
                Task.Run(() =>
                {
                    try
                    {
                        HandleClient(accepted);
                    }
                    catch (Exception ex)
                    {
                        onProtocolError?.Invoke(ex.Message);
                    }
                    finally
                    {
                        accepted.Close();
                        connectionLimit.Release();
                    }
                });
            }
            catch (SocketException)
            {
                client?.Close();
                if (!cancellation.IsCancellationRequested)
                    Thread.Sleep(100);
            }
            catch (ObjectDisposedException)
            {
                client?.Close();
                break;
            }
            catch (Exception ex)
            {
                client?.Close();
                Debug.LogWarning($"[EducatorMonitoringListener] Accept failed: {ex.Message}");
            }
        }
    }

    private void HandleClient(TcpClient client)
    {
        using (NetworkStream stream = client.GetStream())
        {
            if (!MonitoringWireProtocol.TryReadFrame(stream, out byte[] payload))
                return;

            string json = Encoding.UTF8.GetString(payload);
            MonitoringFrame frame = JsonUtility.FromJson<MonitoringFrame>(json);
            if (frame == null || !TokensMatch(frame.sessionToken, sessionToken))
                throw new InvalidDataException("Session authentication failed.");

            if (frame.messageType == "telemetry")
            {
                ValidateTelemetry(frame.telemetry);
                frame.telemetry.sessionId = sessionId;
                onTelemetry(frame.telemetry);
                MonitoringWireProtocol.WriteFrame(stream, Encoding.UTF8.GetBytes("OK"));
                return;
            }

            if (frame.messageType != "deliverable")
                throw new InvalidDataException("Unsupported monitoring message type.");

            DeliverableFrame upload = JsonUtility.FromJson<DeliverableFrame>(json);
            ValidateDeliverable(upload);
            ReceiveDeliverable(stream, upload);
        }
    }

    private void ReceiveDeliverable(NetworkStream stream, DeliverableFrame upload)
    {
        string studentId = MonitoringWireProtocol.SafeStudentId(upload.studentId);
        string fileName = MonitoringWireProtocol.SafeFileName(upload.fileName);
        string extension = Path.GetExtension(fileName);
        if (!extension.StartsWith(".zap", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Submit a TIA Portal archived project (.zapXX) or ZIP archive.");

        string studentDirectory = Path.Combine(submissionRoot, studentId);
        Directory.CreateDirectory(studentDirectory);
        string destination = Path.Combine(studentDirectory, fileName);
        if (File.Exists(destination))
        {
            string name = Path.GetFileNameWithoutExtension(fileName);
            string extensionForCollision = Path.GetExtension(fileName);
            destination = Path.Combine(studentDirectory, name + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + extensionForCollision);
        }
        string temporary = destination + ".uploading";

        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] buffer = new byte[64 * 1024];
                long remaining = upload.fileLength;
                while (remaining > 0)
                {
                    int wanted = (int)Math.Min(buffer.Length, remaining);
                    int read = stream.Read(buffer, 0, wanted);
                    if (read == 0)
                        throw new EndOfStreamException("The TIA archive upload ended before the declared file size.");
                    output.Write(buffer, 0, read);
                    remaining -= read;
                }
                output.Flush();
            }
        }
        catch
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
            throw;
        }

        if (File.Exists(destination))
            throw new IOException("A TIA archive with the same destination name already exists; choose a different file name.");
        File.Move(temporary, destination);

        var record = new SubmittedProjectRecord
        {
            sessionId = sessionId,
            studentId = studentId,
            displayName = upload.displayName ?? string.Empty,
            fileName = fileName,
            filePath = destination,
            fileLength = upload.fileLength,
            sha256 = MonitoringWireProtocol.ComputeSha256(destination),
            submittedUtc = DateTime.UtcNow.ToString("o")
        };
        onSubmission(record);
        MonitoringWireProtocol.WriteFrame(stream, Encoding.UTF8.GetBytes("OK|" + record.sha256));
    }

    private static void ValidateTelemetry(StudentMonitoringPacket packet)
    {
        if (packet == null)
            throw new InvalidDataException("Telemetry packet is missing.");
        packet.studentId = MonitoringWireProtocol.SafeStudentId(packet.studentId);
        if (string.IsNullOrWhiteSpace(packet.displayName) || packet.displayName.Length > 100)
            throw new InvalidDataException("Student display name is missing or too long.");
        if (packet.tags == null || packet.tags.Length > 256)
            throw new InvalidDataException("Telemetry tag count exceeds the configured limit.");
        if (packet.clientError != null && packet.clientError.Length > 2000)
            packet.clientError = packet.clientError.Substring(0, 2000);
        if (!string.IsNullOrEmpty(packet.hmiJpegBase64) && packet.hmiJpegBase64.Length > 1500000)
            throw new InvalidDataException("HMI preview exceeds the configured size limit.");
    }

    private static void ValidateDeliverable(DeliverableFrame upload)
    {
        if (upload == null || upload.fileLength <= 0 || upload.fileLength > MonitoringWireProtocol.MaximumDeliverableBytes)
            throw new InvalidDataException("TIA archive size is invalid or exceeds the 2 GB limit.");
        MonitoringWireProtocol.SafeStudentId(upload.studentId);
        if (string.IsNullOrWhiteSpace(upload.displayName) || upload.displayName.Length > 100)
            throw new InvalidDataException("Student display name is missing or too long.");
    }

    private static bool TokensMatch(string supplied, string expected)
    {
        if (string.IsNullOrEmpty(supplied) || supplied.Length != expected.Length)
            return false;
        int difference = 0;
        for (int i = 0; i < supplied.Length; i++)
            difference |= supplied[i] ^ expected[i];
        return difference == 0;
    }

    public void Dispose()
    {
        cancellation.Cancel();
        listener.Stop();
        if (acceptTask != null)
        {
            try { acceptTask.Wait(1000); }
            catch (AggregateException) { }
        }
        cancellation.Dispose();
    }
}

[Serializable]
public sealed class SubmittedProjectRecord
{
    public string sessionId;
    public string studentId;
    public string displayName;
    public string fileName;
    public string filePath;
    public string sha256;
    public string submittedUtc;
    public long fileLength;
}

internal sealed class EducatorMonitoringDatabase : IDisposable
{
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
    private const string SqliteLibrary = "winsqlite3.dll";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SqliteCallback(IntPtr context, int columnCount, IntPtr values, IntPtr names);

    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open(byte[] fileNameUtf8, out IntPtr database);

    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(IntPtr database);

    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(IntPtr database, byte[] sqlUtf8, SqliteCallback callback, IntPtr context, out IntPtr errorMessage);

    [DllImport(SqliteLibrary, CallingConvention = CallingConvention.Cdecl)]
    private static extern void sqlite3_free(IntPtr memory);

    private IntPtr database;
    private readonly object sync = new object();
#endif

    public EducatorMonitoringDatabase(string path)
    {
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        int result = sqlite3_open(Utf8Z(path), out database);
        if (result != 0 || database == IntPtr.Zero)
            throw new InvalidOperationException($"Could not open educator SQLite database (SQLite error {result}).");

        Execute("PRAGMA journal_mode=WAL;");
        Execute("PRAGMA synchronous=NORMAL;");
        Execute("CREATE TABLE IF NOT EXISTS students (session_id TEXT NOT NULL, student_id TEXT NOT NULL, updated_utc TEXT NOT NULL, payload_json TEXT NOT NULL, PRIMARY KEY(session_id, student_id));");
        Execute("CREATE TABLE IF NOT EXISTS tag_catalog (session_id TEXT NOT NULL, student_id TEXT NOT NULL, logical_name TEXT NOT NULL, value_type TEXT NOT NULL, PRIMARY KEY(session_id, student_id, logical_name));");
        Execute("CREATE TABLE IF NOT EXISTS latest_tags (session_id TEXT NOT NULL, student_id TEXT NOT NULL, logical_name TEXT NOT NULL, observed_utc TEXT NOT NULL, value_json TEXT NOT NULL, PRIMARY KEY(session_id, student_id, logical_name));");
        Execute("CREATE TABLE IF NOT EXISTS scenario_results (session_id TEXT NOT NULL, student_id TEXT NOT NULL, step_id TEXT NOT NULL, completed_utc TEXT NOT NULL, evidence_json TEXT NOT NULL, PRIMARY KEY(session_id, student_id, step_id));");
        Execute("CREATE TABLE IF NOT EXISTS submissions (session_id TEXT NOT NULL, student_id TEXT NOT NULL, file_name TEXT NOT NULL, submitted_utc TEXT NOT NULL, file_length INTEGER NOT NULL, sha256 TEXT NOT NULL, file_path TEXT NOT NULL, PRIMARY KEY(session_id, student_id, file_name));");
#else
        throw new PlatformNotSupportedException("The educator SQLite store currently requires Windows 10 or later (winsqlite3.dll).");
#endif
    }

    public void SaveStudent(StudentMonitoringPacket packet, string scenarioStateJson)
    {
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        lock (sync)
        {
            var persistedPacket = new StudentMonitoringPacket
            {
                sessionId = packet.sessionId,
                studentId = packet.studentId,
                displayName = packet.displayName,
                scenarioId = packet.scenarioId,
                observedUtc = packet.observedUtc,
                plcConnected = packet.plcConnected,
                helperRunning = packet.helperRunning,
                plcState = packet.plcState,
                hmiAvailable = packet.hmiAvailable,
                clientError = packet.clientError,
                tags = packet.tags,
                hmiJpegBase64 = string.Empty
            };
            string payload = JsonUtility.ToJson(persistedPacket);
            Execute("INSERT OR REPLACE INTO students(session_id,student_id,updated_utc,payload_json) VALUES(" +
                Text(packet.sessionId) + "," + Text(packet.studentId) + "," + Text(packet.observedUtc) + "," + Text(payload) + ");");
            if (packet.tags != null)
            {
                for (int i = 0; i < packet.tags.Length; i++)
                {
                    MonitoringTagValue tag = packet.tags[i];
                    if (tag == null || string.IsNullOrWhiteSpace(tag.logicalName)) continue;
                    Execute("INSERT OR REPLACE INTO tag_catalog(session_id,student_id,logical_name,value_type) VALUES(" +
                        Text(packet.sessionId) + "," + Text(packet.studentId) + "," + Text(tag.logicalName) + "," + Text(tag.type.ToString()) + ");");
                    Execute("INSERT OR REPLACE INTO latest_tags(session_id,student_id,logical_name,observed_utc,value_json) VALUES(" +
                        Text(packet.sessionId) + "," + Text(packet.studentId) + "," + Text(tag.logicalName) + "," + Text(packet.observedUtc) + "," + Text(JsonUtility.ToJson(tag)) + ");");
                }
            }
            if (!string.IsNullOrEmpty(scenarioStateJson))
                Execute("INSERT OR REPLACE INTO scenario_results(session_id,student_id,step_id,completed_utc,evidence_json) VALUES(" +
                    Text(packet.sessionId) + "," + Text(packet.studentId) + "," + Text("scenario_progress") + "," + Text(packet.observedUtc) + "," + Text(scenarioStateJson) + ");");
        }
#endif
    }

    public void SaveSubmission(SubmittedProjectRecord record)
    {
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        lock (sync)
        {
            Execute("INSERT OR REPLACE INTO submissions(session_id,student_id,file_name,submitted_utc,file_length,sha256,file_path) VALUES(" +
                Text(record.sessionId) + "," + Text(record.studentId) + "," + Text(record.fileName) + "," + Text(record.submittedUtc) + "," +
                record.fileLength.ToString(System.Globalization.CultureInfo.InvariantCulture) + "," + Text(record.sha256) + "," + Text(record.filePath) + ");");
        }
#endif
    }

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
    private void Execute(string sql)
    {
        IntPtr error;
        int result = sqlite3_exec(database, Utf8Z(sql), null, IntPtr.Zero, out error);
        if (result == 0)
            return;

        string detail = error != IntPtr.Zero ? PtrToUtf8(error) : "unknown SQLite error";
        if (error != IntPtr.Zero)
            sqlite3_free(error);
        throw new InvalidOperationException($"SQLite operation failed ({result}): {detail}");
    }

    private static string Text(string value)
    {
        if (value == null) value = string.Empty;
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        var hex = new StringBuilder(bytes.Length * 2);
        for (int i = 0; i < bytes.Length; i++)
            hex.Append(bytes[i].ToString("X2"));
        return "CAST(X'" + hex + "' AS TEXT)";
    }

    private static byte[] Utf8Z(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value + "\0");
        return bytes;
    }

    private static string PtrToUtf8(IntPtr pointer)
    {
        if (pointer == IntPtr.Zero) return string.Empty;
        int length = 0;
        while (Marshal.ReadByte(pointer, length) != 0) length++;
        byte[] bytes = new byte[length];
        Marshal.Copy(pointer, bytes, 0, length);
        return Encoding.UTF8.GetString(bytes);
    }
#endif

    public void Dispose()
    {
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        lock (sync)
        {
            if (database != IntPtr.Zero)
            {
                sqlite3_close(database);
                database = IntPtr.Zero;
            }
        }
#endif
    }
}
