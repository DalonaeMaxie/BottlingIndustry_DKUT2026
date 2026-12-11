# Bottling Industry Digital Twin

## Download and install

Download the latest `BottlingProductionPlant-...-Windows-x64-....zip` from the GitHub repository's **Releases > Assets**. Extract the complete archive to a folder, then run `BottlingProductionPlant.exe`. Do not download the repository's **Source code** ZIP as an app installer. See [USER-MANUAL.md](USER-MANUAL.md) for requirements, controls, PLC setup, and troubleshooting.

## Create a Windows release and enable updates

1. In Unity Player Settings, set **Version** to a new numeric version greater than the last release (for example, `1.1.0`). The standalone app's version and release ZIP name use this value.
2. Select **Build > Package Windows Release ZIP**. The Windows x64 player and a versioned ZIP are created under `Builds`. The ZIP contains the player, required runtime files, `USER-MANUAL.md`, and the updater script included with the player. It excludes Unity project files and debug symbols.
3. Create a **published, non-prerelease GitHub Release** in the public build repository `DalonaeMaxie/BottlingIndustry`, using tag `v<version>` (for example, `v1.1.0`). Upload the matching `BottlingProductionPlant-<version>-Windows-x64-....zip` from `Builds\Releases` as a release asset. Do not rename the asset. GitHub must report the asset's SHA-256 digest in its Releases API response; the updater refuses to install an asset without a valid digest.
4. After publishing, install and launch the new player once to verify the release. On Windows app launch, the player checks the latest published release. If a newer version is available, users are prompted to download and install it. The updater verifies the GitHub asset digest, asks Windows PowerShell to install the files after the app closes, and restarts the app.

The updater checks releases from the public build-only repository `DalonaeMaxie/BottlingIndustry`; keep the Unity source repository private. A first release must be published before any update can be detected; apps built before the updater was added must first be replaced manually. Updates require write access to the install folder, so users should extract the release ZIP to a folder they can write to rather than `Program Files`.

The build also copies only the required PLCSimUnity runtime executable/configuration and DLL dependencies. Confirm that you have permission to redistribute third-party runtime files before publishing a release.

## Public repository and privacy

A public GitHub repository exposes every committed project file through its Code view; packaging the app or ignoring files does not hide committed source. If users must not access the Unity project, keep the source repository private and use a separate public distribution repository containing only the user manual and links/downloadable release assets. The Windows player contains compiled assemblies and runtime data, which may be inspected with third-party tools, so never put credentials, private keys, or other secrets in project assets or build configuration.

## PLCSimUnity startup

`UnityPLCConnectBridge` searches for `PLCSimUnity.exe` beside the standalone app in `PLCSimUnity`, then in `UnityPLCConnect`, then in the app folder. The sample scene leaves its custom executable path empty, avoiding any developer-specific machine path.

Siemens PLCSIM Advanced and the target virtual PLC must be installed/configured and running for PLC-connected operation. The startup checklist reports the remaining connection checks. If Windows blocks the helper or shared-memory access, run the app and PLCSimUnity with matching privileges.
