# Project Architecture and Source Guide

This guide describes the checked-in Unity project, its authored code, the third-party realvirtual framework, the Unity package dependencies, and how the main runtime services work together. It is an orientation and API map, not a replacement for inline comments or vendor documentation.

## Project at a glance

- **Unity Editor:** 6000.6.10f1 (see `ProjectSettings/ProjectVersion.txt`).
- **Primary scene:** `Assets/Scenes/SampleScene.unity` — production-line digital twin, realvirtual controller and components, PLC signals, HMI screen, connector equipment, and XR/desktop interactions.
- **Scenes:** `Assets/Scenes/SampleScene.unity` is the checked-in production scene and the only scene currently configured in Build Settings.
- **Project-owned runtime scripts:** `Assets/Script/`, `Assets/Scripts/`, and `Assets/BlenderPneumaticControlElements/Scripts/`.
- **Project editor/build scripts:** `Assets/Editor/`.
- **Industrial models:** Blender source files, imported model assets, materials, and prefabs under `Assets/BlenderPneumaticControlElements/` and the root `Assets/`.
- **Automation framework:** local Unity package `Packages/io.realvirtual.starter/` (realvirtual Starter 6.3.6).
- **XR packages and samples:** package declarations in `Packages/manifest.json`; imported samples under `Assets/Samples/`.

## Repository and Unity project tree

```text
.
|-- Assets/
|   |-- Scenes/                         Unity scenes and generated lighting assets
|   |-- Script/                         PLC bridge, HMI, connectors, and startup scripts
|   |-- Scripts/                        Desktop navigation, settings, dashboard, progress, updater
|   |-- BlenderPneumaticControlElements/
|   |   |-- *.blend, imported models     Plant, pneumatic equipment, sensors, and connectors
|   |   |-- Materials/                  Materials for imported industrial content
|   |   `-- Scripts/                    Project conveyor behavior
|   |-- Editor/                         Asset import and Windows release build automation
|   |-- Settings/, XR/, XRI/             URP, XR loader, and interaction configuration
|   |-- VRTemplateAssets/                XR template scripts, prefabs, art, and media
|   |-- Samples/                         Imported XR Hands, XRI, and realvirtual samples
|   |-- StreamingAssets/                 Runtime-delivered data
|   `-- TextMesh Pro/, Resources/        UI/font and Unity resource assets
|-- Packages/
|   |-- manifest.json                   Unity package dependencies selected for this project
|   |-- packages-lock.json              Unity-resolved package versions
|   `-- io.realvirtual.starter/          Local realvirtual package (Runtime, Editor, tests, samples)
|-- ProjectSettings/                     Unity project configuration
|-- Builds/                              Local/player build output; not application source
|-- Latest/                              Reference/staging snapshot; not the active Unity Assets/ tree
|-- README.md                            Repository setup and release notes
|-- USER-MANUAL.md                       Windows player user instructions
`-- PROJECT-ARCHITECTURE.md              This source and dependency guide
```

Unity `.meta` files are asset identity/import metadata; keep them paired with the assets they describe. `Library/`, `Temp/`, `Logs/`, generated `.csproj` files, and editor/user-specific settings are Unity working data rather than source architecture. `Latest/` is a separate snapshot and should not be confused with the active `Assets/` and `Packages/` folders.

## Runtime architecture and dependency flow

```text
Unity scene (SampleScene)
  |-- DesktopSceneNavigation / SessionRoleSelectionView / HomeDashboardView / StartupCheckScreen
  |      |-- startup role picker and routing (navigation only; no role authorization)
  |      |-- desktop controls, settings, startup readiness, progress dashboard
  |      |-- Run Industry samples the looping Resources/IndustryAnimation clip on ProductionPlantProject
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
  |      `-- bottle discovery, pickup/uprighting, and reset to initial pose
  `-- SettingsRecommender / InstanceProgressTracker / GitHubReleaseUpdater
		 `-- settings recommendations / local progress persistence / release updates
