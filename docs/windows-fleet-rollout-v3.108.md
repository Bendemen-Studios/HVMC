# HVMC Windows fleet rollout — v3.108

The account pool's approved launcher channel is the source of truth. Approve
v3.108 with downgrade disabled and verify:
```sh
curl -fsS https://accounts.hvmc.nl/v1/launcher/releases/launcher/current
```

Working v3.99 agents poll the channel every five minutes and install the
approved launcher after it closes. The v3.108 launcher installs its bundled
agent and registers it in the current user's Windows Run key. No setup,
new machine registration or account-pool database change is required.

## Recover machines with stopped or missing agents centrally

Use the repository's `deployment/windows/Repair-HVMC-v3.108.ps1` as a
user-context logon script in an existing authorized domain GPO or equivalent
Intune/RMM policy. Download it once from the reviewed repository commit and
distribute the script through your existing management system. Run in the
logged-on user's context, not SYSTEM. Do not disable your execution policy;
sign or approve the script under your normal policy. A scheduled user-context
policy can reach already logged-on users if your management system supports it.

This script repairs only the standard per-user install at
`%LOCALAPPDATA%\Bendemen\HVMC\App`. It validates the approved channel and a
pinned SHA-256 digest for the official v3.108 agent, preserves newer versions,
sets the standard per-user startup registry value, and starts the agent.
It does not close Minecraft, stop existing active agents, replace launcher
files directly, alter license data or install anything on machines without
the standard launcher. Repeated execution is safe; a live agent continues
its own update and a successful repair does not require the setup.

If a PC has no functional updater and is not enrolled in a device-management
system, the account pool cannot remotely start software on that PC. Portable
copies outside the standard location use their existing launcher update
mechanism and are not changed by this repair. Offline PCs must come online.

## Fleet verification (read-only, on the account-pool VPS)

```sh
sqlite3 -readonly /opt/hvmc-account-pool/data/hvmc-pool.db "
SELECT COALESCE(NULLIF(launcher_version,''),'unknown') AS version,
       COUNT(*) AS devices, MAX(last_seen_at) AS latest_heartbeat
FROM pcs WHERE COALESCE(deleted,0)=0
GROUP BY 1 ORDER BY 1;"
```

Heartbeat version is last reported, not proof of installation on an offline
PC. Compare the next heartbeat after updating. Do not revoke or recreate
registrations to trigger an update.
