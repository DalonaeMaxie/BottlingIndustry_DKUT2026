# Project Architecture and Source Guide

This guide describes the checked-in Unity project, its authored code, the third-party realvirtual framework, the Unity package dependencies, and how the main runtime services work together. It has been updated to reflect recent bug fixes (role picker layout, scene reset separation, bottle pickup gating) and the target 5-tier industry-compatible architecture.

## Project at a glance

- **Unity Editor:** 6000.6.10f1 (see `ProjectSettings/ProjectVersion.txt`).
- **Primary scene:** `Assets/Scenes/SampleScene.unity` — production-line digital twin, realvirtual controller and components, PLC signals, HMI screen, connector equipment, and XR/desktop interactions.
- **Scenes:** `Assets/Scenes/SampleScene.unity` is the checked-in production scene and the only scene currently configured in Build Settings.
- **Project-owned runtime scripts:** `Assets/Script/`, `Assets/Scripts/`, and `Assets/BlenderPneumaticControlElements/Scripts/`.
- **Project editor/build scripts:** `Assets/Editor/`.
- **Industrial models:** Blender source files, imported model assets, materials, and prefabs under `Assets/BlenderPneumaticControlElements/` and the root `Assets/`.
- **Automation framework:** local Unity package `Packages/io.realvirtual.starter/` (realvirtual Starter 6.3.6).
- **XR packages and samples:** package declarations in `Packages/manifest.json`; imported samples under `Assets/Samples/`.

## Runtime architecture and dependency flow

```text
Unity scene (SampleScene)
  |-- DesktopSceneNavigation / SessionRoleSelectionView / HomeDashboardView / StartupCheckScreen
  |      |-- startup role picker and routing (navigation only; RBAC planned for backend phase)
  |      |-- desktop controls, settings, startup readiness, progress dashboard
  |      |-- Run Industry samples the looping Resources/IndustryAnimation clip on ProductionPlantProject
  |      |-- Reset Scene resets placeable objects and camera view WITHOUT stopping Run Industry
  |      `-- UnityPLCConnectBridge
  |             |-- locates/starts PLCSimUnity helper on Windows
  |             |-- selects Siemens runtime instance and opens shared memory
  |             `-- reads PLC outputs and writes PLC inputs
  |                    `-- RealVirtualPLCSimAdapter (FixedUpdate)
  |                           `-- realvirtual PLC signal components
  |                                  `-- Drives, Sensors, TransportSurface, conveyor and logic
  |-- WinCCScreenReceiver <--> WinCC frame/pointer shared-memory interface
  |      `-- desktop mouse and XR select/poke input
  |-- ConnectorEndpoint <--> DynamicCableAssembly
  |      `-- validates and presents industrial connector/cable connections
  |-- ScenePlacementManager <--> ScenePlaceableObject
  |      `-- bottle discovery, pickup/uprighting (gated by active role), and reset to initial pose
  `-- SettingsRecommender / InstanceProgressTracker / GitHubReleaseUpdater
         `-- settings recommendations / local progress persistence / release updates
```

## Shared-Memory Layout (Current vs. Planned v2)

Currently, `UnityPLCConnectBridge.cs` and `WinCCScreenReceiver.cs` share a single memory-mapped file named `PLCSimUnity_SharedMemory`:
- **0–2:** PLC status, operating state, and rolling heartbeat (PLCSimUnity owned).
- **64:** WinCC frame status byte.
- **100–103:** Unity `Environment.TickCount` heartbeat.
- **104–107:** WinCC frame sequence counter (odd/even seqlock).
- **128–191:** `%I` Process image inputs (`Unity -> PLCSIM`, 64 bytes).
- **192–255:** `%Q` Process image outputs (`PLCSIM -> Unity`, 64 bytes).
- **256+:** WinCC video frame pixel data (`BGRA32`).

> **Note:** Because `%Q` ends at byte 255 and WinCC frame data begins at byte 256, increasing `outputByteCount` above 64 bytes in the current build will overwrite video frames. The planned **PLCSimUnity v2** refactor splits this into two separate MMFs (`PLCSimUnity_PlcIO` and `PLCSimUnity_WinCCFrame`) with a versioned header, Named Pipe control plane, and seqlock synchronization.

## Project-owned code catalog

### `Assets/Script/` — industrial integration and interaction

| File / main type | Responsibility | Important methods and behavior |
|---|---|---|
| `UnityPLCConnectBridge.cs` | Windows `PLCSimUnity` process, instance discovery/selection, shared-memory lifecycle, PLC byte/bit/float I/O, and tag mappings. | `BeginSimulation()`, `TryRestartServiceForInstance(...)`, `ReadOutputBit/Byte/Float(...)`, `WriteInputBit/Byte/Float(...)`. Needs `Int`/`DInt`/`UDInt` helpers for lossless bottle counters. |
| `RealVirtualPLCSimAdapter.cs` | Maps the bridge's PLC buffers to realvirtual boolean/float signals in `FixedUpdate()`. | Currently supports `PLCOutputBool`, `PLCOutputFloat`, and `PLCInputBool`. |
| `WinCCScreenReceiver.cs` | HMI image display, shared-memory frame acquisition, desktop pointer mapping, Windows click-through/input forwarding, and XR screen interaction. | `ConfigureScreenSurface()`, `TryGetScreenHit(...)`, `OnXrPressDown(...)`, `OnXrPressUp()`. Note: `HandleXrControllerInput()` is currently uncalled in `Update()`. |
| `StartupCheckScreen.cs` | In-scene readiness panel and simulation start trigger. | `Update()`, `UpdateCheckUI(...)`, `OnStartClicked()`, `FreezeSimulation(...)`. |
| `ConnectorEndpoint.cs` | Industrial plug/receptacle endpoint, desktop/XR selection, compatibility validation. | `CanConnectTo(...)`, `TryConnectTo(...)`, `Disconnect()`. |
| `DynamicCableAssembly.cs` | Deploys/returns cable from rack, draws catenary curve, evaluates circuit state. | `DeployFromRack()`, `ReturnToRack(...)`, `EvaluateCircuitState()`. |
| `DriveSignalConnector.cs` | Associates a realvirtual drive with its PLC forward signal. | `FixedUpdate()` applies the drive/signal mapping. |
| `CADButtonInput.cs` | Press/toggle/pulse input from mouse or XR selection. | `Press()`, `SetState(...)`. |