```

The Unity scene and serialized component references compose these services. Project scripts generally use Unity lifecycle callbacks (`Awake`, `Start`, `Update`, `FixedUpdate`, `OnDisable`, `OnDestroy`) for setup, polling, and cleanup. The main PLC signal adapter reads and writes at the physics cadence (`FixedUpdate`) so signal-driven simulation is synchronized with Unity's fixed-step update. The HMI receiver is a separate screen/input path; it does not replace the PLC I/O adapter.

### PLC signal path

1. `UnityPLCConnectBridge` resolves the helper executable, launches/manages only the process it owns, discovers/selects an instance, and maps the configured shared-memory buffers.
2. The bridge exposes byte-, bit-, and float-level I/O methods. It applies the configured tag/offset mappings and handles service connection and cleanup.
3. `RealVirtualPLCSimAdapter` copies mapped PLC data between the bridge and realvirtual signal components during `FixedUpdate`.
4. realvirtual signals feed the controller's drives, sensors, conveyor/transport simulation, and other automation components.
5. `StartupCheckScreen` and `HomeDashboardView` report readiness and connection state; they are status/UI surfaces, not replacements for the bridge.

PLC-connected operation requires the separately installed/configured Siemens PLCSIM Advanced environment, a running virtual PLC, and the compatible PLCSimUnity helper. A successful Unity compile does not prove that these external services or their shared-memory interface are available.

### HMI and XR interaction

`WinCCScreenReceiver` consumes incoming screen frames, displays them on the scene surface, maps desktop pointer coordinates to the screen, and forwards press/release behavior. In XR it raycasts both tracked controllers against the generated screen collider and maps trigger-down/up to WinCC presses; the XRI select handlers remain an additional interaction path. On Windows, forwarded clicks require a running, discoverable WinCC Runtime window. Connector and placeable-object scripts independently support desktop and XR interactions.

## Project-owned code catalog

The following files are the project-specific application layer. The vendor package and Unity sample code are listed separately below.

### `Assets/Script/` — industrial integration and interaction

| File / main type | Responsibility | Important methods and behavior |
|---|---|---|
| `UnityPLCConnectBridge.cs` — `UnityPLCConnectBridge` | Windows PLCSimUnity process, instance discovery/selection, shared-memory lifecycle, PLC byte/bit/float I/O, and tag mappings. | `BeginSimulation()` starts the connection path; `TryRestartServiceForInstance(...)` selects/reconnects; `GetAvailableInstanceNames()` / `RefreshAvailableInstanceNames()` discover instances; `ReadOutputBit/Byte/Float(...)` reads PLC outputs; `WriteInputBit/Byte/Float(...)` writes PLC inputs; `OnDisable()` / `OnDestroy()` / `OnApplicationQuit()` clean up owned resources. |
| `RealVirtualPLCSimAdapter.cs` — `RealVirtualPLCSimAdapter` | Maps the bridge's PLC buffers to realvirtual boolean/float signals. | `Awake()` / `Start()` resolve references and mapping state; `FixedUpdate()` transfers configured input/output values. Nested mapping records describe Boolean output, float output, and Boolean input mappings. |
| `WinCCScreenReceiver.cs` — `WinCCScreenReceiver` | HMI image display, shared-memory frame acquisition, desktop pointer mapping, Windows click-through/input forwarding, and XR screen interaction. | `ConfigureScreenSurface()` creates the screen collider; `HandleXrControllerInput()` raycasts both XR controllers and forwards trigger press/release; `TryGetScreenHit(...)` / `TryWorldPointToNormalized(...)` map desktop coordinates; `OnXrPressDown(...)` / `OnXrPressUp()` expose XR press/release. |
| `StartupCheckScreen.cs` — `StartupCheckScreen` | Creates and refreshes the in-scene readiness panel and starts the simulation after checks. | `Update()` refreshes checks; `UpdateCheckUI(...)` renders each check; `OnStartClicked()` handles start; `FreezeSimulation(...)` controls startup pause. |
| `ConnectorEndpoint.cs` — `ConnectorEndpoint` | Industrial plug/receptacle endpoint, desktop/XR selection, compatibility validation, connection, disconnection, and feedback. | `CanConnectTo(...)` checks standard/keying/gender/occupancy; `TryConnectTo(...)` performs a validated connection; `Disconnect()` removes it; `HandleSelection()` routes desktop/XR selection. |
| `DynamicCableAssembly.cs` — `DynamicCableAssembly` | Deploys a cable from its rack, returns it, draws the cable path, and evaluates circuit connectivity. | `DeployFromRack()`, `ReturnToRack(...)`, `DrawCatenaryCurve(...)`, `EvaluateCircuitState()`. |
| `DriveSignalConnector.cs` — `DriveSignalConnector` | Associates a realvirtual drive with its PLC forward signal and provides the configured signal/bridge connection behavior. | `Awake()` / `Start()` resolve and validate references; `FixedUpdate()` applies the drive/signal mapping. |
| `CADButtonInput.cs` — `CADButtonInput` | Press/toggle/pulse input from mouse or XR selection. | `Press()` initiates the configured action; `SetState(...)` updates the button/signal state; lifecycle handlers release listeners/state. |

### `Assets/Scripts/` — application UI and state

| File / main type | Responsibility | Important methods and behavior |
|---|---|---|
| `DesktopSceneNavigation.cs` — `DesktopSceneNavigation` | Desktop camera navigation, XR/Desktop mode toggle, camera and placeable-object reset, keyboard/mouse handling, overlays, saved settings, recommended-profile application, and desktop industry-animation playback. | `ToggleXrMode()` switches XR subsystems; `CaptureInitialCameraPose()` / `RestoreInitialCameraPose()` preserve the desktop view; `ResetView()` / `ResetSceneObjects()` reset the camera and movable objects, with `ResetSceneObjects()` stopping and rewinding the plant animation; `PlayIndustryAnimation()` starts or restarts the looping clip using unscaled time. Stable frame-zero corrections apply only to other tracks that need scene alignment; the sample bottles, washer crates, and pallet/offloading tracks retain their Blender-authored coordinates and endpoints. |
| `SessionRoleSelectionView.cs` — `SessionRoleSelectionView`, `SessionRole` | Displays the startup role picker and routes Student/Educator to monitoring panels or Professional/Enterprise/Developer to clearly labeled preview workspaces. Role selection is navigation only, not authentication or permission enforcement. | `ShowRolePicker()`, role-specific routes in `SelectRole(...)`, `DrawRoleWorkspace()`. |
| `SessionRoleSelectionView.cs` — `SessionRoleSelectionView`, `SessionRole` | Displays the startup role picker and routes Student/Educator to monitoring panels or Professional/Enterprise/Developer to clearly labeled preview workspaces. Role selection is navigation only, not authentication or permission enforcement. | `ShowRolePicker()`, role-specific routes in `SelectRole(...)`, `DrawRoleWorkspace()`. |
| `HomeDashboardView.cs` — `HomeDashboardView` | Dashboard visibility, progress/KPI display, level rows, and PLC connection popup. | `ToggleDashboard()`, `SetDashboardOpen(...)`, `OnGUI()` and its draw helpers, `RefreshPlcInstanceChoices()`. |
| `InstanceProgressTracker.cs` — `InstanceProgressTracker` | Singleton session/level progress service and persistent save data. `LevelDefinition`, `LevelProgressRecord`, and `InstanceSaveData` are its data models. | `GetLevel(...)`, `AdvanceStep(...)`, `AdvanceCurrentLevelStep(...)`, `CompleteLevel(...)`, `RecordMistake(...)`, `SelectActiveLevel(...)`, `ResetProgress()`, `SaveProgress()`, `FormatDuration(...)`. |
| `ScenePlacementManager.cs` — `ScenePlacementManager` | Finds scene placeable objects and coordinates restoring their initial positions. | `PrepareBottleObjects()`, `RefreshPlaceableObjects()`, `ResetPlaceableObjects()`; a loaded-scene callback supports scene initialization. |
| `ScenePlaceableObject.cs` — `ScenePlaceableObject` | Desktop/XR bottle pickup, dragging, upright correction, prompt display, and initial-pose capture. | `MakeUpright()`, `ResetToStartingPose()`, plus mouse/XR handlers for object manipulation. |
| `SettingsRecommender.cs` — `SettingsRecommender`; `RecommendedSettingsProfile` | Samples runtime usage/performance and computes suggested display/quality settings. | `EvaluateRecommendations()` returns a profile; sampling and average-FPS helpers gather evidence; `OnEnable()` / `OnDisable()` manage telemetry sampling. |
| `GitHubReleaseUpdater.cs` — `GitHubReleaseUpdater` | Current implementation checks GitHub release metadata, compares versions, downloads the release asset, verifies its SHA-256 digest, and starts the install/relaunch process. Google Drive migration is pending its share URL and version/checksum manifest. | `CheckForUpdate()` checks release state; `DownloadAndInstall()` performs the GitHub update flow; version/digest helpers validate inputs. |

### `Assets/BlenderPneumaticControlElements/Scripts/`

| File / main type | Responsibility | Important methods and behavior |
|---|---|---|
| `ConveyorRun.cs` — `ConveyorRun` | Project conveyor behavior attached to imported conveyor equipment; responds to the configured collision condition. | `OnCollisionStay(...)` handles its collision-driven runtime behavior. |

### `Assets/Editor/` — Unity editor and release tooling

| File / main type | Responsibility |
|---|---|
| `ConnectorMetadataImporter.cs` — `ConnectorMetadataImporter` (`AssetPostprocessor`) | Imports Blender/industrial connector metadata into Unity assets during asset processing. |
| `ControlPanelUrpMaterialSetup.cs` — `ControlPanelUrpMaterialSetup` | Adds a Tools command to generate URP control-panel materials and update external materials for the S7-1500 panel FBX. |
| `CopyUnityPLCConnectOnBuild.cs` — `CopyUnityPLCConnectOnBuild` (`IPostprocessBuildWithReport`) | Copies the required PLCSimUnity runtime files into a Windows player build after Unity builds it; checks whether files need copying. |
| `CreateWindowsReleaseZip.cs` — `CreateWindowsReleaseZip` | Adds the **Build > Package Windows Release ZIP** editor command; configures the Windows application icon and packages the player, manual, icon image, and `Project2` content. `BuildAndPackageWindowsRelease()` is the menu entry implementation. |

## Unity template and imported sample code

These scripts/assets support XR or package demonstrations; they are not the core PLC or bottling application services. Edit them only when intentionally changing the underlying template/sample behavior.

### `Assets/VRTemplateAssets/Scripts/`

| File / type | Role / notable callable behavior |
|---|---|
| `AnchorVisuals.cs` — `AnchorVisuals` | Visual feedback when an anchor is entered/exited; `OnAnchorEnter()`, `OnAnchorExit()`, `HideArrowOnTeleport()`. |
| `BezierCurve.cs` — `BezierCurve` | Draws a configurable Bezier curve; `DrawCurve()`. |
| `BooleanToggleVisualsController.cs` — `BooleanToggleVisualsController` | UI pointer enter/exit visual-state changes. |
| `Callout.cs` — `Callout` | Gaze-based callout hover; `GazeHoverStart()`, `GazeHoverEnd()`. |
| `CalloutGazeController.cs` — `CalloutGazeController` | Coordinates gaze-driven callout display. |
| `DestroyObject.cs` — `DestroyObject` | Template action to destroy its target object. |
| `LaunchProjectile.cs` — `LaunchProjectile` | Template projectile action; `Fire()`. |
| `RayAttachModifier.cs` — `RayAttachModifier` | XR ray-attach lifecycle customization. |
| `Rotator.cs` — `Rotator` | Simple template object rotation. |
| `StepManager.cs` — `StepManager` | Tutorial-step progression; `Next()`. |
| `VideoPlayerRenderTexture.cs` — `VideoPlayerRenderTexture` | Routes video output to a render texture. |
| `VideoTimeScrubControl.cs` — `VideoTimeScrubControl` | Pointer-controlled video timeline; `OnPointerDown()`, `OnDrag()`, `OnRelease()`, `PlayOrPauseVideo()`. |
| `XRKnob.cs` — `XRKnob` | XR interactable rotary knob; vector-to-value update methods and `ValueChangeEvent`. |
| `XRPokeFollowAffordanceFill.cs` — `XRPokeFollowAffordanceFill` | XR poke affordance visual fill lifecycle and update. |

`Assets/Samples/` contains imported Unity XR Hands, XR Interaction Toolkit, and realvirtual sample content. Sample assemblies and demo scenes are useful examples but should not be mistaken for project-owned application code.

## realvirtual Starter package

`Packages/io.realvirtual.starter/` is the installed local package `io.realvirtual.starter` version **6.3.6**, authored by realvirtual GmbH. Its runtime framework supplies the automation components used by the scene and adapter. It is a dependency, not a project-authored script directory.

| Package area | Purpose |
|---|---|
| `Runtime/` | Core controller/behavior base classes and industrial simulation components. |
| `Runtime/Components/` | Drives, sensors, material units (MUs), sources/sinks, grips, conveyors/transport surfaces, signals, recorders, cameras, and related runtime components. |
| `Runtime/BehaviorGraph/`, `LogicSteps/`, `PLCLogics/` | Automation behavior, logic steps, and PLC-related logic. |
| `Runtime/Interfaces/` | PLC and communication interfaces (including S7-related and MQTT code). |
| `Runtime/HMI/`, `Runtime/RuntimeUI/` | Runtime controls, HMI, inspector and navigation/UI support. |
| `Editor/` | Package inspectors, validation, windows, import helpers, and editor integration. |
| `Tests/` | Package-provided test assemblies; not a substitute for application-level scene testing. |
| `Samples~/`, `Runtime/DataForDemos/` | Vendor demonstrations and demo data. |
| `ThirdParty/`, `Runtime/ExcelDataReader/`, `Runtime/MathNet/` | Embedded third-party/support libraries. |

Core realvirtual components derive from its behavior base classes, and the package owns their lifecycle. For example, project code reads/writes realvirtual PLC signal components, while realvirtual's `realvirtualController`, `Drive`, `Sensor`, and transport components perform the automation simulation. Consult the package's own documentation and licensing before redistributing or modifying vendor code.

## Unity dependencies and what they provide

The active project package selection is recorded in `Packages/manifest.json`; resolved versions are recorded in `Packages/packages-lock.json`. The local realvirtual package declares its version and dependencies in `Packages/io.realvirtual.starter/package.json`.

| Dependency | Declared version | Use in this project |
|---|---:|---|
| Unity Input System (`com.unity.inputsystem`) | 1.20.1 | Input bindings and interaction support used by Unity/XR components. |
| Universal Render Pipeline (`com.unity.render-pipelines.universal`) | 17.6.0 | Rendering pipeline and project rendering assets. |
| Unity UI (`com.unity.ugui`) | 2.6.0 | Unity UI/EventSystem support. |
| XR Interaction Toolkit (`com.unity.xr.interaction.toolkit`) | 3.6.1 | XR interactors, interactables, selection, and interaction affordances. |
| XR Hands (`com.unity.xr.hands`) | 1.9.0 | Hand tracking APIs and hand sample content. |
| XR Management / OpenXR / Meta OpenXR / Android XR OpenXR | 4.7.0 / 1.18.0 / 2.6.1 / 1.4.2 | XR runtime loader and vendor/platform integration. Device/runtime support is environment-dependent. |
| AR Foundation / Composition Layers / XR Core Utils | 6.6.2 / 2.6.1 / 2.6.0 | XR subsystem and composition-layer support required by the configured XR packages. |
| realvirtual Starter (`io.realvirtual.starter`, local package) | 6.3.6 | Industrial automation controller, drives, sensors, signals, transport simulation, and interfaces. |
| realvirtual package dependencies | See `package.json` | Unity Behavior, Burst, Cinemachine, Collections, Mathematics, Post Processing, Recorder, Splines, and TextMesh Pro. |

The XR Interaction Toolkit sample assets under `Assets/Samples/` retain their imported `3.5.1` folder version; they are samples and are separate from the project's direct `3.6.1` package declaration. realvirtual's `package.json` declares its dependency versions; Unity resolves the combined dependency graph into the lock file. Do not edit the generated lock file by hand to change package versions; update the manifest/package declaration through Unity Package Manager and let Unity resolve it.

## Key configuration and non-code files

| File/folder | Role |
|---|---|
| `Packages/manifest.json` | Direct Unity package dependencies for the project. |
| `Packages/packages-lock.json` | Resolved dependency graph generated by Unity Package Manager. |
| `Packages/io.realvirtual.starter/package.json` | Local package identity, version, dependency declarations, and sample registrations. |
| `ProjectSettings/` | Unity project-wide settings including editor version-associated settings, input, graphics, XR, and build configuration. |
| `Assets/Scenes/*.unity` | Serialized scene hierarchy and component references. Scene objects refer to script assets through their Unity `.meta` GUIDs. |
| `Assets/BlenderPneumaticControlElements/*.blend` | Editable Blender source models; Blender sidecar `.blend1` files are backups, not Unity runtime assets. |
| `Assets/StreamingAssets/` | Files copied through to player output for runtime access. |
| `Builds/` | Build and release output; not canonical source. |
| `.csproj`, `.slnx` | Unity/IDE-generated project/solution metadata; Unity regenerates project files. |

## Build and verification notes

- Open the repository root with Unity **6000.6.10f1** so Unity resolves packages and imports assets before compiling.
- `ProjectSettings/EditorBuildSettings.asset` configures `Assets/Scenes/SampleScene.unity` as the sole enabled player scene. `OpenConfiguredStartupScene` opens that configured scene once per editor session when a bundled sample scene was restored, and leaves dirty scenes untouched.
- Compile verification covers C# and assembly references; it does not exercise scene startup, XR hardware, HMI frame delivery, PLCSimUnity, Siemens runtime discovery, or PLC connectivity.
- Test the primary `SampleScene` in Play mode after package/asset import finishes. Check both the Unity Console and `Logs/Editor.log` for current-session failures; old log entries may remain after a fix.
- PLC-connected runtime requires the external Windows helper and configured Siemens virtual PLC. XR hand tracking requires a compatible active OpenXR runtime/device and enabled project features.
- The Windows release build is packaged by the `CreateWindowsReleaseZip` editor command; the resulting ZIP is intended for Google Drive distribution. The current in-app updater is still GitHub-based and must not be described as Drive-enabled until a public Drive link and version/checksum manifest are configured and the updater is migrated. Distribution/update status and user controls are described in `README.md` and `USER-MANUAL.md`.
