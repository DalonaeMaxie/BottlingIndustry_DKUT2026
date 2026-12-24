# Bottling Industry Digital Twin

## Download and install

Download the latest Windows app ZIP from the project's Google Drive distribution link: **[Google Drive download link — pending]**. Extract the complete archive to a folder you can write to, then run `BottlingProductionPlant.exe`. Do not use a repository source-code archive as the app installer. See [USER-MANUAL.md](USER-MANUAL.md) for requirements, controls, PLC setup, and troubleshooting.

## Project documentation

The app opens with a role picker for Student, Educator/SCADA, Professional/MES, Enterprise/ERP, or Developer. Student and Educator route to their monitoring prototype; the other tiers open preview workspaces, not production services or additional permissions. See the [role-tier specification](bottling_app_role_tiers_documentation.md) for the current boundaries. For developer-facing capabilities and validation status, see [CURRENT-STATE.md](CURRENT-STATE.md); for project architecture, see [PROJECT-ARCHITECTURE.md](PROJECT-ARCHITECTURE.md). Player operation is in the [user manual](USER-MANUAL.md).

## realvirtual I/O tag browser

In desktop mode, use **I/O Tags** on the top-left HUD to open a non-modal side panel while keeping the scene visible. Search by tag ID, PLC address, description, scene, or object path; filter PLC inputs and outputs; and copy tag IDs or mapped addresses while connecting components. Each row also shows whether the signal is connected. Use **Rescan** to refresh the loaded-scene signal list or **Export Excel** to save an `.xlsx` workbook under the app's persistent data folder. The dashboard, progress controls, and PLC connection panel remain available separately.

## Create and distribute a Windows release

1. In Unity Player Settings, set **Version** to a new numeric version greater than the previous build (for example, `1.1.0`). The standalone app's version and ZIP name use this value.
2. Select **Build > Package Windows Release ZIP**. The Windows x64 player and a versioned ZIP are created under `Builds\Releases`. The build embeds `Assets/Desktop_Icon.jpeg` as the executable's application icon and includes a copy of that artwork in the ZIP. The ZIP also contains the player, required runtime files, `USER-MANUAL.md`, and the `Project2` PLC demonstration folder; it excludes Unity project files and debug symbols.
3. Upload the ZIP to the project's Google Drive distribution location and set access so intended users can download it. Replace the pending Google Drive link above with the stable share link. Preserve the ZIP's generated filename.
4. Test the shared link in a private/incognito browser session, then download, extract, and launch the ZIP on a clean Windows install.

**Automatic updates are not yet migrated.** The current `GitHubReleaseUpdater` still queries the old GitHub release feed and downloads updates from GitHub. Do not treat it as Google Drive update support. To switch it safely, configure the public Drive link and a latest-version manifest containing the version, ZIP download reference, and SHA-256 checksum, then implement and test the Drive update flow before distributing a build that advertises automatic updates. Keep the Unity source repository private if it must remain non-public; Google Drive file sharing controls the app ZIP distribution separately.

Updates and manual installs require write access to the install folder, so users should extract the release ZIP to a folder they can write to rather than `Program Files`.

The build also copies only the required PLCSimUnity runtime executable/configuration and DLL dependencies. Confirm that you have permission to redistribute third-party runtime files before publishing a release.

## Source privacy

A public GitHub repository exposes every committed project file through its Code view; packaging the app or ignoring files does not hide committed source. If users must not access the Unity project, keep the source repository private and distribute only the app ZIP through the intended Google Drive sharing settings. The Windows player contains compiled assemblies and runtime data, which may be inspected with third-party tools, so never put credentials, private keys, or other secrets in project assets or build configuration.

## PLCSimUnity startup

`UnityPLCConnectBridge` searches for `PLCSimUnity.exe` beside the standalone app in `PLCSimUnity`, then in `UnityPLCConnect`, then in the app folder. The sample scene leaves its custom executable path empty, avoiding any developer-specific machine path.

Siemens PLCSIM Advanced and the target virtual PLC must be installed/configured and running for PLC-connected operation. The startup checklist reports the remaining connection checks. If Windows blocks the helper or shared-memory access, run the app and PLCSimUnity with matching privileges.
