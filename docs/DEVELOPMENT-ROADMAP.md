# HVMC development and production roadmap

Last reviewed: 2026-12-01

This roadmap separates merged implementation, work still requiring integration, and production acceptance tests. A feature is not considered production-ready merely because its source code or CI workflow exists.

## Current repository state

- PR #25 (background launcher update agent): merged.
- PR #26 (self-hosted Linux runner workflow): merged.
- Self-hosted runner `HVMC-01` on node2 was reported active; `xvfb` was installed. A successful Actions run on that runner has not yet been evidenced.
- PR #24 (`feature/macos-auto-updater`): open and reported by GitHub as not mergeable. It contains cross-platform updater work and the Chromebook Android client/release workflow. It must be reconciled with current `main`, validated, and reviewed before merging.
- The Android production contract explicitly labels the Chromebook client as not production-ready and lists outstanding release gates.

## P0 — Establish a trustworthy CI baseline

- [ ] Trigger `HVMC Quality Checks` on `main`; verify `server-syntax` and `server-tests` execute on runner `HVMC-01`.
- [ ] Trigger `Cross-platform launcher CI`; verify the Linux x64 build and Xvfb smoke test execute on `HVMC-01`.
- [ ] Verify Windows and macOS jobs still use GitHub-hosted runners and complete successfully.
- [ ] Record the workflow run URLs, job outcomes, and runner names here.
- [ ] Ensure the self-hosted runner is not exposed to untrusted pull-request code. Keep fork PR workflows on GitHub-hosted runners or require explicit approval before self-hosted execution.
- [ ] Add/confirm cleanup and disk-space monitoring for runner workspaces and artifacts on node2.

## P1 — Reconcile and validate PR #24

PR: https://github.com/Bendemen-Studios/HVMC/pull/24

- [ ] Rebase or recreate the changes against the latest `main`; resolve the GitHub merge conflict state without force-pushing over newer work.
- [ ] Review the macOS updater: app-bundle discovery, staged replacement, permissions, rollback, relaunch, and checksum validation.
- [ ] Review Linux ARM64 archive naming and ensure release asset names exactly match updater expectations.
- [ ] Review Windows updater rollback and generated PowerShell syntax.
- [ ] Ensure the release workflow only publishes complete, validated assets and checksums.
- [ ] Fix documentation formatting and contradictory status statements introduced by the branch.
- [ ] Run .NET builds/tests and all platform CI checks; do not merge on a partial green result.
- [ ] Keep signing limitations explicit: macOS ad-hoc signing is not Developer ID/notarization; Windows self-signed certificates do not establish SmartScreen reputation.

## P1 — Desktop launcher and release lifecycle

- [ ] Test approved-release selection from the account service; the launcher must not follow arbitrary branches or unapproved GitHub releases.
- [ ] Test upgrade, same-version no-op, and downgrade on Windows, macOS Intel/Apple Silicon, Linux x64, and Linux ARM64 where supported.
- [ ] Verify SHA-256 checksum validation before replacement on every platform.
- [ ] Test locked files, insufficient permissions, interrupted downloads, corrupt archives, rollback, and relaunch.
- [ ] Verify the release workflow produces the exact filenames expected by each updater.
- [ ] Verify the version chooser lists the latest five releases and supports searching/selecting older approved versions, if that UI is still part of the current product scope.
- [ ] Verify modpack selection is pinned to the centrally approved release and does not update mods independently of administrator approval.

## P1 — Account pool and administration

- [ ] Test organization-to-account-pool assignment and authorization boundaries.
- [ ] Test device registration, approval, revocation, and blocked-device behavior.
- [ ] Test lease acquire, heartbeat, release, timeout, and recovery after client crash or network loss.
- [ ] Test switching between PCs without stale or duplicated leases and unwanted logouts.
- [ ] Verify the intended 12-hour session behavior against server-side expiry and security requirements.
- [ ] Verify account display-name editing, filtering, and organization management in the admin dashboard.
- [ ] Test password reset, 2FA, email delivery, and admin permissions.
- [ ] Add automated tests for concurrent lease requests and expired sessions.

## P1 — Chromebook / Android school client

The Android production contract currently says the app is not production-ready.

- [ ] Resolve PR #24 and obtain a repeatable successful debug build first.
- [ ] Finish the pupil-locked HVMC home screen; prevent access to upstream Amethyst settings/profile/import surfaces where required by the school policy.
- [ ] Verify device token encryption with Android Keystore and confirm secrets never enter logs, backups, or ordinary preferences.
- [ ] Verify device registration, status, heartbeat, revocation, and blocked-device messaging.
- [ ] Prove that the leased Minecraft identity is injected into the transient Amethyst session and is not persisted or logged.
- [ ] Verify lease heartbeat/release and recovery on activity recreation, suspend/resume, process death, cancellation, and network loss.
- [ ] Verify approved modpack synchronization, Git blob integrity checks, atomic replacement, and rollback.
- [ ] Confirm Java 25 provisioning for the target Minecraft version on both supported ABIs.
- [ ] Configure release signing secrets in GitHub Actions; never commit keystores or passwords.
- [ ] Produce and verify a signed release APK and checksum.
- [ ] Test install, launch, gameplay, keyboard/mouse, fullscreen, graphics, audio, suspend/resume on ARM64 and x86_64 Chromebooks.
- [ ] Validate Managed Google Play deployment with a school administrator. A GitHub Actions artifact is not a Managed Google Play publication.

## P2 — Documentation and school rollout

- [ ] Update README and ChromeOS docs so platform status matches tested reality.
- [ ] Clearly separate preview, beta, and production downloads.
- [ ] Document supported Chromebook requirements and known graphics/runtime limitations.
- [ ] Write school administrator instructions for device enrollment, account-pool assignment, release approval, and emergency revocation.
- [ ] Run a controlled pilot at one organization before wider deployment.
- [ ] Collect test evidence and sign-off for each production release.

## Definition of done for a production release

A release is ready only when:
1. All required CI jobs pass on the intended runners.
2. Every distributed asset exists, matches the updater's expected filename, and passes checksum/signature validation as applicable.
3. Upgrade, downgrade, rollback, and interrupted-update tests pass on each claimed platform.
4. Account leases and device authorization pass lifecycle and security tests.
5. Chromebook production gates pass on real supported devices, if ChromeOS is included in the release.
6. Documentation accurately describes what has and has not been tested.

## Immediate next actions

1. Run the two CI workflows on `main` and record whether `HVMC-01` receives the jobs.
2. Reconcile PR #24 with `main` and review its 12 changed files.
3. Keep the Chromebook APK preview-only until its production gates have recorded test evidence.
