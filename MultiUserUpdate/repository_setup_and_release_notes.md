# Bottling Industry Digital Twin

An interactive Unity 6 (6000.6.10f1) + Siemens PLCSIM Advanced + WinCC Runtime digital twin of an automated bottling line, structured around the **ISA-95 5-tier model** (Student, Educator/SCADA, Professional/MES, Enterprise/ERP, Developer).

## Features

- **5-Tier Role Workspace Picker:** Choose your role at launch (`Student`, `Educator / SCADA`, `Professional / MES`, `Enterprise / ERP`, `Developer`). Tiers 1 & 2 connect to the current lab monitoring stack; Tiers 3–5 provide workspace shells ready for the standalone PostgreSQL backend.
- **Siemens PLCSIM Advanced Integration:** Connects via `PLCSimUnity` shared memory (`UnityPLCConnectBridge` + `RealVirtualPLCSimAdapter`) to drive `realvirtual.io` actuators and read sensors in real time.
- **Live WinCC Runtime HMI:** Renders live WinCC HMI screens onto a 3D panel inside Unity (`WinCCScreenReceiver`) with desktop mouse forwarding and XR support.
- **Desktop & XR Ready:** Built with Unity XR Interaction Toolkit 3.6.1 and OpenXR alongside full desktop navigation.
- **Independent Plant Animation & Scene Reset:** **Run Industry** plays the looping plant animation independently—clicking **Reset Scene** resets movable bottles and the camera view without stopping or rewinding the animation.

## Prerequisites

- **Unity Editor:** `6000.6.10f1`
- **OS:** Windows 10/11 (x64) for `PLCSimUnity`, WinCC Runtime shared memory, and the current `winsqlite3.dll` educator store
- **PLC Simulation:** Siemens TIA Portal + PLCSIM Advanced + `PLCSimUnity.exe` (placed in the project-root `PLCSimUnity/` folder)
- **HMI (Optional):** Siemens WinCC Runtime (`HmiRTm`)

## Recent Fixes & Updates

- **Fixed Role Picker UI (`SessionRoleSelectionView.cs`):** Removed nested `GUILayout.BeginArea()` calls inside `DrawRoleCard()` and moved the cached `roleCardStyle` field inside the class body, resolving both the unclickable/blank role cards and `error CS0116`.
- **Decoupled Reset Scene from Run Industry (`DesktopSceneNavigation.cs`):** Removed `StopIndustryAnimationPlayback()` and `ResetIndustryAnimationToFrameZero()` from `ResetSceneObjects()` so resetting scene objects and camera view no longer interrupts the running industry animation.
- **Architecture & Roadmap Updated:** Documented shared-memory boundaries between `UnityPLCConnectBridge` and `WinCCScreenReceiver`, plus the roadmap to move to a Docker + PostgreSQL + ASP.NET Core backend and `PLCSimUnity` v2 (Named Pipes + split MMFs).

## Project Structure

- `Assets/Script/` — PLC bridge, `realvirtual` adapter, WinCC HMI receiver, connectors, startup checks.
- `Assets/Scripts/` — Role picker, desktop navigation, dashboard, monitoring protocol, bottle placement.
- `Assets/Editor/` — Build automation (`CreateWindowsReleaseZip`, `CopyUnityPLCConnectOnBuild`).
- `Packages/io.realvirtual.starter/` — Local `realvirtual` Starter 6.3.6 automation package.
- `PROJECT-ARCHITECTURE.md` — Full architecture, API map, and 5-tier backend blueprint.
- `USER-MANUAL.md` — End-user instructions for running and navigating the Windows player.

## Running the Project

1. Open the repository root in **Unity 6000.6.10f1**.
2. Open `Assets/Scenes/SampleScene.unity`.
3. Press **Play**. Select a role from the **Bottling Industry Digital Twin** picker to enter your workspace.
4. For live PLC simulation, ensure **PLCSIM Advanced** is running with your target instance (default: `Project2`) and `PLCSimUnity.exe` is available. Run Unity with matching Windows privilege level if you encounter shared-memory `UnauthorizedAccessException`.