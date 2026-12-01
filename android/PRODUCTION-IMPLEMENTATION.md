# HVMC ChromeOS production implementation

Status: implementation foundation; **not production-ready**.

This document is the acceptance contract for the Android/ChromeOS client. The current debug build is an experimental integration build, not an official launcher, and must not be distributed to pupils.

## Target architecture

- Native Android APK based on the pinned Amethyst Android runtime.
- HVMC owns the launcher identity, onboarding, device authorization, account-pool lifecycle, approved content selection and update policy.
- Amethyst remains the Minecraft Java runtime/rendering layer. Do not fork or replace its authentication internals until the pinned source has been inspected and a narrow adapter can be tested.
- Support Android runtime devices only. ChromeOS devices without Android support are out of scope for this APK.

## Server contract (existing HVMC API)

Base URL: `https://accounts.hvmc.nl`.

1. Device authorization: `POST /v1/launcher/pc/register` with `clientId`, one-time `code`, and device name. Store returned `deviceToken` in Android Keystore-backed encrypted storage. Never log it or put it in ordinary preferences/files.
2. Device status: `GET /v1/launcher/pc/status?clientId=...` with `x-hvmc-client-id` and `x-hvmc-device-token`.
3. Device heartbeat: `POST /v1/launcher/pc/heartbeat` with device headers and OS/launcher versions.
4. Acquire a lease: `POST /v1/launcher/lease/acquire` with device headers and `clientId`. The response contains `leaseId`, `username`, `minecraftAccessToken`, `uuid`, `xuid`, and `accountName`.
5. Lease heartbeat: `POST /v1/launcher/lease/heartbeat` with device headers, `clientId`, and `leaseId`.
6. Release: `POST /v1/launcher/lease/release` with device headers, `clientId`, and `leaseId`.

The Windows/cross-platform implementation in `launcher-crossplatform/Services/AccountPoolClient.cs` is the protocol reference, not Android code to copy verbatim. Android secrets must be stored using Android Keystore and encrypted storage.

## Critical authentication integration

A successful lease response is not proof that Minecraft is logged in. The current branch implements a narrow adapter in `HvmcLaunchSession.java`. The build overlays it into the pinned Amethyst package and replaces the `MainActivity.runCraft()` call to `Tools.launchMinecraft()`. The adapter fills only the transient `MinecraftAccount` instance with the leased username, access token, UUID and XUID; it does not call `save()`. This still needs a compiled integration test and a real server-backed gameplay test proving Minecraft uses the leased identity and that no upstream code serializes or logs the access token.

The adapter also provisions the Java major version declared by the selected Minecraft metadata through Amethyst's `NewJREUtil` before account acquisition. For the current pack this should provision Java 25, but ARM64 and x86_64 runtime installation and launch still require device validation.
## Lifecycle and recovery requirements

- Start device heartbeat only after authorization; stop it when the app is closed.
- Acquire a lease immediately before launch; start lease heartbeat while the game runs.
- Release in a `finally`/lifecycle cleanup path on normal exit and user cancellation.
- Handle process death, Android activity recreation, suspend/resume and network loss. The server-side lease recovery/expiry remains the final safety net; client cleanup alone is insufficient.
- Never permit a second simultaneous lease from the same client unless the server explicitly supports it.
- Blocked/deleted devices must stop launch and show a clear school-safe message.

## Central content and update policy

Use only `GET /v1/launcher/releases/modpack/current` and the approved commit's `content-index.json`. Verify every downloaded Git blob SHA before atomic replacement. Do not track `main`, expose organization-specific pack selection, or overwrite user data outside the managed HVMC content directory. The current desktop implementation in `launcher-crossplatform/Services/ContentSyncService.cs` is the reference for approved-release resolution and Git blob verification.

