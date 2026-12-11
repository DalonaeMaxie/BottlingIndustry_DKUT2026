using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;
using Debug = UnityEngine.Debug;

public class UnityPLCConnectBridge : MonoBehaviour
{
    private const int HEADER_SIZE = 128;

    // PLCSimUnity Header Offsets
    private const int OFFSET_STATUS_BYTE = 0;         // Byte: PLCSIM connection status (Read-Only)
    private const int OFFSET_PLC_STATE = 1;           // Byte: PLC operating state (Read-Only)
    private const int OFFSET_HEARTBEAT = 2;           // Byte: PLCSimUnity rolling heartbeat (Read-Only)
    private const int OFFSET_UNITY_TICK = 100;        // Int32: Unity Environment.TickCount heartbeat (Read by DashboardForm)

    // Process Image I/O Buffers
    private const int OFFSET_INPUTS = 128;            // Unity -> PLCSIM (%I)
    private const int OFFSET_OUTPUTS = 192;           // PLCSIM -> Unity (%Q)

    [Serializable]
    public class TagMapping
    {
        public string tagName;
        public bool isOutput;
        public int byteOffset;
        [Range(0, 7)] public int bitIndex;
        public bool currentValue;
    }

    [Header("PLC Connection Settings")]
    public string instanceName = "Project2";
    public string shmName = "PLCSimUnity_SharedMemory";
    public string customExePath = "";
    public int inputByteCount = 64;
    public int outputByteCount = 64;
    public float serviceStartDelay = 0.5f;
    public bool autoConnectPlcInstance = true;

    [Header("Status Diagnostics")]
    public bool serviceExeFound;
    public bool serviceAlive;
    public byte statusByte;
    public byte plcOperatingState;
    public byte serviceHeartbeat;
    public byte outputByte0_Q0;
    public bool isConnected;
    public bool simulationStarted;

    [Header("Tag Mapping Configuration")]
    public List<TagMapping> tagMappings = new List<TagMapping>();

