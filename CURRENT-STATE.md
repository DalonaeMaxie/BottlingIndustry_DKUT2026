# Project State for Developers

**Snapshot date:** 2026-12-23  
**Unity version:** 6000.6.10f1  
**Active branch:** `Local`  
**Latest revision inspected:** `11c586b` (2026-12-20; industry animation/reset behavior)

This file summarizes the checked-in Unity project and release setup at the snapshot date. It is an orientation document, not a substitute for validating the scene and external integrations in the target environment.

## At a glance

The project is a Unity digital twin of a bottling/production plant. The enabled player scene is `Assets/Scenes/SampleScene.unity`. The project combines project-owned PLC/HMI/interaction scripts, industrial assets, the local realvirtual Starter 6.3.6 package, and Unity XR packages. The intended distributable is a Windows x64 player ZIP; PLC-connected operation depends on separately installed Siemens software and a configured virtual PLC.

## Capabilities in the current project

- **Plant simulation:** realvirtual components and project conveyor behavior drive the production-line simulation. The desktop **Run Industry** control plays/restarts the looping plant animation; this visual animation is separate from PLC-driven operation.
- **PLC integration:** `UnityPLCConnectBridge` starts/manages the bundled PLCSimUnity helper, discovers/selects an instance, and exchanges mapped bit, byte, and float data through shared memory. `RealVirtualPLCSimAdapter` maps PLC data to realvirtual signals, and the startup/dashboard UI reports readiness and connection state.
- **HMI:** `WinCCScreenReceiver` displays the WinCC feed and forwards desktop and XR interactions when WinCC Runtime is available. Model-mounted `CADButtonInput` controls also route desktop/XR presses to their configured PLC input signals.
- **Desktop and XR interaction:** desktop camera/input controls and XR mode support; connector compatibility checks and cable deployment; bottle pickup/uprighting and reset behavior; plant, scene-object, and camera reset controls.
- **Small conveyor appearance:** the two `ConveyorSmall` assemblies receive runtime-generated food-grade blue polyurethane belt, brushed stainless-steel frame, and powder-coated drive finishes. This is a visual approximation, not a material certification or compliance claim.
- **Dashboard and settings:** progress/KPI and PLC-connection panels, saved display/input settings, performance-based settings recommendations, and locally persisted session/level progress.
- **Startup role routing:** `SessionRoleSelectionView` prompts for Student, Educator/SCADA, Professional/MES, Enterprise/ERP, or Developer on each launch. Student and Educator open their monitoring prototype panels; Professional, Enterprise, and Developer open explicitly labeled preview workspaces. This is navigation, not authentication or permission enforcement.
- **I/O tag browser:** desktop search/filter/rescan/export support for loaded-scene signal tags.
- **Windows release tooling:** the Unity editor command **Build > Package Windows Release ZIP** builds/packages a Windows x64 player, icon, user manual, and `Project2` demonstration content. Required PLCSimUnity runtime files are copied during Windows builds.

For user-facing controls and setup steps see [USER-MANUAL.md](USER-MANUAL.md). For the source map and runtime dependency flow see [PROJECT-ARCHITECTURE.md](PROJECT-ARCHITECTURE.md).

## Current delivery state and limitations

