# HVMC Java on Android, ChromeOS and iOS

The mobile Java runtime is derived from [Angel Aura Amethyst Android](https://github.com/AngelAuraMC/Amethyst-Android) at `b0c24f8b7646aeda6dba23bdbb1c71d778ef904f` and [Angel Aura Amethyst iOS](https://github.com/AngelAuraMC/Amethyst-iOS) at `f98c4133c72d39e06ceac42b57cc4477c52105fc`.
The overlay is applied to those source commits rather than distributing a second copy of the upstream repository. Upstream copyright and licence notices remain in the checkout. Any distribution of modified Amethyst binaries must be accompanied by the corresponding exact sources, overlay, build instructions and applicable upstream licence notices (including libraries and runtimes), in compliance with upstream LGPL/GPL and other licences. HVMC is not affiliated with Mojang or Angel Aura.

## Behaviour

- Chromebook Android runtime (ARC/Android apps enabled) and Android phone builds have distinct app IDs. The existing ChromeOS Linux AppImage remains a separate supported route.
- Existing device IDs and encrypted device tokens are reused only when the package identifier and signing identity match. A new device uses the school's existing single-use code or invitation link.
- The existing account-pool API verifies the device licence and lends an available, Microsoft-linked Java account scoped to the device's organisation. The learner does not receive a Microsoft password or refresh token. The access token is consumed by the Java runtime and not intentionally persisted. Untrusted Minecraft mods run in the same game process; a malicious mod may access game credentials. Only approved content should be used with pooled accounts.
- A heartbeat and watchdog stop the game process on revoked or expired sessions. Network loss stops the game after the watchdog grace period. The Android and ChromeOS APKs and iOS return the account when the JVM exits, without revoking the device licence. The separate Linux/ChromeOS launcher also renews the lease during game preparation and treats an expired lease as a session ending, not a blocked device. Server expiry handles unexpected termination; a genuine administrator revocation still denies access.
- Android checks the centrally approved release, downloads the exact newer matching APK once, verifies its SHA-256, package, version and signing certificate and uses the Android system installer. Preview builds cannot automatically install production APKs. In-place APK downgrades and silent installs are not supported by this updater; an authorised school-managed installation is required.
- iOS checks the approved version when its launcher opens. iOS does not silently install IPAs and its build requires a compatible JIT setup and valid signing/provisioning. The workflow produces a device preview for acceptance testing, not an App Store deployment.
- No account-pool database or organisation records are replaced by this source change. The existing mobile companion source remains for reference; the default mobile build workflow now targets Amethyst Java.

## Build and rollout

GitHub Actions workflow: **HVMC Amethyst Java – Android, ChromeOS and iOS**. A push builds previews; dispatch with the newly created HVMC release tag also builds previews. After testing real devices, a manual dispatch with `publish_verified_android=true` builds and uploads the Android and ChromeOS APKs with the existing HVMC production signing secrets. Do not select an untested release for schools. This deliberately does not publish an unsigned IPA as a production app.

Before distribution, test activation from a code and link; account-pool exhaustion; separate organisations; revocation while playing; dropped network; game close and account release; a same-version restart; upgrade from an existing signed app without losing the device registration; Java/Fabric modpack execution, input controls and performance on Chromebook x86_64, Android ARM64, and signed iOS device. Test any required JIT provisioning and signing separately. 
The overlays assert exact source anchors and fail if upstream has changed. A complete device build and real game execution must pass before treating this integration as production-ready. 
