# Bottling Industry Digital Twin - User Manual

## Download

1. Download the latest Windows app ZIP from the project's Google Drive distribution link: **[Google Drive download link — pending]**. The Drive file must be shared with you by the project owner; repository source-code downloads are not app installers.
2. Extract the entire ZIP to a folder you can write to, for example `Documents\BottlingProductionPlant`. Keep the extracted files together.
3. Double-click `BottlingProductionPlant.exe` to launch the app. Do not run it from inside the ZIP.

Windows may show a SmartScreen warning if the app is not signed with a certificate Windows trusts. Only continue if the Google Drive file came from the project owner and you trust its publisher.

## Requirements

- 64-bit Windows 10 or Windows 11 PC.
- Siemens PLCSIM Advanced and its required components, installed and licensed separately, for PLC-connected operation.
- Access to a virtual PLC instance configured for your own TIA Portal project.

**TIA Portal demonstration project:** Any TIA Portal project file supplied with a release is for demonstration only. Its contents may be revised with app updates; do not use it as your production project. Create and maintain your own TIA Portal project, configure it for your PLC and PLCSIM Advanced installation, and keep it outside the app's installation folder. Back up your project before updating the app.

The release ZIP includes the app's required PLCSimUnity helper files. Siemens PLCSIM Advanced itself is not included. Install and configure it using its authorized installer and documentation. Redistribution of third-party helper/runtime files must comply with their respective licenses.

## Choose a role and start

1. Each launch opens the role picker. Choose **Student** to enter the plant scene and open the student PLC publisher, or **Educator / SCADA** to open the LAN host monitor. Professional/MES, Enterprise/ERP, and Developer open informative workspace previews; their order, recipe, ERP, and application-authoring services are not implemented.
2. Student setup: enter the educator host address/token if joining a lab session, and configure PLC output tag mappings from the verified TIA tag table. On desktop, the **PLC Connection** dashboard control shows helper, shared-memory, and PLC status. The app starts its bundled `PLCSimUnity.exe` helper in the background.
3. Use **Running instances** in the PLC Connection popup to select an available instance, then choose **Apply instance and reconnect**. If the helper does not expose an instance list, enter the exact instance name manually. The popup previews the WinCC screen feed and indicates whether live frames are arriving.
4. Confirm your virtual CPU is powered on and in **RUN**. The app-launched helper's control-center and telemetry windows are hidden; a helper you started separately is not managed or hidden by the app. Desktop can enter the scene without a PLC connection; PLC-connected operation requires the Siemens service and virtual PLC to be available.
5. Use **Change role** in the top-right badge to stop the active student publisher or educator host and return to the role picker. Role selection is navigation only: it is not sign-in and does not enforce role permissions. See [the role-tier specification](bottling_app_role_tiers_documentation.md).

If the helper cannot access shared memory, run the app and PLCSimUnity at the same Windows privilege level. Only try **Run as administrator** for both if normal launch does not work. If an instance cannot be selected, confirm it is running in PLCSIM Advanced and refresh/reopen the PLC Connection popup.

## Desktop controls

| Action | Control |
|---|---|
| Orbit the view | Hold and drag the right mouse button |
| Pan the view | Hold and drag the middle mouse button |
| Zoom | Mouse wheel |
| Move around | W/A/S/D or arrow keys |
| Move vertically | Q down, E up |
| Move faster | Hold Shift |
| Play or restart the production-plant animation | **Run Industry** button in the top-right scene toolbar |
| Upright a fallen bottle | Click **Pick up bottle** above it, or click the bottle |
| Move an upright bottle | Left-click and drag |
| Reset movable objects, scene bottles, camera, and stop/rewind the plant animation | **Reset Scene** button |
| Reset camera only | R |
| Toggle fullscreen | F or the **Fullscreen** button |
| Show or hide help | H or the **Help** button |
| Close settings / return from fullscreen | Esc |
| Switch between desktop and VR camera modes | On-screen mode button or F8; in VR, press X on the left controller |

**Run Industry** starts the production-plant animation and loops it continuously; clicking the button again restarts it. This visual animation is separate from PLC-connected operation: connecting to the PLC and running the virtual CPU are still required for PLC-driven simulation.

Click the physical pushbutton caps on the panel model to send their configured PLC input pulse (the sample stop pushbutton sends its pulse for 0.5 seconds). In VR, point a controller at a physical pushbutton and squeeze the trigger. These model buttons are separate from the WinCC screen; the virtual PLC must be connected and the button's input tag must be configured for PLC logic to respond.

To operate the WinCC screen in VR, point either controller at the 3D HMI display and squeeze its trigger; releasing the trigger releases the press. On Windows, WinCC Runtime must be running and its window available for input forwarding.

To connect components, click a connector endpoint, then click the compatible endpoint. The connector snaps into place; clicking either end of a connected pair disconnects it. In VR, select one endpoint and then select the compatible endpoint. The app checks connector standard, keying, gender, and occupancy before connecting; incompatible attempts display feedback. Selecting a cable connector deploys its cable from the rack.

In VR, fallen bottles show a **PICK UP BOTTLE** prompt above them; select that prompt or grab the bottle to turn it upright. The desktop **Reset Scene** button stops the plant animation and returns it to its first frame, restores movable objects and all production-line bottles to their starting positions, then resets the desktop camera; **R** resets only the camera.

