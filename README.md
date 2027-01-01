# HVMC School Launcher

HVMC is the school Minecraft launcher and account-pool client.

### About the Launcher

The **HVMC Launcher** is a dedicated Minecraft launcher designed for **schools, care organizations, youth organizations, and other organizations that need to provide Minecraft access across a large number of PCs**.

Instead of requiring every computer to be configured manually with separate Minecraft accounts and installations, the HVMC Launcher provides a centralized and controlled solution. This makes it easier for organizations to manage Minecraft access across classrooms, activity rooms, gaming spaces, and shared computers.

## Built for Organizations

The launcher is designed with environments in mind where many different users may use the same computers. Organizations can manage a pool of Minecraft accounts and allow authorized PCs to temporarily use an available account when Minecraft is started.

This makes the HVMC Launcher particularly suitable for:

- Schools and educational institutions
- Care and youth organizations
- Community and activity centers
- Gaming and esports facilities
- Other organizations managing multiple shared PCs

## Kid-Proof by Design

The HVMC Launcher is designed to be **kid-proof** and simple to use.

The goal is to minimize the number of things a child or end user needs to configure themselves. Account management, authentication, and technical configuration are handled by the launcher and the organization's account infrastructure.

This helps prevent accidental configuration changes and makes the launcher suitable for environments where children or other non-technical users operate the PCs.

## Automatic Updates

The HVMC Launcher is built to **update itself automatically**.

When a new launcher version is released, the launcher can detect the update and install it without requiring administrators to manually update every individual computer.

This allows organizations to keep large numbers of PCs up to date while significantly reducing maintenance work for IT staff and administrators.

## Centralized Account Management

The HVMC ecosystem can provide a centralized Minecraft account pool for organizations.

Instead of permanently assigning a Minecraft account to every individual PC, accounts can be temporarily assigned to authorized computers when needed. Once the session is finished, the account can be released and made available to another authorized PC.

This makes it possible to use a smaller pool of Minecraft accounts across a larger number of shared computers.

## Designed for Shared Computers

The HVMC Launcher is designed specifically for environments where Minecraft PCs are shared between multiple users.

Minecraft accounts are managed centrally by Bendemen Studios through the HVMC account infrastructure. Organizations do not need to purchase, configure, or manually manage a separate Minecraft account for every individual PC.

Authorized PCs can request an available Minecraft account when Minecraft is launched. The account is temporarily assigned to that PC for the duration of the session and is automatically released when it is no longer in use.

This allows organizations to operate a larger number of shared Minecraft PCs while keeping the account management centralized and reducing the administrative workload for schools, care organizations, and other organizations.

The organization remains responsible for its PCs and authorized users, while Bendemen Studios manages the Minecraft account pool and the associated account infrastructure.

## Platform support

- Windows x64
- macOS Intel and Apple Silicon
- Linux x64
- ChromeOS x86_64 via Linux/Crostini (Java launcher with update agent)
- Separate ChromeOS APK, Android APK and iOS/iPadOS companion apps (native builds pending)

See [Amethyst Java mobile integration](amethyst/README.md) and [ChromeOS and mobile distribution](docs/chromeos.md). Android and Chromebook APKs and the iOS device preview now build from pinned Amethyst source with HVMC device licensing, account leases and platform-specific update checks. The ChromeOS Linux AppImage remains supported. Native builds and school device acceptance tests are required before production rollout.

### Want to use the software for your organisation?

Mail then to info@bendemen.nl
- (The launcher is currently only available in the dutch language we are working on english language see Launcher Features)

### (Upcoming) Features

**Launcher OS Compat**
- ✅ Windows Launcher
- ✅ Linux Launcher
- ✅ Apple Launcher
- ⭕ ChromeOS APK (requires production signing and device tests)
- ⭕ Android and iOS native companion apps (build/device tests pending)

**Launcher Features**
- ✅ Automatic Updates
- ✅ Automatic Searching for free Accounts
- ✅ Skips a account when it is errored or taken
- ✅ Easy to use Launcher
- ✅ Easy readable errors
- ✅ Automatic Adjustment on Graphics
- ✅ HVMC Theming
- ✅ App Icon
- ⭕ English Language
- ⭕ Language Chooser/Switcher


**Minecraft Updates**
- ✅ Minecraft Version 26.3
- ⭕ Minecraft Version 26.4

**Site/Pool Server Features**
- ✅ Minecraft Account Pool
- ✅ Automatic Account Assignment
- ✅ HVMC Theming
- ✅ Favicon
- ✅ 2FA Login
- ✅ Automatic Mailing
- ⭕ Mail Theming


## PC licenses and school invitations

PC licenses and licensed Minecraft accounts are independent. For example, a school
can have 100 registered PCs and 50 linked Minecraft accounts. At most 50 PCs can
play at the same time (and fewer if accounts are unavailable). Each PC can activate
one license; no Minecraft account is permanently assigned to a PC.