- A local release artifact exists at `Builds/Releases/BottlingIndustry_DKUT2026-New--1.0-Windows-x64-20261220-130824.zip`. Its presence confirms a package was generated, not that it has been smoke-tested on a clean machine or published.
- The Google Drive distribution URL in the README and manual is still a placeholder. Public distribution is therefore not ready until the owner supplies the link, configures access, and validates download/extract/launch.
- The in-app updater still targets GitHub Releases. It is **not** a Google Drive updater. A Drive version/checksum manifest and tested updater migration are outstanding; distribute updates manually until then.
- PLC operation requires Siemens PLCSIM Advanced, its required components, a running/configured virtual PLC, and a compatible PLCSimUnity helper. Those external services are not provided by a successful Unity build.
- HMI interaction requires a running, discoverable WinCC Runtime window. XR behavior requires supported hardware and an active/configured OpenXR runtime.
- A LAN educator-monitoring prototype is now present in `Assets/Script/EducatorMonitoringHost.cs`, `EducatorMonitoringProtocol.cs`, and `StudentMonitoringClient.cs`. The host accepts token-authenticated read-only telemetry, 640x360 HMI previews, configured PLC output tags, and student-submitted TIA archives; it stores session/tag/result/submission metadata in a host-local SQLite database and can export a ZIP containing a timestamped report plus the submitted archive.
- The educator checks default to `HMI_ErrorsActive == false` for 2 seconds and `Machine_Running == true` for 5 seconds. Each student must map those logical names to the correct PLC output byte/bit in the publisher panel. These mappings are not verified against a TIA tag export; without valid PLC tags the app must not be treated as grading the scenario. The HMI preview is read-only and the error-clear result is tag-based, not OCR.
- SQLite uses Windows' inbox `winsqlite3.dll` (Windows 10+), not a newly added NuGet/UPM package. The database is at `Application.persistentDataPath/EducatorMonitoring/educator-monitoring.db` (Unity resolves `persistentDataPath` under the user's Windows `AppData/LocalLow`); uploaded archives and exports are stored in that same persistent-data tree.
- The startup picker routes all five choices, but only Student and Educator have partial monitoring prototypes. Professional, Enterprise, and Developer are informational workspace previews, not their intended MES/ERP/authoring capabilities. Role choice is not authentication; group-scoped PLC routing, remote student scene/avatar replication, production order services, historical-session browsing, encrypted transport, and authenticated identities are not implemented. LAN monitoring uses a shared session token and plain TCP, so restrict it to a trusted lab LAN and do not use it as tamper-proof assessment evidence.
- [The role-tier document](bottling_app_role_tiers_documentation.md) lists the implemented routing separately from the target permission model. TIA project archives and verified per-scenario tag mappings/acceptance rules still need educator validation.
- `Project2` is demonstration content, not a production TIA Portal project. Users should maintain their own PLC project outside the app install folder.
- The latest commit concerns plant animation/reset behavior. Recheck **Run Industry** and **Reset Scene** together in Play Mode before treating reset behavior as verified.

## Developer entry points

| Area | Location |
|---|---|
| Main scene | `Assets/Scenes/SampleScene.unity` |
| PLC bridge, realvirtual adapter, startup checks | `Assets/Script/` |
| Educator monitoring host, SQLite store, TCP protocol | `Assets/Script/EducatorMonitoringHost.cs`, `EducatorMonitoringProtocol.cs` |
| Student telemetry publisher and TIA archive upload | `Assets/Script/StudentMonitoringClient.cs` |
| WinCC/HMI feed and input | `Assets/Script/WinCCScreenReceiver.cs` |
| Startup role selection and role-specific routing | `Assets/Scripts/SessionRoleSelectionView.cs` |
| Desktop navigation, dashboard, progress, settings, updater | `Assets/Scripts/` |
| Scene models, conveyor behavior, and industrial assets | `Assets/BlenderPneumaticControlElements/` |
| Editor import and release automation | `Assets/Editor/` |
| Unity package declarations and lock | `Packages/manifest.json`, `Packages/packages-lock.json` |
| Local realvirtual package | `Packages/io.realvirtual.starter/` |
| Build output | `Builds/` (generated output; not canonical source) |

## Validation and near-term priorities

1. Activate the Unity **6000.6.10f1** editor license and regenerate/import the project before validating the role selector. The generated IDE projects currently assign new `Assets/` scripts to `realvirtual.rendererfeatures`, causing unresolved references to `HomeDashboardView`/`DesktopSceneNavigation` and the existing PLC/HMI bridge types. Unity's actual `Assets/` assembly assignment must be refreshed; do not treat these stale-project errors as a verified Unity build. Then test all five startup choices, destination views, and Change role cleanup in Play Mode.
2. Configure and verify `HMI_ErrorsActive` and `Machine_Running` against the actual TIA/PLCSIM tag table; test that clearing and re-raising the error bit respectively completes and revokes the host check.
3. On two trusted Windows PCs, test TCP 47831 through Windows Firewall, host token/join, live HMI preview, stale roster state, SQLite rows, archive upload/SHA-256, and exported ZIP contents.
4. Exercise `SampleScene` in Play Mode, including animation/reset controls, startup/readiness UI, bottle and connector interactions, and supported desktop/XR behavior.
5. Before release, build and smoke-test the ZIP on a clean Windows environment, confirm third-party runtime redistribution permissions, publish the Drive link, and update the placeholder in the README/manual.
6. Keep automatic updating disabled or clearly GitHub-based until the Drive manifest and download/checksum flow are implemented and tested.

A successful compile or package build alone does not verify scene behavior, PLC/HMI services, XR hardware compatibility, or release installation.