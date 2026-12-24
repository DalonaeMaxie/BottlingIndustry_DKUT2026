# Bottling Industry Digital Twin — User Manual

## 1. Starting the Application

1. Launch the **Bottling Industry Digital Twin** Windows executable (or press **Play** in Unity).
2. On startup, the **ISA-95 Role Picker** appears with five role cards:
   - **Student (`L0–L2` · LIVE):** Operate the bottling simulation, connect your local PLCSIM instance, map tags, and submit TIA Portal archives (`.zapXX` / `.zip`).
   - **Educator / SCADA (`L2` · LIVE):** Host a LAN lab session, monitor connected students, view read-only HMI previews, and export evidence reports.
   - **Professional / MES (`L3` · PREVIEW):** Preview workspace for work orders, OEE & Takt tracking, SMED changeovers, and allowlisted PLC setpoints.
   - **Enterprise / ERP (`L4` · PREVIEW):** Preview workspace for customer orders, BOM inventory, OTIF risk, and unit costing.
   - **Developer (`DEV` · PREVIEW):** Quick access to the **I/O Tag Browser**, **PLC Dashboard**, and **Reset Objects**.
3. Click the button inside any card to enter that workspace.

> You can switch roles at any time using the **Change role** button in the bottom-right role toolbar.

## 2. Controls & Navigation

### Desktop Mode
- **Orbit / Pan / Zoom:** Use the mouse to inspect the bottling line from any angle.
- **Run Industry:** Starts or restarts the looping plant animation on the bottling line.
- **Reset Scene:** Resets movable bottles and restores the desktop camera view. **Note:** Clicking **Reset Scene** does *not* stop or rewind the **Run Industry** animation.
- **Bottle Pickup:** Click a fallen bottle (or its **Pick up bottle** prompt) to stand it upright. Click and drag an upright bottle to reposition it.
- **WinCC HMI Interaction:** Click directly on the 3D HMI screen panel to send single clicks, double-clicks, or long presses to WinCC Runtime (keep WinCC Runtime open and unminimized).

### XR / VR Mode
- Toggle XR mode from the desktop navigation controls when a compatible OpenXR headset is connected.
- Point your controller at fallen bottles and press the trigger/select button to stand them upright, or interact with the WinCC HMI panel directly.

## 3. Connecting to Siemens PLCSIM Advanced

1. Start **PLCSIM Advanced** and ensure your virtual PLC instance (e.g., `Project2`) is powered on and in `RUN`.
2. Open the **PLC Dashboard** (from the Developer workspace or top dashboard controls) to select your instance and verify connection status.
3. If you see an *Access Denied* error in the logs, launch the app with the same Windows Administrator privilege level as `PLCSimUnity.exe`.

## 4. Troubleshooting

| Issue | What to Check |
| :--- | :--- |
| Role cards look blank or cannot be clicked | Ensure you are running the latest build containing the `SessionRoleSelectionView.cs` layout fix (no nested `BeginArea`). |
| HMI screen stays black or clicks miss | Confirm WinCC Runtime (`HmiRTm`) is open, not minimized, and running at the same privilege level as Unity. |
| PLC shows disconnected | Verify `PLCSimUnity.exe` is in the `PLCSimUnity/` folder next to the app and your PLCSIM Advanced instance is running. |