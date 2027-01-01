# HVMC Android / Chromebook legacy integration

This directory contains the historical single-package Android/ChromeOS integration and local build scripts. They are retained for maintenance and migration reference; they are not the current release pipeline.

The former standalone Android release-candidate workflow and Chromebook preview CI job have been retired. For new Android and ChromeOS APKs (separate package identities), use [the Amethyst Java mobile integration](../amethyst/README.md) and `.github/workflows/mobile-release.yml`. It builds from an explicit version tag, not GitHub main, and validates signing, app identity and version before publishing release assets. Existing historical builds and source remain available. No automatic migration between different Android package IDs is implied.

The following describes the **legacy** implementation and its acceptance gates, not the current mobile release pipeline.

## Remaining production validation

The desktop HVMC client currently performs the following operations:

- Register the device with `POST /v1/launcher/pc/register` using a one-time 10-character code.
- Verify authorization with `GET /v1/launcher/pc/status`.
- Send a device heartbeat to `POST /v1/launcher/pc/heartbeat`.
- Acquire, heartbeat and release an account-pool lease through the `/v1/launcher/lease/*` endpoints.

The Android integration now implements device authorization with Android Keystore-backed token encryption, status/heartbeat calls, lease acquire/heartbeat/release, and a launch wrapper that injects the leased identity into the transient Amethyst account object. The approved modpack synchronizer resolves the release API's pinned source commit, verifies each Git blob SHA-1 and only removes files owned by its previous manifest. These changes still require compilation and real-device proof.

The Android client consumes the centrally approved modpack revision; it does not expose per-organization modpack choices or follow a mutable branch. Launcher package updates use Google Play's in-app update API; for school fleets, Managed Google Play is the authoritative distribution and silent-update channel. GitHub downloads are deliberately not installed directly by the app.

## Minecraft runtime

HVMC's current central pack targets Minecraft **26.2** with Fabric Loader **0.19.3**. Minecraft 26.2 requires Java 25. Amethyst has a Java runtime manager with Java 25 support; the Android APK does not bundle the Java 25 runtime. First-launch runtime setup and Chromebook graphics compatibility must be tested on actual devices.

The workflow obtains the upstream multi-architecture Java 8 component required by the upstream build. This build-time component is not a substitute for the Java 25 runtime required by Minecraft 26.2. Java 25 selection/provisioning still needs to be verified on supported Chromebooks.

## Chromebook compatibility

The Android package can only run on Chromebooks where Android apps are supported and permitted by the school's device policy. A device without the Android runtime cannot install this APK. ARM64 and x86_64 Chromebook testing remains mandatory; building an APK does not prove that every Chromebook GPU/renderer works.

## Production implementation contract

The detailed production architecture, exact account-pool API contract, Android token-storage requirements, Amethyst session-injection implementation, lifecycle rules and release gates are maintained in [PRODUCTION-IMPLEMENTATION.md](PRODUCTION-IMPLEMENTATION.md). This is the implementation contract; the preview remains non-production until every gate has test evidence.

## Production release requirements

- HVMC-branded icon, UI and package identity.
- Device registration and authorization integrated.
- Account-pool lease acquired and securely injected into the Amethyst account/session layer.
- Heartbeat and guaranteed release/recovery behaviour.
- Central approved modpack sync, pinned to the dashboard-approved commit SHA.
- Launcher updates through Google Play In-App Updates and Managed Google Play. School devices must install the same signed package from Managed Google Play; sideloaded debug builds cannot self-update.
- Release APK signed with a dedicated Bendemen/HVMC release key stored in GitHub Actions secrets; never use the debug key for production.
- LGPL compliance: retain upstream notices, provide the corresponding modified source and license, and provide required installation/relinking information.
- Real Chromebook tests on ARM64 and x86_64, including keyboard/mouse, fullscreen, renderer, audio, suspend/resume and managed installation.

## Build locally

Prerequisites: JDK 21, Android SDK/NDK prerequisites for the pinned upstream project, Git with submodule support, Python 3, Gradle dependencies, and the upstream `jre8-pojav` build artifact extracted into:

`$AMETHYST_DIR/app_pojavlauncher/src/main/assets/components/jre`

Then run:

```bash
bash android/build-hvmc-release.sh
```

The signed release-candidate files are written to `artifacts/android-release-candidate/`.

## Distribution to schools

The old standalone GitHub Actions pipeline is retired; use the local build only for maintenance, and the Amethyst mobile workflow for current release assets. It includes a Google Play update integration, but debug-signed preview builds cannot receive production Play updates and are not eligible for Managed Google Play production deployment. After production integration and testing, the same production-signed APK can be uploaded as a private Android app through Google Admin Console / Managed Google Play. A debug-signed preview must not be used for production updates.
