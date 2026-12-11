# Bottling Industry Digital Twin - User Manual

## Download

1. Open the repository's **Releases** page on GitHub.
2. Under the latest release, download the `BottlingProductionPlant-...-Windows-x64-....zip` file from **Assets**. Do not select **Source code** or **Download ZIP** from the repository's Code menu; those are not app installers.
3. Extract the entire ZIP to a folder you can write to, for example `Documents\BottlingProductionPlant`. Keep the extracted files together.
4. Double-click `BottlingProductionPlant.exe` to launch the app. Do not run it from inside the ZIP.

Windows may show a SmartScreen warning if the app is not signed with a certificate Windows trusts. Only continue if you obtained the ZIP from the project's official GitHub Releases page and trust its publisher.

## Requirements

- 64-bit Windows 10 or Windows 11 PC.
- Siemens PLCSIM Advanced and its required components, installed and licensed separately, for PLC-connected operation.
- Access to a virtual PLC instance configured for your own TIA Portal project.

**TIA Portal demonstration project:** Any TIA Portal project file supplied with a release is for demonstration only. Its contents may be revised with app updates; do not use it as your production project. Create and maintain your own TIA Portal project, configure it for your PLC and PLCSIM Advanced installation, and keep it outside the app's installation folder. Back up your project before updating the app.

The release ZIP includes the app's required PLCSimUnity helper files. Siemens PLCSIM Advanced itself is not included. Install and configure it using its authorized installer and documentation. Redistribution of third-party helper/runtime files must comply with their respective licenses.

## Start a simulation

1. Start the app. On desktop, open the dashboard's **PLC Connection** button to see helper, shared-memory, and PLC status.
2. The app starts its bundled `PLCSimUnity.exe` helper in the background. Use **Running instances** in the PLC Connection popup to select an available instance, then choose **Apply instance and reconnect**. If the helper does not expose an instance list, enter the exact instance name manually. The popup also previews the WinCC screen feed and indicates whether live frames are arriving.
3. Confirm your virtual CPU is powered on and in **RUN**. The app-launched helper's control-center and telemetry windows are hidden; a helper you started separately is not managed or hidden by the app.
4. For VR, the existing startup panel still checks PLC readiness before starting. Desktop can enter the scene without a PLC connection; PLC-connected operation requires the Siemens service and virtual PLC to be available.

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
| Upright a fallen bottle | Click **Pick up bottle** above it, or click the bottle |
| Move an upright bottle | Left-click and drag |
| Reset movable objects and camera | **Reset Scene** button |
| Reset camera only | R |
| Toggle fullscreen | F or the **Fullscreen** button |
| Show or hide help | H or the **Help** button |
| Close settings / return from fullscreen | Esc |

To connect components, click a connector endpoint, then click the compatible endpoint. The connector snaps into place; clicking either end of a connected pair disconnects it. In VR, select one endpoint and then select the compatible endpoint. The app checks connector standard, keying, gender, and occupancy before connecting; incompatible attempts display feedback. Selecting a cable connector deploys its cable from the rack.

In VR, fallen bottles show a **PICK UP BOTTLE** prompt above them; select that prompt or grab the bottle to turn it upright. The **Reset Scene** button restores movable objects to their starting positions and resets the desktop camera; **R** resets only the camera.

Use the top-right **Settings** button to adjust display mode and size, graphics quality, frame rate, and camera controls. Settings are saved on this Windows account. Close the app with its window close button or **Alt+F4**.

## Get a later release

The Windows app checks the project's public GitHub Releases page when it starts. If a newer published version is available, an update prompt appears. Choose **Download and install** to download the release ZIP and verify its SHA-256 digest before installing. The app closes while Windows PowerShell installs the update, then restarts automatically. You can choose **Later** to keep using the current version and be prompted again the next time the app starts.

Install the app in a folder your Windows account can write to, such as a folder under `Documents`; automatic updates may fail in protected locations such as `Program Files`. Keep the app folder together, and do not move or rename it while an update is being installed. The updater only works for builds that include the updater and for releases published with a matching version tag and ZIP asset. Apps installed before the updater was included must first be replaced manually. If an update cannot be installed, download the latest ZIP from GitHub Releases, extract it to a new folder, and launch the updated executable.

## Troubleshooting

- **A startup check is red:** Follow the diagnostic hint displayed on the panel. Check that PLCSimUnity is running and connected, and that the configured virtual CPU is in RUN.
- **The app or helper is blocked:** Confirm the ZIP came from the official release page. Windows may require you to approve the publisher or use an administrator account according to your organization's policy.
- **The screen is blank or performance is poor:** Open **Settings** and choose a lower graphics quality or display resolution.
- **The taskbar still shows an old icon:** Close the app, unpin the old shortcut, launch the new build, and pin the new shortcut.
- **More help:** Open an issue in the project's GitHub Issues page and include the app version and the startup-check message. Do not attach credentials, license keys, or private PLC configuration.

## Privacy and release contents

The release ZIP contains the built Windows player, its runtime data and required runtime dependencies, and this manual. It does not contain the Unity Editor project, scenes as editable project files, source-control metadata, or the developer's local Unity cache. Unity's compiled managed assemblies and application data are part of the player and may be inspectable with third-party tools; a build cannot guarantee that all implementation details are secret. Do not put passwords, API keys, private certificates, or other secrets in Unity assets or application configuration.