### `Assets/Scripts/` — application UI and state

| File / main type | Responsibility | Important methods and behavior |
|---|---|---|
| `SessionRoleSelectionView.cs` | Startup 5-tier role picker (`Student`, `EducatorScada`, `Professional`, `Enterprise`, `Developer`) and workspace routing. | Fixed IMGUI layout (`GUILayout.BeginVertical` with cached `roleCardStyle` instead of nested `BeginArea`), ensuring all 5 role cards render and respond to clicks cleanly. |
| `DesktopSceneNavigation.cs` | Desktop camera navigation, XR/Desktop mode toggle, reset actions, settings, and industry-animation playback. | `ResetSceneObjects()` now resets placeable objects and camera view **only**—it no longer stops or rewinds the looping `Run Industry` animation. |
| `HomeDashboardView.cs` | Dashboard visibility, progress/KPI display, tag browser, and PLC connection popup. | `ToggleDashboard()`, `SetDashboardOpen(...)`, `OpenTagBrowser()`, `RefreshPlcInstanceChoices()`. |
| `InstanceProgressTracker.cs` | Singleton session/level progress service and persistent save data. | `AdvanceStep(...)`, `CompleteLevel(...)`, `RecordMistake(...)`, `SaveProgress()`. |
| `ScenePlacementManager.cs` | Finds scene placeable objects and restores initial poses. | `PrepareBottleObjects()`, `RefreshPlaceableObjects()`, `ResetPlaceableObjects()`. Note: excludes non-placeable animated roots if filtered. |
| `ScenePlaceableObject.cs` | Desktop/XR bottle pickup, dragging, upright correction, and prompt display. | Displays `"Pick up bottle"` on fallen bottles; should be gated by `SessionRoleSelectionView.ShouldShowBottlePickup` to stay hidden during role selection. |
| `SettingsRecommender.cs` | Samples runtime performance and computes suggested display/quality settings. | `EvaluateRecommendations()`. |
| `GitHubReleaseUpdater.cs` | Checks GitHub release metadata, verifies SHA-256, and runs update flow. | `CheckForUpdate()`, `DownloadAndInstall()`. |
| `EducatorMonitoringProtocol.cs` | Wire protocol (`MonitoringWireProtocol`), raw TCP listener (`EducatorMonitoringListener`), and Windows SQLite store (`EducatorMonitoringDatabase`). | Current lab prototype using plaintext `sessionToken` and `winsqlite3.dll`. Target architecture replaces this with ASP.NET Core + PostgreSQL + HTTPS/WSS. |

## Target 5-Tier Industry-Compatible Architecture (Planned)

To transition from a classroom prototype to an industry-compatible digital twin:

| Tier | ISA-95 Level | Target Backend Responsibility | Write Boundary |
| :--- | :--- | :--- | :--- |
| **1 · Student** | L0–L2 | Edge agent pushing typed tags (`DInt`/`UDInt` counters, quality flags, `seq`) over TLS/WSS | Read-only telemetry out; local operator controls |
| **2 · Educator / SCADA** | L2 | Live SignalR/WebSocket monitoring, gap-aware dwell rubrics, alarm history, archive uploads | Session/rubric management; zero PLC control |
| **3 · Professional / MES** | L3 | Work orders, shift OEE & Takt math, SMED changeover tracking, 2-phase setpoint broker | Allowlisted `RW` tags with readback confirmation |
| **4 · Enterprise / ERP** | L4 | Sales orders, BOMs, append-only inventory ledger, OTIF risk projection, unit costing | Dispatches plans to MES only; zero PLC access |
| **5 · Developer** | DEV | TIA ↔ Unity tag diff validator, versioned `scenario_patch.json`, RBAC admin, replay harness | Server-verified `developer`/`admin` claims |

- **Backend Host:** Headless ASP.NET Core service in Docker with **PostgreSQL** (and optional TimescaleDB for time-series telemetry).
- **Transport:** **HTTPS/REST** for auth, configuration, and deliverable uploads; **WSS/SignalR** for real-time telemetry streaming.
- **OT Abstraction:** `IPlcEdgeSource` interface allowing swap-in **OPC UA** or **MQTT Sparkplug B** on physical S7-1500 hardware.

## Build and verification notes

- Open the repository root with Unity **6000.6.10f1**.
- `Assets/Scenes/SampleScene.unity` is the sole enabled player scene.
- Verify **Run Industry** continues playing smoothly after clicking **Reset Scene**.
- Verify all five role cards display badges, titles, descriptions, and clickable buttons on startup with zero `GUIClip` or `CS0116` errors.