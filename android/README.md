# HVMC Android / Chromebook client

## Current milestone: native HVMC home + signed-release pipeline foundation

The Android build workflow is configured to run on this integration branch and on pull requests targeting `main`. CI validation is in progress; the APK remains preview-only until the production release gates have evidence.

The standalone workflow builds the preview APK on changes to the Android client or this document. When this workflow is merged into `main`, the merge push will trigger the first build.

The Android build uses [AngelAuraMC/Amethyst-Android](https://github.com/AngelAuraMC/Amethyst-Android), pinned to commit `9423d6054115767b56de7ed0b83ed18fc1eba3c2`. This is an upstream source revision, not a moving branch dependency.

The workflow in `.github/workflows/chromebook-preview.yml` builds an Android debug APK and uploads it as a 14-day GitHub Actions artifact. The build overlays the HVMC Android account-pool adapter, lease-bound Minecraft session injection and approved modpack synchronizer onto the pinned Amethyst runtime. Branding and the production UI are still incomplete. The artifact includes the upstream LGPL-3.0 license, build provenance and SHA-256 checksum.

**This APK is an experimental integration build only. It is not an official HVMC launcher and must not be deployed to pupils or school devices.** The native home screen and production-signing workflow are implemented in source, but they still need a successful CI build and real Chromebook gameplay test.

## Why the preview is not production-ready

The desktop HVMC client currently performs the following operations:

- Register the device with `POST /v1/launcher/pc/register` using a one-time 10-character code.
- Verify authorization with `GET /v1/launcher/pc/status`.
- Send a device heartbeat to `POST /v1/launcher/pc/heartbeat`.
- Acquire, heartbeat and release an account-pool lease through the `/v1/launcher/lease/*` endpoints.

The Android integration now implements device authorization with Android Keystore-backed token encryption, status/heartbeat calls, lease acquire/heartbeat/release, and a launch wrapper that injects the leased identity into the transient Amethyst account object. The approved modpack synchronizer resolves the release API's pinned source commit, verifies each Git blob SHA-1 and only removes files owned by its previous manifest. These changes still require compilation and real-device proof.

The Android client consumes the centrally approved modpack revision; it does not expose per-organization modpack choices or follow a mutable branch.

## Minecraft runtime

HVMC's current central pack targets Minecraft **26.2** with Fabric Loader **0.19.3**. Minecraft 26.2 requires Java 25. Amethyst has a Java runtime manager with Java 25 support; the preview APK does not bundle the Java 25 runtime. First-launch runtime setup and Chromebook graphics compatibility must be tested on actual devices.

The workflow obtains the upstream multi-architecture Java 8 component required by the upstream build. This build-time component is not a substitute for the Java 25 runtime required by Minecraft 26.2. Java 25 selection/provisioning still needs to be verified on supported Chromebooks.

## Chromebook compatibility

The Android package can only run on Chromebooks where Android apps are supported and permitted by the school's device policy. A device without the Android runtime cannot install this APK. ARM64 and x86_64 Chromebook testing remains mandatory; building an APK does not prove that every Chromebook GPU/renderer works.

## Production implementation contract

The detailed production architecture, exact account-pool API contract, Android token-storage requirements, Amethyst session-injection implementation, lifecycle rules and release gates are maintained in [PRODUCTION-IMPLEMENTATION.md](PRODUCTION-IMPLEMENTATION.md). This is the implementation contract; the preview remains non-production until every gate has test evidence.

## Build variants and distribution\n\n- Debug preview: `bash android/build-hvmc-preview.sh` (debug signing; never deploy to pupils).\n- Signed release: `BUILD_VARIANT=release HVMC_KEYSTORE_PATH=... HVMC_KEYSTORE_PASSWORD=... HVMC_KEY_ALIAS=... bash android/build-hvmc-preview.sh`.\n- GitHub Actions release workflow: `.github/workflows/chromebook-release.yml`. It requires repository Actions secrets `HVMC_KEYSTORE_BASE64`, `HVMC_KEYSTORE_PASSWORD`, and `HVMC_KEY_ALIAS`. The workflow uploads a signed APK artifact; it does not automatically publish to Managed Google Play.\n- Distribution route A: signed APK as a GitHub Release asset for permitted manual installs.\n- Distribution route B: upload that same signed APK as a private app through Managed Google Play / Google Admin Console.\n\nThe signing key must be created and backed up securely by the repository owner. Never commit the keystore or share its password in chat.\n\n## Production release requirements

- HVMC-branded icon, native home screen and package identity (initial implementation present).\n- Pupil-safe mode that prevents access to Amethyst settings/account/profile/import screens (still outstanding).
- Device registration and authorization integrated.
- Account-pool lease acquired and securely injected into the Amethyst account/session layer.
- Heartbeat and guaranteed release/recovery behaviour.
- Central approved modpack sync, pinned to the dashboard-approved commit SHA.
- Launcher update enforcement using the dashboard-approved release channel.
- Release APK signed with a dedicated Bendemen/HVMC release key stored in GitHub Actions secrets; never use the debug key for production.
- LGPL compliance: retain upstream notices, provide the corresponding modified source and license, and provide required installation/relinking information.
- Real Chromebook tests on ARM64 and x86_64, including keyboard/mouse, fullscreen, renderer, audio, suspend/resume and managed installation.

## Build locally

Prerequisites: JDK 21, Android SDK/NDK prerequisites for the pinned upstream project, Git with submodule support, Python 3, Gradle dependencies, and the upstream `jre8-pojav` build artifact extracted into:

`$AMETHYST_DIR/app_pojavlauncher/src/main/assets/components/jre`

Then run:

```bash
bash android/build-hvmc-preview.sh
```

The preview files are written to `artifacts/chromebook-preview/`.

## Distribution to schools

The preview APK is not published as a GitHub Release asset. After production integration and testing, the same production-signed APK can be uploaded as a private Android app through Google Admin Console / Managed Google Play. A debug-signed preview must not be used for production updates.