- In **PC-licenties** the HVMC administrator sets each organization's seat limit,
  including the central pool. Organization managers can issue invitations from
  their remaining allocation; viewers cannot.
- A single-use invitation reserves one seat for seven days. The manager copies
  the code or activation link, or opens a prefilled email in their own mail app.
  The recipient opens the link and copies the code into the launcher, or pastes
  the link directly in the updated desktop launcher. Earlier clients can still
  use the ten-character code.
- A consumed invitation becomes a registered PC license. Expired or revoked
  invitations free the reserved seat. Deleting a PC frees its seat and revokes
  its device token; blocking a PC retains its allocated seat.
- The initial migration automatically counts existing non-deleted PCs and
  unexpired invitations per organization, preserving IDs, tokens, blocked
  status, Minecraft accounts and organization assignments. Existing PCs do not
  have to activate again. Initial limits equal the existing allocation (new
  organizations begin at zero); increase the limit in the dashboard before
  issuing extra licenses. Repeated starts do not reset limits.

### Account-pool upgrade (existing deployment)

Back up the live SQLite database using SQLite's online backup API (for example
`sqlite3 /opt/hvmc-account-pool/data/hvmc-pool.db ".backup /root/hvmc-before-licenses.db"`).
Make sure permissions restrict the backup to the administrator. Deploy the
updated `server/` directory, including `pc-licenses.js` and the public pages;
keep the existing `.env`, database, encryption key and content. Restart the
`hvmc-account-pool` service and verify the account and PC counts and the new
license table. The migration is additive and transactional; never overwrite
the live database with an empty database or copy an active SQLite WAL separately.

The HVMC administrator can also choose **Onbeperkt** (unlimited) per organization.
This does not increase the number of simultaneous Minecraft accounts.

Launcher updates use the published selection in the account dashboard. An
automatic downgrade requires an explicit selection of a lower release than the
previously published version. Older or cached API responses without downgrade
authorization cannot trigger a downgrade in updated clients. Install the latest
Windows setup once to replace any old background Update Agent as well as the
launcher; replacing only HVMC.exe does not update an existing agent.

Windows update recovery: the background agent waits for the running launcher to
close, rechecks the approved release and performs an atomic executable
replacement. When the update was pending while the launcher was open, it
reopens the launcher automatically after successful installation; silent
background updates on an already-closed launcher remain silent. The portable
bootstrap reads the native executable's file version, rather than trying to read
.NET assembly metadata from the single-file apphost. The setup stops both the
old updater and launcher before installing; it no longer schedules a stale
launcher replacement at Windows reboot.


### Cross-platform achtergrond-updates

De officiële Linux x86_64 AppImage en macOS Intel/Apple Silicon app bevatten de native HVMC Update Agent. Start de nieuwe launcher één keer om de agent per gebruiker en installatie te registreren. Linux gebruikt een systemd-user service als die beschikbaar is; macOS een LaunchAgent. Zonder werkende user-service start de agent als achtergrondproces tijdens de huidige aanmelding. Geen root of sudo vereist. Installeer op macOS de app in een schrijfbare map (niet vanuit de DMG).

De agent volgt uitsluitend de centraal geselecteerde versie op accounts.hvmc.nl. Een downgrade vereist expliciete toestemming. Het pakket wordt gecontroleerd via de platformgebonden SHA-256-checksum; releases zonder checksum worden niet automatisch geïnstalleerd. Zodra de launcher gesloten is, wordt het pakket vervangen met herstelkopie; als de update tijdens gebruik werd aangeboden, start HVMC opnieuw. Licenties, client-ID, taal en Minecraft-bestanden blijven buiten het updatepakket.

De ChromeOS Linux-agent kiest het eigen ChromeOS-releasebestand en start opnieuw in FUSE-vrije extractiemodus. De afzonderlijke Chromebook- en Android-APK’s hebben een eigen updatecontrole; iOS gebruikt App Store/TestFlight of schoolbeheer. Windows behoudt de bestaande Windows Update Agent.

## GitHub Actions workflow overview

- `build-launcher.yml`: builds the main Windows release and dispatches native desktop and Amethyst mobile builds for the exact published tag.
- `cross-platform-release.yml`: publishes tagged Windows cross-platform, macOS and Linux packages.
- `mobile-release.yml`: builds the Android, ChromeOS and iOS mobile packages for the selected tag; also provides mobile pull-request previews.
- `quality.yml`: automated account-pool, launcher and updater checks.
- `cross-platform-launcher.yml`: additional desktop pull-request/manual diagnostics, including Linux ARM64 and the Linux runtime smoke test; no duplicate builds on every main push.
- `sync-performance-mods.yml`: maintains the content index for the approved modpack system.
- `update-hvmc-26.3-mods.yml`: explicit Minecraft 26.3 modpack maintenance.

The legacy single-package Android release-candidate workflow and old Chromebook preview CI jobs have been retired. Building or publishing a GitHub release does not change the account pool's approved version.