Minecraft profile target currently documented by the repository: Minecraft 26.2, Fabric Loader 0.19.3, Java 25. The preview's Java 8 build component is not the Java 25 runtime. Confirm that the pinned Android runtime can provision and launch Java 25 on both supported ABIs before claiming compatibility.

## Production signing and distribution

- Use a dedicated HVMC release signing key stored only in GitHub Actions secrets.
- Never publish debug-signed APKs as production or use the debug key for updates.
- Keep LGPL-3.0 notices and corresponding source/relinking materials for modified Amethyst components.
- Publish APK and SHA-256 checksum as GitHub Release assets only after all release gates pass.
- Managed Google Play publication is a separate school-admin action; a GitHub asset does not automatically appear in Managed Google Play.

## Native HVMC home-screen milestone\n\nThe Android build now overlays `HvmcHomeActivity.java` and routes the post-storage-initialization flow to it. This is a native Android screen with HVMC branding, an authorization-status check, a refresh action and an Open Minecraft action. It keeps the existing Amethyst runtime and launch hook. For this milestone the Open Minecraft action opens Amethyst's existing launcher activity; therefore its settings and configuration UI are still accessible. This is not yet the final pupil-locked interface and must not be described as fully kiosk-restricted.\n\nThe build script supports `debug` and `release` variants. The new `.github/workflows/chromebook-release.yml` workflow requires the dedicated repository secrets `HVMC_KEYSTORE_BASE64`, `HVMC_KEYSTORE_PASSWORD`, and `HVMC_KEY_ALIAS`, verifies the APK signature, and uploads an artifact. Managed Google Play publication remains a school/admin upload step; the workflow does not publish to Google Play.\n\n## Release gates

- [x] Initial native HVMC home screen, icon and application ID.\n- [ ] Replace/hide the upstream Amethyst configuration UI with a pupil-locked HVMC flow.
- [ ] Keystore-backed device-token storage; no secrets in logs.
- [ ] Device registration, status, heartbeat and blocked-device handling.
- [ ] Account lease acquire/heartbeat/release and crash/recovery behaviour.
- [ ] Verified injection of the leased Minecraft identity into Amethyst.
- [ ] Approved central modpack sync with integrity checks and safe rollback.
- [ ] Java 25 runtime provisioning for Minecraft 26.2.
- [ ] Configure the three HVMC signing secrets and produce a signed release APK with reproducible build provenance.
- [ ] ARM64 Chromebook install + launch + gameplay test.
- [ ] x86_64 Chromebook install + launch + gameplay test.
- [ ] Keyboard, mouse/touchpad, fullscreen, renderer, audio, suspend/resume and managed deployment tests.

Until every gate is checked with recorded test evidence, the app remains preview-only.

## Implemented Android API adapter (initial slice)

`android/integration/AccountPoolClient.java` now provides the Android-native protocol slice:
- stable per-install client ID;
- device authorization using the existing 10-character code flow;
- device token encrypted with an Android Keystore AES-GCM key;
- status, device heartbeat, lease acquire, lease heartbeat and retrying lease release calls;
- lease credentials kept in an in-memory object and never serialized by this adapter.

`HvmcContentSync.java` resolves the centrally approved release, fetches the content index from its pinned commit SHA, validates each Git blob SHA-1, periodically rechecks managed files and removes only files listed in the previous HVMC manifest. It also checks for the required Fabric 0.19.3 / Minecraft 26.2 profile.

The build script overlays these classes, applies HVMC launcher icon assets and patches the Amethyst launch call. The wrapper provisions Java, synchronizes the approved pack, requests device authorization if needed, acquires a lease, injects the temporary account identity, sends device/lease heartbeats and releases the lease on normal exit. If consecutive heartbeats fail, the app terminates rather than letting Minecraft continue after the server-side lease may expire.

The network adapters are synchronous and must run on Amethyst's launch worker thread, not the Android main thread. Build, runtime, crash-recovery and real Chromebook validation are still required. This integration is not production-ready until those checks pass.