Use the top-right **Settings** button to adjust display mode and size, graphics quality, frame rate, and camera controls. Settings are saved on this Windows account. Close the app with its window close button or **Alt+F4**.

## Educator LAN monitoring prototype

This prototype lets an educator monitor student PLC output tags and read-only HMI previews on a trusted local network. It does not remotely execute PLC code, control a student's PLC/HMI, or synchronize student scenes. The educator PC and student PCs must be on the same reachable private LAN; the educator starts the host first, and each student joins that specific host session using its LAN address and session token.

1. **Educator starts and shares the session:** On the educator PC, choose **Educator / SCADA** at startup, then click **Start LAN Host**. Share the displayed session token with the class using a trusted channel. Also share the educator PC's LAN IPv4 address (find it in Windows Settings or `ipconfig`) and the TCP port, **47831** by default. Allow that port through Windows Firewall only on the private lab network. Keep the host panel open to see the token; the session token changes when a new host session starts.
2. **Students join the same session:** On each student PC, choose **Student** at startup. In **Student Session Publisher**, enter the educator's LAN address, port, shared session token, a unique student ID, and a display name; click **Join / Send Monitoring**. Do not enter `127.0.0.1` unless the host and student are the same computer. A host connection failure usually means the address/token/port is wrong, the host has not started, or Windows Firewall/network isolation is blocking TCP 47831.
3. **Configure verified PLC tags:** On each student PC, configure each symbolic tag to the output byte/bit from that student's verified TIA tag table. Configure `HMI_ErrorsActive` and `Machine_Running` specifically; the educator checks these signals to report cleared HMI errors and a running machine. The mapping panel is under **Configure PLC tag mapping**.
4. **Monitor and submit:** Keep PLCSimUnity connected and the virtual CPU in RUN. The student publisher sends configured tag values and a 640x360 read-only HMI preview about once per second. The educator roster shows the latest connection/status and preview. A PLC boolean must represent whether HMI errors remain active; the preview itself is not analyzed, so a blank error panel does not automatically pass the check. Students can submit their own `.zap*` or `.zip` TIA archive (up to 2 GB); the educator can export a ZIP with session evidence, elapsed time, latest tag values, archive hash, and submitted archive.

Host data is stored under Unity's `Application.persistentDataPath/EducatorMonitoring` folder: SQLite database `educator-monitoring.db`, plus received archives and exports. The app uses Windows' inbox SQLite library. Progress is based on client-reported telemetry and is not tamper-proof evidence. The shared token travels over unencrypted TCP; use only on a trusted, firewalled lab LAN. The host/student choices are monitoring modes only, not application roles or secure sign-in. Professional (MES), Enterprise (ERP), and Developer application tiers—including order management, recipe dispatch, and tier-specific permission enforcement—are specified but not implemented. Verify tag mappings and behavior against the actual TIA project before assessment use. See the [role-tier specification](bottling_app_role_tiers_documentation.md) for per-tier status and target permissions.

## Get a later release

Google Drive is the intended source for app ZIP downloads. The in-app updater has **not yet been switched**: the current implementation still checks GitHub Releases and would download updates from GitHub. Until a Drive-based version check and download have been configured and tested, get new versions manually from the project owner's Google Drive link above, close the app, extract the new ZIP to a writable folder, and launch the new executable. The Drive-based in-app update feature is pending the public Drive link and version/checksum manifest.

Keep the app in a folder your Windows account can write to, such as a folder under `Documents`; installing under `Program Files` can prevent updates or replacement. Keep the extracted files together and do not run the app from inside the ZIP.

## Troubleshooting

- **A startup check is red:** Follow the diagnostic hint displayed on the panel. Check that PLCSimUnity is running and connected, and that the configured virtual CPU is in RUN.
- **The app or helper is blocked:** Confirm the ZIP came from the project owner's Google Drive link. Windows may require you to approve the publisher or use an administrator account according to your organization's policy.
- **The screen is blank or performance is poor:** Open **Settings** and choose a lower graphics quality or display resolution.
- **The taskbar still shows an old icon:** Close the app, unpin the old shortcut, launch the new build, and pin the new shortcut.
- **More help:** Open an issue in the project's GitHub Issues page and include the app version and the startup-check message. Do not attach credentials, license keys, or private PLC configuration.

## Project and developer reference

This manual covers the Windows player. Developers working with the Unity source can use the [project architecture and source guide](PROJECT-ARCHITECTURE.md) for the repository tree, script/class responsibilities, key function map, Unity and realvirtual dependencies, and PLC/HMI/XR runtime flow. Open the project with the Unity version recorded in `ProjectSettings/ProjectVersion.txt`; the guide also explains which repository folders are Unity samples, vendor package code, and generated working data.

## Privacy and release contents

The release ZIP contains the built Windows player (with the desktop application icon embedded in the executable), a copy of the desktop icon artwork, its runtime data and required runtime dependencies, this manual, and the Project2 PLC demonstration project folder. It does not contain the Unity Editor project, scenes as editable project files, source-control metadata, or the developer's local Unity cache. Unity's compiled managed assemblies and application data are part of the player and may be inspectable with third-party tools; a build cannot guarantee that all implementation details are secret. Do not put passwords, API keys, private certificates, or other secrets in Unity assets or application configuration.