    public bool IsConnected => isConnected && serviceAlive;
    public bool SharedMemoryConnected => _accessor != null;
    public bool OwnsServiceProcess
    {
        get
        {
            try
            {
                return _ownedServiceProcess != null && !_ownedServiceProcess.HasExited;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
    }
    public byte[] InputBuffer => _inputBuffer;
    public byte[] OutputBuffer => _outputBuffer;

    private MemoryMappedFile _mmf;
    private MemoryMappedViewAccessor _accessor;
    private byte[] _headerBuffer = new byte[HEADER_SIZE];
    private byte[] _inputBuffer;
    private byte[] _outputBuffer;

    private string _resolvedExePath;
    private Process _ownedServiceProcess;
    private byte _lastServiceHeartbeat;
    private byte _lastLoggedQ0;
    private float _lastHeartbeatTime;
    private float _nextReconnectAttemptTime;
    private float _nextAutoConnectAttemptTime;
    private float _nextWindowHideTime;
    private float _instanceSelectionDeadline;
    private bool _pendingInstanceSelection;
    private bool _loggedPrivilegeError;
    private bool _loggedConnectionSuccess;
    private bool _loggedPlcRunAttached;
    private bool _loggedExecutableNotFound;
    private bool _loggedInstanceApiError;
    private Assembly _siemensRuntimeAssembly;
    private bool _siemensRuntimeAssemblyLoadAttempted;
    private string[] _cachedInstanceNames = Array.Empty<string>();
    private float _nextInstanceRefreshTime;
    private const float InstanceRefreshInterval = 2f;

    private void Awake()
    {
        EnsureBuffers();
        ResolveExecutablePath();
    }

    private void OnEnable()
    {
        EnsureBuffers();
        ResolveExecutablePath();

        if (!IsServiceProcessRunning() && serviceExeFound)
        {
            TryLaunchCouplerService();
            _nextReconnectAttemptTime = Time.unscaledTime + Mathf.Max(0.1f, serviceStartDelay);
        }
        else
        {
            TryOpenSharedMemory();
        }
    }

    private void Update()
    {
        SyncSharedMemory();

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        if (OwnsServiceProcess && Time.unscaledTime >= _nextWindowHideTime)
        {
            _nextWindowHideTime = Time.unscaledTime + 0.05f;
            HideOwnedServiceWindows();
        }

        if (_pendingInstanceSelection)
        {
            if (Time.unscaledTime >= _instanceSelectionDeadline)
            {
                _pendingInstanceSelection = false;
                Debug.LogWarning($"[UnityPLCConnectBridge] Could not apply instance '{instanceName}' in PLCSimUnity before the connection request timed out.");
            }
            else if (Time.unscaledTime >= _nextAutoConnectAttemptTime)
            {
                TryTriggerCouplerAutoConnect(forceImmediate: false);
            }
        }
#endif
    }

    private void OnDisable()
    {
        DisconnectAndCleanup();
    }

    private void OnDestroy()
    {
        DisconnectAndCleanup();
    }

    private void OnApplicationQuit()
    {
        DisconnectAndCleanup();
        StopOwnedServiceProcess();
    }

    public void BeginSimulation()
    {
        simulationStarted = true;
        EnsureBuffers();

        if (_accessor == null)
        {
            ResolveExecutablePath();
            if (!IsServiceProcessRunning() && serviceExeFound)
                TryLaunchCouplerService();
            else
                TryOpenSharedMemory();
        }

        if (!isConnected && autoConnectPlcInstance)
            TryTriggerCouplerAutoConnect(forceImmediate: true);

        Debug.Log("[UnityPLCConnectBridge] Simulation started.");
    }

    private void EnsureBuffers()
    {
        int inSize = Mathf.Max(1, inputByteCount);
        int outSize = Mathf.Max(1, outputByteCount);

        if (_inputBuffer == null || _inputBuffer.Length != inSize)
            _inputBuffer = new byte[inSize];

        if (_outputBuffer == null || _outputBuffer.Length != outSize)
            _outputBuffer = new byte[outSize];
    }

    private void ResolveExecutablePath()
    {
        _resolvedExePath = string.Empty;
        serviceExeFound = false;

        try
        {
            string projectRoot = Directory.GetParent(Application.dataPath)?.FullName;
            var candidates = new List<string>();
            string configuredPath = customExePath == null ? string.Empty : customExePath.Trim().Trim('"').Trim();

            if (!string.IsNullOrEmpty(configuredPath))
                candidates.Add(Path.IsPathRooted(configuredPath)
                    ? configuredPath
                    : Path.Combine(projectRoot ?? Application.dataPath, configuredPath));

            if (!string.IsNullOrEmpty(projectRoot))
            {
                candidates.Add(Path.Combine(projectRoot, "PLCSimUnity", "PLCSimUnity.exe"));
                candidates.Add(Path.Combine(projectRoot, "UnityPLCConnect", "PLCSimUnity.exe"));
                candidates.Add(Path.Combine(projectRoot, "PLCSimUnity.exe"));
            }

            foreach (string candidate in candidates)
            {
                string path = candidate;
                if (Directory.Exists(path))
                    path = Path.Combine(path, "PLCSimUnity.exe");
                else if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    path += ".exe";

                if (!File.Exists(path))
                    continue;

                _resolvedExePath = Path.GetFullPath(path);
                serviceExeFound = true;
                _loggedExecutableNotFound = false;
                return;
            }

            if (!_loggedExecutableNotFound)
            {
                Debug.LogWarning(
                    "[UnityPLCConnectBridge] PLCSimUnity.exe was not found. Set Custom Exe Path or place it " +
                    "in the project-root PLCSimUnity or UnityPLCConnect folder.");
                _loggedExecutableNotFound = true;
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[UnityPLCConnectBridge] Could not resolve PLCSimUnity.exe: {ex.Message}");
        }
    }

    private bool IsServiceProcessRunning()
    {
        Process[] processes = null;
        try
        {
            processes = Process.GetProcessesByName("PLCSimUnity");
            return processes.Length > 0;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[UnityPLCConnectBridge] Could not check whether PLCSimUnity is running: {ex.Message}");
            return false;
        }
        finally
        {
            if (processes != null)
            {
                foreach (Process process in processes)
                    process.Dispose();
            }
        }
    }

    private void TryLaunchCouplerService()
    {
        if (!serviceExeFound || string.IsNullOrEmpty(_resolvedExePath) || IsServiceProcessRunning())
            return;

        try
        {
            string args = string.IsNullOrWhiteSpace(instanceName)
                ? "--auto-connect"
                : $"--instance \"{instanceName.Trim()}\" --auto-connect";

            var startInfo = new ProcessStartInfo
            {
                FileName = _resolvedExePath,
                Arguments = args,
                WorkingDirectory = Path.GetDirectoryName(_resolvedExePath) ?? string.Empty,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            _ownedServiceProcess = Process.Start(startInfo);
            if (_ownedServiceProcess == null)
                throw new InvalidOperationException("Windows did not return a process handle for PLCSimUnity.exe.");

            _nextAutoConnectAttemptTime = Time.unscaledTime + 1.5f;
            _nextWindowHideTime = Time.unscaledTime;
            Debug.Log($"[UnityPLCConnectBridge] Started background PLC helper for instance '{instanceName}'.");
        }
        catch (Exception ex)
        {
            Debug.LogError($"[UnityPLCConnectBridge] Could not start background PLCSimUnity.exe at '{_resolvedExePath}': {ex.Message}");
        }
    }

    public bool TryRestartServiceForInstance(string requestedInstance, out string error)
    {
        error = null;
        string nextInstance = requestedInstance == null ? string.Empty : requestedInstance.Trim();
        if (string.IsNullOrWhiteSpace(nextInstance))
        {
            error = "Enter a PLC instance name before reconnecting.";
            return false;
        }

        if (!OwnsServiceProcess && IsServiceProcessRunning())
        {
            string[] availableInstances = GetAvailableInstanceNames();
            bool instanceAvailable = Array.Exists(availableInstances, name =>
                string.Equals(name, nextInstance, StringComparison.OrdinalIgnoreCase));
            if (!instanceAvailable)
            {
                error = "That instance is not available in the running PLCSimUnity instance list. Refresh the list and choose a detected instance.";
                return false;
            }

            instanceName = nextInstance;
            _pendingInstanceSelection = true;
            _instanceSelectionDeadline = Time.unscaledTime + 10f;
            TryTriggerCouplerAutoConnect(forceImmediate: true);
            return true;
        }

        ResolveExecutablePath();
        if (!serviceExeFound)
        {
            error = "PLCSimUnity.exe was not found beside the app.";
            return false;
        }

        DisconnectAndCleanup();
        if (!StopOwnedServiceProcess(out error))
            return false;

        instanceName = nextInstance;
        _pendingInstanceSelection = true;
        _instanceSelectionDeadline = Time.unscaledTime + 10f;
        _nextReconnectAttemptTime = Time.unscaledTime + Mathf.Max(0.1f, serviceStartDelay);
        TryLaunchCouplerService();
        if (!OwnsServiceProcess)
        {
            error = "PLCSimUnity could not be restarted for the selected instance. Check Windows permissions and the app log.";
            return false;
        }

        return true;
    }

    private bool StopOwnedServiceProcess(out string error)
    {
        error = null;
        if (_ownedServiceProcess == null)
            return true;

        try
        {
            if (!_ownedServiceProcess.HasExited)
            {
                _ownedServiceProcess.Kill();
                if (!_ownedServiceProcess.WaitForExit(5000))
                {
                    error = "PLCSimUnity did not exit within five seconds.";
                    return false;
                }
            }

            _ownedServiceProcess.Dispose();
            _ownedServiceProcess = null;
            return true;
        }
        catch (Exception ex)
        {
            error = $"Could not stop the PLCSimUnity process started by this app: {ex.Message}";
            Debug.LogError($"[UnityPLCConnectBridge] {error}");
            return false;
        }
    }

    private void StopOwnedServiceProcess()
    {
        if (!StopOwnedServiceProcess(out string error) && !string.IsNullOrEmpty(error))
            Debug.LogError($"[UnityPLCConnectBridge] {error}");
    }

    private bool TryOpenSharedMemory()
    {
        if (_accessor != null && _mmf != null)
            return true;

        try
        {
            int totalRequiredSize = OFFSET_OUTPUTS + Mathf.Max(1, outputByteCount);
            _mmf = MemoryMappedFile.OpenExisting(shmName, MemoryMappedFileRights.ReadWrite);
            _accessor = _mmf.CreateViewAccessor(0, totalRequiredSize, MemoryMappedFileAccess.ReadWrite);

            _loggedPrivilegeError = false;
            _lastHeartbeatTime = Time.unscaledTime;

            if (!_loggedConnectionSuccess)
            {
                Debug.Log($"[UnityPLCConnectBridge] Shared Memory Connected: '{shmName}'");
                _loggedConnectionSuccess = true;
            }

            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            if (!_loggedPrivilegeError)
            {
                Debug.LogError(
                    "[UnityPLCConnectBridge] Access denied opening shared memory. " +
                    "Launch Unity Hub / Unity Editor as Administrator to match PLCSimUnity.exe.");
                _loggedPrivilegeError = true;
            }
            return false;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[UnityPLCConnectBridge] Shared memory open failed: {ex.Message}");
            return false;
        }
    }

    private void SyncSharedMemory()
    {
        EnsureBuffers();

        if (_accessor == null)
        {
            serviceAlive = IsServiceProcessRunning();
            isConnected = false;

            if (Time.unscaledTime >= _nextReconnectAttemptTime)
            {
                _nextReconnectAttemptTime = Time.unscaledTime + 1.0f;
                TryOpenSharedMemory();
            }
            return;
        }

        try
        {
            // 1. Write Unity Environment.TickCount at offset 100 for DashboardForm telemetry
            int unityTick = Environment.TickCount;
            if (unityTick == 0) unityTick = 1;
            _accessor.Write(OFFSET_UNITY_TICK, unityTick);

            // 2. Read Header Status (0..127 owned by PLCSimUnity)
            _accessor.ReadArray(0, _headerBuffer, 0, HEADER_SIZE);

            statusByte = _headerBuffer[OFFSET_STATUS_BYTE];
            plcOperatingState = _headerBuffer[OFFSET_PLC_STATE];
            serviceHeartbeat = _headerBuffer[OFFSET_HEARTBEAT];

            if (serviceHeartbeat != _lastServiceHeartbeat)
            {
                _lastServiceHeartbeat = serviceHeartbeat;
                _lastHeartbeatTime = Time.unscaledTime;
            }

            bool heartbeatFresh = (Time.unscaledTime - _lastHeartbeatTime) < 2.5f;
            serviceAlive = heartbeatFresh || IsServiceProcessRunning();

            // 3. Exchange Process Image I/O (%I written at 128, %Q read at 192)
            _accessor.WriteArray(OFFSET_INPUTS, _inputBuffer, 0, _inputBuffer.Length);
            _accessor.ReadArray(OFFSET_OUTPUTS, _outputBuffer, 0, _outputBuffer.Length);

            outputByte0_Q0 = _outputBuffer[0];
            if (outputByte0_Q0 != _lastLoggedQ0)
            {
                _lastLoggedQ0 = outputByte0_Q0;
                Debug.Log($"[UnityPLCConnectBridge] %Q0 changed -> 0x{outputByte0_Q0:X2} (Q0.0={(outputByte0_Q0 & 1) != 0}, Q0.1={(outputByte0_Q0 & 2) != 0})");
            }

            UpdateTagMappings();

            bool plcRunning = statusByte >= 4 || plcOperatingState == 5 || plcOperatingState == 8;
            isConnected = serviceAlive && plcRunning;

            if (isConnected)
            {
                if (!_loggedPlcRunAttached)
                {
                    Debug.Log($"[UnityPLCConnectBridge] Attached to PLC instance '{instanceName}' (StatusByte={statusByte}, OperatingState={plcOperatingState}).");
                    _loggedPlcRunAttached = true;
                }
            }
            else
            {
                _loggedPlcRunAttached = false;
                if (serviceAlive && autoConnectPlcInstance)
                    TryTriggerCouplerAutoConnect(forceImmediate: false);
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[UnityPLCConnectBridge] Shared memory sync interrupted: {ex.Message}");
            DisconnectAndCleanup();
            _nextReconnectAttemptTime = Time.unscaledTime + 1.0f;
        }
    }

    private void TryTriggerCouplerAutoConnect(bool forceImmediate)
    {
        if (!forceImmediate && Time.unscaledTime < _nextAutoConnectAttemptTime)
            return;

        _nextAutoConnectAttemptTime = Time.unscaledTime + 2.0f;

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        try
        {
            IntPtr mainHwnd = FindServiceWindow();
            if (mainHwnd == IntPtr.Zero)
                return;

            IntPtr enableAutoDiscoverBtn = IntPtr.Zero;
            IntPtr connectSelectedBtn = IntPtr.Zero;
            bool matchingInstanceFound = false;

            EnumChildWindows(mainHwnd, (hwnd, lParam) =>
            {
                string text = GetControlText(hwnd);
                if (!string.IsNullOrEmpty(text))
                {
                    if (text.StartsWith("Enable Auto-Discover", StringComparison.OrdinalIgnoreCase))
                        enableAutoDiscoverBtn = hwnd;
                    else if (text.IndexOf("Connect to Selected Instance", StringComparison.OrdinalIgnoreCase) >= 0)
                        connectSelectedBtn = hwnd;
                }

                if (!string.IsNullOrWhiteSpace(instanceName) && TrySelectInstanceInControl(hwnd, instanceName))
                    matchingInstanceFound = true;
                return true;
            }, IntPtr.Zero);

            if (enableAutoDiscoverBtn != IntPtr.Zero && IsWindowEnabled(enableAutoDiscoverBtn))
            {
                SendMessage(enableAutoDiscoverBtn, BM_CLICK, IntPtr.Zero, IntPtr.Zero);
                _nextAutoConnectAttemptTime = Time.unscaledTime + 0.25f;
                Debug.Log("[UnityPLCConnectBridge] Enabled PLCSimUnity auto-discovery.");
                return;
            }

            if (!matchingInstanceFound && GetAvailableInstanceNamesFromControls().Length > 0)
                return;

            if (connectSelectedBtn != IntPtr.Zero && IsWindowEnabled(connectSelectedBtn))
            {
                SendMessage(connectSelectedBtn, BM_CLICK, IntPtr.Zero, IntPtr.Zero);
                _pendingInstanceSelection = false;
                Debug.Log($"[UnityPLCConnectBridge] Requested connection to PLCSIM instance '{instanceName}'.");
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[UnityPLCConnectBridge] Auto-connect trigger skipped: {ex.Message}");
        }
#endif
    }

    public string[] GetAvailableInstanceNames()
    {
        if (Time.unscaledTime < _nextInstanceRefreshTime)
            return (string[])_cachedInstanceNames.Clone();

        return RefreshAvailableInstanceNames();
    }

    public string[] RefreshAvailableInstanceNames()
    {
        _nextInstanceRefreshTime = Time.unscaledTime + InstanceRefreshInterval;
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        string[] names = GetSiemensRuntimeInstanceNames();
        if (names.Length == 0)
            names = GetSiemensRuntimeInstanceNamesFromPowerShell();
        if (names.Length == 0)
            names = GetAvailableInstanceNamesFromControls();

        _cachedInstanceNames = names;
        return (string[])_cachedInstanceNames.Clone();
#else
        _cachedInstanceNames = Array.Empty<string>();
        return Array.Empty<string>();
#endif
    }

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
    private string[] GetSiemensRuntimeInstanceNamesFromPowerShell()
    {
        string helperDirectory = !string.IsNullOrEmpty(_resolvedExePath)
            ? Path.GetDirectoryName(_resolvedExePath)
            : Path.Combine(Directory.GetParent(Application.dataPath)?.FullName ?? Application.dataPath, "PLCSimUnity");
        string apiPath = Path.Combine(helperDirectory ?? string.Empty, "Siemens.Simatic.Simulation.Runtime.Api.x64.dll");
        if (!File.Exists(apiPath))
            return Array.Empty<string>();

        string escapedApiPath = apiPath.Replace("'", "''");
        string script = "$ErrorActionPreference='Stop'; try { " +
            "$assembly=[Reflection.Assembly]::LoadFrom('" + escapedApiPath + "'); " +
            "$manager=$assembly.GetType('Siemens.Simatic.Simulation.Runtime.SimulationRuntimeManager'); " +
            "if($manager.GetProperty('IsRuntimeManagerAvailable').GetValue($null)) { " +
            "$manager.GetProperty('RegisteredInstanceInfo').GetValue($null) | " +
            "ForEach-Object { if($_.Name) { $_.Name.Trim() } } } " +
            "} catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }";
        string encodedScript = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        string powerShellPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "System32", "WindowsPowerShell", "v1.0", "powershell.exe");

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = powerShellPath,
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encodedScript}",
                WorkingDirectory = helperDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (Process process = Process.Start(startInfo))
            {
                if (process == null)
                    throw new InvalidOperationException("Windows PowerShell did not return a process handle.");
                if (!process.WaitForExit(5000))
                {
                    process.Kill();
                    Debug.LogWarning("[UnityPLCConnectBridge] Siemens API instance discovery timed out in Windows PowerShell.");
                    return Array.Empty<string>();
                }

                string output = process.StandardOutput.ReadToEnd();
                string errorOutput = process.StandardError.ReadToEnd();
                if (process.ExitCode != 0)
                {
                    Debug.LogWarning($"[UnityPLCConnectBridge] Siemens API instance discovery failed in Windows PowerShell: {errorOutput.Trim()}");
                    return Array.Empty<string>();
                }

                var names = new List<string>();
                using (var reader = new StringReader(output))
                {
                    string name;
                    while ((name = reader.ReadLine()) != null)
                    {
                        name = name.Trim();
                        if (!string.IsNullOrEmpty(name) &&
                            !names.Exists(existing => string.Equals(existing, name, StringComparison.OrdinalIgnoreCase)))
                            names.Add(name);
                    }
                }
                names.Sort(StringComparer.OrdinalIgnoreCase);
                return names.ToArray();
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[UnityPLCConnectBridge] Could not query Siemens runtime instances through Windows PowerShell: {ex.Message}");
            return Array.Empty<string>();
        }
    }

    private string[] GetAvailableInstanceNamesFromControls()
    {
        var names = new List<string>();
        try
        {
            IntPtr mainHwnd = FindServiceWindow();
            if (mainHwnd == IntPtr.Zero)
                return names.ToArray();

            EnumChildWindows(mainHwnd, (hwnd, lParam) =>
            {
                string className = GetWindowClassName(hwnd);
                bool isCombo = IsComboBoxClass(className);
                bool isList = IsListBoxClass(className);
                if (!isCombo && !isList)
                    return true;

                uint countMessage = isCombo ? CB_GETCOUNT : LB_GETCOUNT;
                int count = (int)SendMessage(hwnd, countMessage, IntPtr.Zero, IntPtr.Zero).ToInt64();
                for (int i = 0; i < count; i++)
                {
                    if (TryReadInstanceItem(hwnd, i, className, out string value) &&
                        !string.IsNullOrWhiteSpace(value) &&
                        !names.Exists(name => string.Equals(name, value, StringComparison.OrdinalIgnoreCase)))
                        names.Add(value);
                }
                return true;
            }, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[UnityPLCConnectBridge] Could not read instance names from PLCSimUnity controls: {ex.Message}");
        }
        names.Sort(StringComparer.OrdinalIgnoreCase);
        return names.ToArray();
    }

    private string[] GetSiemensRuntimeInstanceNames()
    {
        try
        {
            if (!_siemensRuntimeAssemblyLoadAttempted)
            {
                _siemensRuntimeAssemblyLoadAttempted = true;
                string helperDirectory = !string.IsNullOrEmpty(_resolvedExePath)
                    ? Path.GetDirectoryName(_resolvedExePath)
                    : Path.Combine(Directory.GetParent(Application.dataPath)?.FullName ?? Application.dataPath, "PLCSimUnity");
                string apiPath = Path.Combine(helperDirectory ?? string.Empty, "Siemens.Simatic.Simulation.Runtime.Api.x64.dll");
                if (File.Exists(apiPath))
                    _siemensRuntimeAssembly = Assembly.LoadFrom(apiPath);
            }

            if (_siemensRuntimeAssembly == null)
                return Array.Empty<string>();

            Type managerType = _siemensRuntimeAssembly.GetType(
                "Siemens.Simatic.Simulation.Runtime.SimulationRuntimeManager", throwOnError: false);
            PropertyInfo availableProperty = managerType?.GetProperty("IsRuntimeManagerAvailable", BindingFlags.Public | BindingFlags.Static);
            if (availableProperty == null || !(bool)availableProperty.GetValue(null))
                return Array.Empty<string>();

            PropertyInfo instancesProperty = managerType.GetProperty("RegisteredInstanceInfo", BindingFlags.Public | BindingFlags.Static);
            Array instances = instancesProperty?.GetValue(null) as Array;
            if (instances == null || instances.Length == 0)
                return Array.Empty<string>();

            var names = new List<string>(instances.Length);
            foreach (object instance in instances)
            {
                if (instance == null)
                    continue;

                Type instanceType = instance.GetType();
                string name = instanceType.GetField("Name", BindingFlags.Public | BindingFlags.Instance)?.GetValue(instance) as string;
                if (string.IsNullOrWhiteSpace(name))
                    name = instanceType.GetProperty("Name", BindingFlags.Public | BindingFlags.Instance)?.GetValue(instance) as string;
                if (!string.IsNullOrWhiteSpace(name) &&
                    !names.Exists(existing => string.Equals(existing, name, StringComparison.OrdinalIgnoreCase)))
                    names.Add(name.Trim());
            }

            names.Sort(StringComparer.OrdinalIgnoreCase);
            _loggedInstanceApiError = false;
            return names.ToArray();
        }
        catch (Exception ex)
        {
            if (!_loggedInstanceApiError)
            {
                Debug.LogWarning($"[UnityPLCConnectBridge] Siemens runtime API instance discovery failed; trying the PLCSimUnity control list instead. {ex.Message}");
                _loggedInstanceApiError = true;
            }
            return Array.Empty<string>();
        }
    }
#endif

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
    private const uint BM_CLICK = 0x00F5;
    private const uint CB_GETCOUNT = 0x0146;
    private const uint CB_GETLBTEXT = 0x0148;
    private const uint CB_GETLBTEXTLEN = 0x0149;
    private const uint CB_SETCURSEL = 0x014E;
    private const uint LB_GETCOUNT = 0x018B;
    private const uint LB_GETTEXT = 0x0189;
    private const uint LB_GETTEXTLEN = 0x018A;
    private const uint LB_SETCURSEL = 0x0186;
    private const uint PROCESS_VM_READ = 0x0010;
    private const uint PROCESS_VM_OPERATION = 0x0008;
    private const uint MEM_COMMIT_RESERVE = 0x3000;
    private const uint MEM_RELEASE = 0x8000;
    private const uint PAGE_READWRITE = 0x04;
    private const int SW_HIDE = 0;

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hwndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr process, IntPtr address, UIntPtr size, uint allocationType, uint protect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr process, IntPtr baseAddress, byte[] buffer, UIntPtr size, out UIntPtr bytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFreeEx(IntPtr process, IntPtr address, UIntPtr size, uint freeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    private void HideOwnedServiceWindows()
    {
        if (_ownedServiceProcess == null)
            return;

        int ownedProcessId;
        try
        {
            ownedProcessId = _ownedServiceProcess.Id;
        }
        catch (InvalidOperationException)
        {
            return;
        }

        EnumWindows((hwnd, lParam) =>
        {
            GetWindowThreadProcessId(hwnd, out uint processId);
            if (processId == (uint)ownedProcessId)
                ShowWindow(hwnd, SW_HIDE);
            return true;
        }, IntPtr.Zero);
    }

    private IntPtr FindServiceWindow()
    {
        if (!TryGetServiceProcessId(out int serviceProcessId))
            return IntPtr.Zero;

        IntPtr firstWindow = IntPtr.Zero;
        IntPtr bestWindow = IntPtr.Zero;
        EnumWindows((hwnd, lParam) =>
        {
            GetWindowThreadProcessId(hwnd, out uint processId);
            if (processId != (uint)serviceProcessId)
                return true;

            if (firstWindow == IntPtr.Zero)
                firstWindow = hwnd;

            bool hasConnectButton = false;
            bool hasInstanceControl = false;
            EnumChildWindows(hwnd, (child, childParam) =>
            {
                string text = GetControlText(child);
                if (text.IndexOf("Connect to Selected Instance", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    hasConnectButton = true;
                    return false;
                }

                string className = GetWindowClassName(child);
                if (IsComboBoxClass(className) || IsListBoxClass(className))
                    hasInstanceControl = true;
                return true;
            }, IntPtr.Zero);

            if (hasConnectButton)
            {
                bestWindow = hwnd;
                return false;
            }
            if (hasInstanceControl && bestWindow == IntPtr.Zero)
                bestWindow = hwnd;
            return true;
        }, IntPtr.Zero);
        return bestWindow != IntPtr.Zero ? bestWindow : firstWindow;
    }

    private bool TryGetServiceProcessId(out int processId)
    {
        processId = 0;
        if (_ownedServiceProcess != null)
        {
            try
            {
                if (!_ownedServiceProcess.HasExited)
                {
                    processId = _ownedServiceProcess.Id;
                    return true;
                }
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        Process[] processes = Process.GetProcessesByName("PLCSimUnity");
        try
        {
            foreach (Process process in processes)
            {
                if (!process.HasExited)
                {
                    processId = process.Id;
                    return true;
                }
            }
        }
        finally
        {
            foreach (Process process in processes)
                process.Dispose();
        }
        return false;
    }

    private bool TrySelectInstanceInControl(IntPtr hwnd, string requestedName)
    {
        string className = GetWindowClassName(hwnd);
        bool isCombo = IsComboBoxClass(className);
        bool isList = IsListBoxClass(className);
        if (!isCombo && !isList)
            return false;

        uint countMessage = isCombo ? CB_GETCOUNT : LB_GETCOUNT;
        uint selectMessage = isCombo ? CB_SETCURSEL : LB_SETCURSEL;
        int count = (int)SendMessage(hwnd, countMessage, IntPtr.Zero, IntPtr.Zero).ToInt64();
        for (int i = 0; i < count; i++)
        {
            if (TryReadInstanceItem(hwnd, i, className, out string text) &&
                string.Equals(text, requestedName, StringComparison.OrdinalIgnoreCase))
            {
                SendMessage(hwnd, selectMessage, new IntPtr(i), IntPtr.Zero);
                return true;
            }
        }
        return false;
    }

    private static bool IsComboBoxClass(string className)
    {
        return className.IndexOf("COMBOBOX", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool IsListBoxClass(string className)
    {
        return className.IndexOf("LISTBOX", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool TryReadInstanceItem(IntPtr hwnd, int index, string className, out string item)
    {
        item = string.Empty;
        GetWindowThreadProcessId(hwnd, out uint processId);
        IntPtr process = OpenProcess(PROCESS_VM_READ | PROCESS_VM_OPERATION, false, processId);
        if (process == IntPtr.Zero)
            return false;

        IntPtr remoteBuffer = IntPtr.Zero;
        try
        {
            bool isCombo = IsComboBoxClass(className);
            uint lengthMessage = isCombo ? CB_GETLBTEXTLEN : LB_GETTEXTLEN;
            int length = (int)SendMessage(hwnd, lengthMessage, new IntPtr(index), IntPtr.Zero).ToInt64();
            if (length < 0 || length > 4096)
                return false;

            int bufferSize = checked((length + 1) * sizeof(char));
            remoteBuffer = VirtualAllocEx(process, IntPtr.Zero, new UIntPtr((uint)bufferSize), MEM_COMMIT_RESERVE, PAGE_READWRITE);
            if (remoteBuffer == IntPtr.Zero)
                return false;

            uint textMessage = isCombo ? CB_GETLBTEXT : LB_GETTEXT;
            IntPtr copyResult = SendMessage(hwnd, textMessage, new IntPtr(index), remoteBuffer);
            if (copyResult.ToInt64() < 0)
                return false;

            byte[] bytes = new byte[bufferSize];
            if (!ReadProcessMemory(process, remoteBuffer, bytes, new UIntPtr((uint)bytes.Length), out UIntPtr bytesRead) ||
                bytesRead.ToUInt64() < sizeof(char))
                return false;

            item = Encoding.Unicode.GetString(bytes, 0, (int)bytesRead.ToUInt64()).TrimEnd('\0').Trim();
            return true;
        }
        finally
        {
            if (remoteBuffer != IntPtr.Zero)
                VirtualFreeEx(process, remoteBuffer, UIntPtr.Zero, MEM_RELEASE);
            CloseHandle(process);
        }
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        int length = GetClassName(hwnd, sb, sb.Capacity);
        return length > 0 ? sb.ToString() : string.Empty;
    }

    private static string GetControlText(IntPtr hwnd)
    {
        var sb = new StringBuilder(128);
        int len = GetWindowText(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString() : string.Empty;
    }
#endif

    private void UpdateTagMappings()
    {
        if (tagMappings == null || tagMappings.Count == 0)
            return;

        for (int i = 0; i < tagMappings.Count; i++)
        {
            TagMapping mapping = tagMappings[i];
            if (mapping == null) continue;

            if (mapping.isOutput)
                mapping.currentValue = ReadOutputBit(mapping.byteOffset, mapping.bitIndex);
            else
                WriteInputBit(mapping.byteOffset, mapping.bitIndex, mapping.currentValue);
        }
    }

    private void DisconnectAndCleanup()
    {
        if (_accessor != null)
        {
            try
            {
                _accessor.Write(OFFSET_UNITY_TICK, 0);
                _accessor.Flush();
            }
            catch { }

            _accessor.Dispose();
            _accessor = null;
        }

        if (_mmf != null)
        {
            _mmf.Dispose();
            _mmf = null;
        }

        serviceAlive = false;
        isConnected = false;
        simulationStarted = false;
        _loggedConnectionSuccess = false;
        _loggedPlcRunAttached = false;
    }

    // =========================================================================
    // Public I/O API for RealVirtualPLCSimAdapter
    // =========================================================================

    public bool ReadOutputBit(int byteOffset, int bitIndex)
    {
        if (_outputBuffer == null || byteOffset < 0 || byteOffset >= _outputBuffer.Length)
            return false;
        if (bitIndex < 0 || bitIndex > 7)
            return false;

        return (_outputBuffer[byteOffset] & (1 << bitIndex)) != 0;
    }

    public bool GetOutputBit(int byteOffset, int bitIndex) => ReadOutputBit(byteOffset, bitIndex);

    public void WriteInputBit(int byteOffset, int bitIndex, bool value)
    {
        if (_inputBuffer == null || byteOffset < 0 || byteOffset >= _inputBuffer.Length)
            return;
        if (bitIndex < 0 || bitIndex > 7)
            return;

        if (value)
            _inputBuffer[byteOffset] |= (byte)(1 << bitIndex);
        else
            _inputBuffer[byteOffset] &= (byte)~(1 << bitIndex);
    }

    public void SetInputBit(int byteOffset, int bitIndex, bool value) => WriteInputBit(byteOffset, bitIndex, value);

    public byte ReadOutputByte(int byteOffset)
    {
        if (_outputBuffer == null || byteOffset < 0 || byteOffset >= _outputBuffer.Length)
            return 0;
        return _outputBuffer[byteOffset];
    }

    public void WriteInputByte(int byteOffset, byte value)
    {
        if (_inputBuffer == null || byteOffset < 0 || byteOffset >= _inputBuffer.Length)
            return;
        _inputBuffer[byteOffset] = value;
    }

    public float ReadOutputFloat(int byteOffset)
    {
        if (_outputBuffer == null || byteOffset < 0 || byteOffset + 3 >= _outputBuffer.Length)
            return 0f;

        byte[] bytes =
        {
            _outputBuffer[byteOffset + 3],
            _outputBuffer[byteOffset + 2],
            _outputBuffer[byteOffset + 1],
            _outputBuffer[byteOffset]
        };
        return BitConverter.ToSingle(bytes, 0);
    }

    public void WriteInputFloat(int byteOffset, float value)
    {
        if (_inputBuffer == null || byteOffset < 0 || byteOffset + 3 >= _inputBuffer.Length)
            return;

        byte[] bytes = BitConverter.GetBytes(value);
        _inputBuffer[byteOffset] = bytes[3];
        _inputBuffer[byteOffset + 1] = bytes[2];
        _inputBuffer[byteOffset + 2] = bytes[1];
        _inputBuffer[byteOffset + 3] = bytes[0];
    }
}