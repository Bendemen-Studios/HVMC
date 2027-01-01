const REPO = 'Bendemen-Studios/HVMC';
const CHANNELS = new Set(['launcher', 'modpack']);
const VERSION_PATTERN = /^\d{1,3}\.\d{1,3}(?:\.\d{1,3})?$/;
const SHA_PATTERN = /^[a-f0-9]{40}$/i;
const CONTENT_FOLDER_PATTERN = /^[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}$/;
// The Windows launcher is the only currently required asset for the
// School Launcher release channel. Other platform builds and checksums are
// optional until the release workflow publishes them consistently.
const REQUIRED_LAUNCHER_ASSETS = ['HVMC.exe'];
const OPTIONAL_LAUNCHER_ASSETS = ['HVMC-Setup.exe', 'HVMC-SHA256SUMS.txt'];

// Releases before 3.81 use GitHub main/version.txt instead of the approved
// channel. They must remain visible solely as history, never auto-deployable.
export const MIN_MANAGED_LAUNCHER_VERSION = '3.81';
export function isManagedLauncherVersion(version) {
  return /^\d{1,3}\.\d{1,3}$/.test(version || '') &&
    !isLauncherDowngrade(MIN_MANAGED_LAUNCHER_VERSION, version);
}
const LEGACY_LAUNCHER_ERROR = 'Launcher v3.80 en ouder gebruiken de oude updater en veroorzaken update-lussen. Kies v3.81 of hoger.';

export function suggestNextModpackVersion(currentVersion) {
  const match = String(currentVersion || '').trim().match(/^(\d{1,3})\.(\d{1,3})$/);
  if (!match) return '1.0';
  const major = Number(match[1]);
  const minor = Number(match[2]);
  if (!Number.isSafeInteger(major) || !Number.isSafeInteger(minor)) return '1.0';
  return major + '.' + (minor + 1);
}

async function validateGitHubRelease(candidate, { requireMigrationAgent = false } = {}) {
  if (candidate.channel === 'launcher') {
    if (!isManagedLauncherVersion(candidate.version)) throw new Error(LEGACY_LAUNCHER_ERROR);
    const response = await fetch('https://api.github.com/repos/' + REPO + '/releases/tags/' + encodeURIComponent(candidate.sourceRef), {
      headers: { Accept: 'application/vnd.github+json', 'User-Agent': 'HVMC-Release-Manager' },
      signal: AbortSignal.timeout(12000)
    });
    if (!response.ok) throw new Error('De gekozen launcherrelease bestaat niet op GitHub.');
    const release = await response.json();
    if (release.draft || release.prerelease || release.tag_name !== candidate.sourceRef)
      throw new Error('De GitHub-launcherrelease is geen gepubliceerde stabiele release.');
    const names = new Set((release.assets || []).filter(asset => !requireMigrationAgent || (asset.state === 'uploaded' && asset.size >= 1000000)).map(asset => asset.name));
    const required = requireMigrationAgent ? [...REQUIRED_LAUNCHER_ASSETS, 'HVMC.UpdateAgent.exe'] : REQUIRED_LAUNCHER_ASSETS;
    const missing = required.filter(name => !names.has(name));
    if (missing.length) throw new Error('Launcherrelease mist het vereiste Windows-bestand: ' + missing.join(', '));
    return true;
  }
  if (candidate.channel === 'modpack') {
    const response = await fetch('https://raw.githubusercontent.com/' + REPO + '/' + candidate.sourceRef + '/content-index.json', {
      signal: AbortSignal.timeout(12000)
    });
    if (!response.ok) throw new Error('De gekozen modpackcommit bevat geen content-index.');
    const index = await response.json();
    if (!index || typeof index.treeSha !== 'string' || !SHA_PATTERN.test(index.treeSha) || !Array.isArray(index.files) || !index.files.length)
      throw new Error('De GitHub-content-index is ongeldig.');
    if (candidate.contentFolder && !index.files.some(file => String(file.path || '').startsWith('content/' + candidate.contentFolder + '/')))
      throw new Error('De gekozen contentmap ontbreekt in deze GitHub-commit.');
    return true;
  }
  throw new Error('Onbekend GitHub-releasekanaal.');
}

export function validateReleaseInput(input) {
  const channel = String(input?.channel || '').trim().toLowerCase();
  const version = String(input?.version || '').trim();
  const sourceRef = String(input?.sourceRef || '').trim();
  const notes = String(input?.notes || '').trim().slice(0, 4000);
  const contentFolder = channel === 'modpack' ? String(input?.contentFolder || '') : null;
  if (!CHANNELS.has(channel)) throw new Error('Ongeldig updatekanaal.');
  if (!VERSION_PATTERN.test(version)) throw new Error('Gebruik een versienummer zoals 3.63.');
  if (channel === 'launcher' && !/^\d{1,3}\.\d{1,3}$/.test(version)) throw new Error('Launcherreleases gebruiken major.minor, bijvoorbeeld 3.63.');
  if (channel === 'launcher' && sourceRef !== 'v' + version) throw new Error('De launcherbron moet overeenkomen met de GitHub-tag v' + version + '.');
  if (channel === 'modpack' && !SHA_PATTERN.test(sourceRef)) throw new Error('De modpackbron moet een volledige Git-commit-SHA van 40 tekens zijn.');
  if (channel === 'modpack' && !CONTENT_FOLDER_PATTERN.test(contentFolder)) throw new Error('Kies een geldige GitHub-contentmap.');
  return { channel, version, sourceRef, notes, ...(contentFolder ? { contentFolder } : {}) };
}
export function inferMinecraftVersionFromModList(files, requestedFolder) {
  const mods = files.filter(file => {
    const p = String(file.path || '').split('/');
    return p.length === 4 && p[0] === 'content' &&
      CONTENT_FOLDER_PATTERN.test(p[1]) &&
      (!requestedFolder || p[1] === requestedFolder) && p[2] === 'mods' && p[3].toLowerCase().endsWith('.jar');
  });
  const folders = [...new Set(mods.map(file => file.path.split('/')[1]))];
  if (folders.length !== 1) throw new Error(folders.length ? 'De modlijst bevat meerdere contentkanalen.' : 'Geen mods gevonden in het gekozen contentkanaal.');
  const folder = folders[0], versions = new Set();
  for (const file of mods) {
    const match = file.path.split('/').pop().match(/(?:mc|minecraft)[-_]?([0-9]+[.]?[0-9]+(?:[.][0-9]+)?)/i);
    if (match) versions.add(match[1].replace(/[.]0$/, ''));
  }
  if (folder !== 'experimental' && versions.size !== 1) throw new Error(versions.size ? 'De modlijst bevat meerdere Minecraft-versies.' : 'Minecraft-versie kon niet uit de modlijst worden herkend.');
  if (versions.size > 1) throw new Error('De modlijst bevat meerdere Minecraft-versies.');
  return folder === 'experimental' ? ([...versions][0] || 'experimental') : [...versions][0];
}
export function selectFabricProfile(files, minecraftVersion, loaderVersions = []) {
  const prefix = 'content/' + files.contentFolder + '/versions/';
  const profiles = files.indexFiles.map(file => {
    if (!file.path.startsWith(prefix)) return null;
    const p = file.path.slice(prefix.length).split('/');
    return p.length === 2 && p[0].startsWith('fabric-loader-') && p[1] === p[0] + '.json' ? p[0] : null;
  }).filter(Boolean);
  if (profiles.length > 1) throw new Error('Er staan meerdere Fabric-profielen in de gekozen contentmap.');
  if (profiles.length === 1) {
    if (minecraftVersion !== 'experimental' && !profiles[0].endsWith('-' + minecraftVersion))
      throw new Error('Fabric-profiel komt niet overeen met Minecraft ' + minecraftVersion + '.');
    return profiles[0];
  }
  const compatible = loaderVersions.filter(item => item?.loader?.version && item?.loader?.stable === true);
  const selected = compatible[0] || loaderVersions.find(item => item?.loader?.version);
  if (!selected) throw new Error('Geen stabiele Fabric Loader-versie gevonden voor Minecraft ' + minecraftVersion + '.');
  return 'fabric-loader-' + selected.loader.version + '-' + minecraftVersion;
}
async function getModpackMetadata(sourceRef, requestedFolder) {
  const response = await fetch('https://raw.githubusercontent.com/' + REPO + '/' + sourceRef + '/content-index.json', { signal: AbortSignal.timeout(12000) });
  if (!response.ok) throw new Error('content-index.json niet gevonden voor deze modpackcommit.');
  const index = await response.json();
  if (!index || typeof index.treeSha !== 'string' || !SHA_PATTERN.test(index.treeSha) || !Array.isArray(index.files) || !index.files.length)
    throw new Error('De modpack content-index is ongeldig of bevat geen bestanden.');
  for (const file of index.files) {
    if (!file || typeof file.path !== 'string' || !file.path.startsWith('content/') || typeof file.sha !== 'string' || !SHA_PATTERN.test(file.sha))
      throw new Error('De modpack content-index bevat een ongeldig bestand.');
  }
  const minecraftVersion = inferMinecraftVersionFromModList(index.files, requestedFolder);
  const folder = index.files.find(file => {
    const p = String(file.path || '').split('/');
    return p.length >= 4 && p[0] === 'content' && p[1] === requestedFolder && p[2] === 'mods';
  })?.path.split('/')[1];
  if (!folder) throw new Error('De gekozen contentmap ontbreekt in deze GitHub-commit.');
  const indexedProfiles = index.files.filter(file => file.path.startsWith('content/' + folder + '/versions/'));
  let loaderVersions = [];
  if (!indexedProfiles.length) {
    const metaResponse = await fetch('https://meta.fabricmc.net/v2/versions/loader/' + encodeURIComponent(minecraftVersion), {
      signal: AbortSignal.timeout(12000)
    });
    if (!metaResponse.ok) throw new Error('Fabric Meta kon geen compatibele Loader-versies voor Minecraft ' + minecraftVersion + ' leveren.');
    loaderVersions = await metaResponse.json();
    if (!Array.isArray(loaderVersions) || !loaderVersions.length)
      throw new Error('Fabric Loader ondersteunt Minecraft ' + minecraftVersion + ' niet.');
  }
  const fabricProfile = selectFabricProfile({ indexFiles: index.files, contentFolder: folder }, minecraftVersion, loaderVersions);
  if (!indexedProfiles.length) {
    const loaderVersion = fabricProfile.slice('fabric-loader-'.length, -('-' + minecraftVersion).length);
    const profileResponse = await fetch('https://meta.fabricmc.net/v2/versions/loader/' + encodeURIComponent(minecraftVersion) + '/' + encodeURIComponent(loaderVersion) + '/profile/json', {
      signal: AbortSignal.timeout(12000)
    });
    if (!profileResponse.ok) throw new Error('Het officiële Fabric-profiel kon niet worden opgehaald.');
    const profile = await profileResponse.json();
    if (profile?.id !== fabricProfile || profile?.inheritsFrom !== minecraftVersion || !profile?.mainClass || !Array.isArray(profile?.libraries))
      throw new Error('Fabric Meta leverde een ongeldig Fabric-profiel.');
  }
  return { minecraftVersion, fabricProfile, contentFolder: folder, fileCount: index.files.length };
}
async function fetchGitHubCandidates(channel, query = '', filters = {}) {
  const q = String(query || '').trim().toLowerCase();
  const olderThanDays = Math.max(0, Math.min(3650, Number(filters.olderThanDays) || 0));
  const dateFrom = /^\d{4}-\d{2}-\d{2}$/.test(String(filters.dateFrom || '')) ? String(filters.dateFrom) : '';
  const cutoff = olderThanDays ? Date.now() - olderThanDays * 86400000 : 0;
  const matchesDate = value => {
    const time = Date.parse(value || '');
    if (!Number.isFinite(time)) return false;
    if (cutoff && time > cutoff) return false;
    if (dateFrom && time < Date.parse(dateFrom + 'T00:00:00Z')) return false;
    return true;
  };
  if (channel === 'launcher') {
    const response = await fetch('https://api.github.com/repos/' + REPO + '/releases?per_page=100', {
      headers: { Accept: 'application/vnd.github+json', 'User-Agent': 'HVMC-Release-Manager' }, signal: AbortSignal.timeout(12000)
    });
    if (!response.ok) throw new Error('GitHub-releases konden niet worden opgehaald.');
    const releases = await response.json();
    return releases.filter(r => !r.draft && !r.prerelease && /^v\d{1,3}\.\d{1,3}$/.test(r.tag_name || ''))
      .filter(r => !q || [r.tag_name, r.name, r.body, r.published_at].some(v => String(v || '').toLowerCase().includes(q)))
      .filter(r => (!cutoff && !dateFrom) || matchesDate(r.published_at))
      .slice(0, (q || cutoff || dateFrom) ? 100 : 5)
      .map(r => ({ channel, version: r.tag_name.slice(1), sourceRef: r.tag_name, notes: String(r.body || '').slice(0, 4000), publishedAt: r.published_at, url: r.html_url }));
  }
  // Select folders on main; pin the resolved branch SHA internally for reproducible client sync.
  const headResponse = await fetch('https://api.github.com/repos/' + REPO + '/commits/main', {
    headers: { Accept: 'application/vnd.github+json', 'User-Agent': 'HVMC-Release-Manager' },
    signal: AbortSignal.timeout(12000)
  });
  if (!headResponse.ok) throw new Error('De GitHub-hoofdbranch kon niet worden opgehaald.');
  const head = await headResponse.json();
  if (!head || !SHA_PATTERN.test(String(head.sha || ''))) throw new Error('GitHub gaf geen geldige versie van de hoofdbranch terug.');
  const indexResponse = await fetch('https://raw.githubusercontent.com/' + REPO + '/' + head.sha + '/content-index.json', {
    signal: AbortSignal.timeout(12000)
  });
  if (!indexResponse.ok) throw new Error('content-index.json ontbreekt op de GitHub-hoofdbranch.');
  const index = await indexResponse.json();
  if (!index || typeof index.treeSha !== 'string' || !SHA_PATTERN.test(index.treeSha) || !Array.isArray(index.files))
    throw new Error('De GitHub-content-index is ongeldig.');
  const folders = [...new Set(index.files.map(file => {
    const parts = String(file.path || '').split('/');
    return parts.length >= 4 && parts[0] === 'content' && CONTENT_FOLDER_PATTERN.test(parts[1]) && parts[2] === 'mods' && parts[3].toLowerCase().endsWith('.jar') ? parts[1] : null;
  }).filter(Boolean))].sort((a,b) => a.localeCompare(b, 'en', { numeric: true }));
  const items = [];
  for (const folder of folders) {
    try {
      const metadata = await getModpackMetadata(head.sha, folder);
      const notes = 'GitHub-map content/' + folder + ' op main';
      if (q && ![folder, metadata.minecraftVersion, notes].some(value => String(value || '').toLowerCase().includes(q))) continue;
      if ((cutoff || dateFrom) && !matchesDate(head.commit?.author?.date || new Date().toISOString())) continue;
      items.push({ channel, version: '', sourceRef: head.sha, contentFolder: folder, notes,
        publishedAt: head.commit?.author?.date || new Date().toISOString(),
        url: 'https://github.com/' + REPO + '/tree/main/content/' + encodeURIComponent(folder), ...metadata });
    } catch { /* Ignore folders that do not contain a complete modpack. */ }
  }
  return items;
}

// Compare launcher major/minor numerically. A lower centrally selected version
// can be explicitly enforced even if the previous central version is identical.
export function isLauncherDowngrade(previous, next) {
  const pattern = /^\d+\.\d+$/;
  if (!pattern.test(previous || '') || !pattern.test(next || '')) return false;
  const [a,b] = previous.split('.').map(Number);
  const [c,d] = next.split('.').map(Number);
  return c < a || (c === a && d < b);
}

// Determine downgrade permission on the server from the actual current release.
// Explicit enforcement is reserved for re-selecting the same active release.
// Automatic fleet upgrades never use this path.
export function allowLauncherDowngradeOnPublish(channel, previous, next, explicit) {
  if (channel !== 'launcher') return false;
  if (isLauncherDowngrade(previous, next)) return true;
  return explicit === true && previous === next && isManagedLauncherVersion(next);
}

// Explicit, one-shot fleet upgrade for the VPS administrator. This never runs
// during server startup and therefore never overrides a later manual rollback.
export async function rolloutLauncherUpgrade(db, version, { validate = validateGitHubRelease } = {}) {
  const candidate = validateReleaseInput({ channel: 'launcher', version, sourceRef: 'v' + version });
  if (!isManagedLauncherVersion(candidate.version) || isLauncherDowngrade('3.101', candidate.version))
    throw new Error('Gebruik v3.101 of hoger voor de automatische migratie.');
  const current = () => db.prepare(`SELECT r.id,r.version,r.source_ref AS sourceRef
    FROM release_channels c LEFT JOIN release_versions r ON r.id=c.current_release_id
    WHERE c.channel='launcher'`).get();
  const previous = current();
  if (!previous) throw new Error('Start eerst de bijgewerkte accountpool zodat de releasetabellen bestaan.');
  if (isLauncherDowngrade(previous.version, candidate.version))
    throw new Error('Een automatische uitrol mag geen downgrade uitvoeren.');
  await validate(candidate, { requireMigrationAgent: true });
  return db.transaction(() => {
    const selected = current();
    if (!selected || isLauncherDowngrade(selected.version, candidate.version))
      throw new Error('De releaseselectie is gewijzigd; uitrol afgebroken.');
    if (selected.version === candidate.version && selected.sourceRef === candidate.sourceRef)
      return { changed: false, version: candidate.version };
    const stamp = new Date().toISOString();
    let row = db.prepare("SELECT id,source_ref,status FROM release_versions WHERE channel='launcher' AND version=?").get(candidate.version);
    if (row && (row.source_ref !== candidate.sourceRef || row.status === 'rejected'))
      throw new Error('De bestaande release is afgekeurd of heeft een afwijkende GitHub-tag.');
    if (!row) {
      const result = db.prepare(`INSERT INTO release_versions(channel,version,source_ref,notes,status,created_by,created_at)
        VALUES ('launcher',?,?,?,'pending','vps-rollout',?)`).run(candidate.version,candidate.sourceRef,'Centrale upgrade met automatische migratie',stamp);
      row = { id: Number(result.lastInsertRowid) };
    }
    if (selected.id && selected.id !== row.id)
      db.prepare("UPDATE release_versions SET status='superseded' WHERE id=? AND status='published'").run(selected.id);
    db.prepare("UPDATE release_versions SET status='published',published_at=? WHERE id=?").run(stamp,row.id);
    db.prepare("UPDATE release_channels SET current_release_id=?,allow_downgrade=0 WHERE channel='launcher'").run(row.id);
    return { changed: true, version: candidate.version, id: row.id };
  }).immediate();
}

// Only installers published on the centrally approved release are offered.
const INVITE_DOWNLOADS = Object.freeze([
  { id: 'windows', platform: 'Windows', names: ['HVMC-Setup.exe', 'HVMC-windows-x64.exe', 'HVMC.exe'] },
  { id: 'macos-arm64', platform: 'macOS (Apple Silicon)', names: ['HVMC-macos-apple-silicon.dmg', 'HVMC-macos-apple-silicon.zip'] },
  { id: 'macos-intel', platform: 'macOS (Intel)', names: ['HVMC-macos-intel.dmg', 'HVMC-macos-intel.zip'] },
  { id: 'linux', platform: 'Linux (x86_64)', names: ['HVMC-linux-x86_64.AppImage'] },
  { id: 'chromeos', platform: 'ChromeOS (Android)', names: ['HVMC-ChromeOS.apk'], checksum: true },
  { id: 'chromeos-linux', platform: 'ChromeOS (Linux)', names: ['HVMC-chromeos-x86_64.AppImage'] },
  { id: 'android', platform: 'Android', names: ['HVMC-Android.apk'], checksum: true },
  { id: 'ios', platform: 'iOS / iPadOS', names: ['HVMC-iOS.ipa'], checksum: true },
  { id: 'ios-sideload', platform: 'iOS / iPadOS (sideload, signing & JIT required)', names: ['HVMC-iOS-sideload.ipa'], checksum: true }
]);

export function selectInviteDownloads(release, tag) {
  if (release?.tag_name !== tag || release.draft !== false || release.prerelease !== false || !Array.isArray(release.assets))
    throw new Error('Geen gepubliceerde stabiele release.');
  const byName = new Map(release.assets.filter(a => a && a.state === 'uploaded' && Number.isSafeInteger(a.size) && a.size > 0).map(a => [a.name, a]));
  return INVITE_DOWNLOADS.flatMap(platform => {
    const name = platform.names.find(n => byName.has(n) && (!platform.checksum || byName.has(n + '.sha256')));
    if (!name) return [];
    return [{ id: platform.id, platform: platform.platform, filename: name, size: byName.get(name).size }];
  });
}

export function registerReleaseManagement(app, db, { requireAdmin, downloadFetch = globalThis.fetch, validateRelease = validateGitHubRelease }) {
  db.exec(`
    CREATE TABLE IF NOT EXISTS release_versions (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      channel TEXT NOT NULL CHECK(channel IN ('launcher','modpack')),
      version TEXT NOT NULL,
      source_ref TEXT NOT NULL,
      notes TEXT NOT NULL DEFAULT '',
      status TEXT NOT NULL DEFAULT 'pending' CHECK(status IN ('pending','published','superseded','rejected')),
      created_by TEXT NOT NULL,
      created_at TEXT NOT NULL,
      published_at TEXT,
      UNIQUE(channel,version)
    );
    CREATE INDEX IF NOT EXISTS idx_release_versions_channel ON release_versions(channel,status,created_at);
    CREATE TABLE IF NOT EXISTS release_channels (
      channel TEXT PRIMARY KEY CHECK(channel IN ('launcher','modpack')),
      current_release_id INTEGER REFERENCES release_versions(id)
    );
  `);
  const releaseColumns = db.prepare('PRAGMA table_info(release_versions)').all().map(column => column.name);
  if (!releaseColumns.includes('minecraft_version')) db.exec('ALTER TABLE release_versions ADD COLUMN minecraft_version TEXT');
  if (!releaseColumns.includes('fabric_profile')) db.exec('ALTER TABLE release_versions ADD COLUMN fabric_profile TEXT');
  if (!releaseColumns.includes('content_folder')) db.exec('ALTER TABLE release_versions ADD COLUMN content_folder TEXT');

  if (!db.prepare('PRAGMA table_info(release_channels)').all().some(column => column.name === 'allow_downgrade'))
    db.exec('ALTER TABLE release_channels ADD COLUMN allow_downgrade INTEGER NOT NULL DEFAULT 0 CHECK(allow_downgrade IN (0,1))');
  const ensureChannel = db.prepare('INSERT OR IGNORE INTO release_channels(channel,current_release_id) VALUES (?,NULL)');
  ensureChannel.run('launcher');
  ensureChannel.run('modpack');

  app.get('/v1/launcher/releases/:channel/current', async (req, res) => {
    const channel = String(req.params.channel || '').toLowerCase();
    if (!CHANNELS.has(channel)) return res.status(404).json({ error: 'Updatekanaal niet gevonden.' });
    const release = db.prepare(`
      SELECT r.id,r.channel,r.version,r.source_ref AS sourceRef,r.notes,r.minecraft_version AS minecraftVersion,r.fabric_profile AS fabricProfile,r.content_folder AS contentFolder,r.published_at AS publishedAt,c.allow_downgrade AS allowDowngrade
      FROM release_channels c JOIN release_versions r ON r.id=c.current_release_id
      WHERE c.channel=? AND r.status='published'
    `).get(channel);
    res.set('Cache-Control', 'no-store, no-cache, max-age=0, must-revalidate');
    res.set('Pragma', 'no-cache');
    if (!release) return res.status(404).json({ error: 'Er is nog geen goedgekeurde versie gepubliceerd.' });
    if (channel === 'launcher' && !isManagedLauncherVersion(release.version)) {
      // Preserve the administrator's selection and history, but do not instruct
      // any managed client or background agent to install an incompatible binary.
      return res.status(409).json({ error: LEGACY_LAUNCHER_ERROR, selectedVersion: release.version, minimumManagedVersion: MIN_MANAGED_LAUNCHER_VERSION });
    }
    if (channel === 'modpack' && (!release.minecraftVersion || !release.fabricProfile)) {
      try {
        const metadata = await getModpackMetadata(release.sourceRef,release.contentFolder);
        db.prepare('UPDATE release_versions SET minecraft_version=?,fabric_profile=?,content_folder=? WHERE id=?').run(metadata.minecraftVersion, metadata.fabricProfile, metadata.contentFolder, release.id);
        release.minecraftVersion = metadata.minecraftVersion;
        release.fabricProfile = metadata.fabricProfile;
      } catch (error) {
        return res.status(503).json({ error: 'Minecraft-versie van de huidige modpack kon niet uit de modlijst worden bepaald: ' + error.message });
      }
    }
    release.allowDowngrade = release.allowDowngrade === 1;
    res.json(release);
  });

  // Cache the public GitHub asset manifest, not the current release selection.
  // Never send an invite code to GitHub or proxy large installer binaries.
  const currentDownloadRelease = () => db.prepare(`
    SELECT r.id,r.version,r.source_ref AS sourceRef
    FROM release_channels c JOIN release_versions r ON r.id=c.current_release_id
    WHERE c.channel='launcher' AND r.channel='launcher' AND r.status='published'`
  ).get();
  const validDownloadRelease = r => r && isManagedLauncherVersion(r.version) && r.sourceRef === 'v' + r.version;
  let cache = null, pending = null;
  async function downloadsFor(release) {
    const tag = release.sourceRef;
    if (cache?.tag === tag && cache.until > Date.now()) return cache.assets;
    if (pending?.tag === tag) return pending.promise;
    const promise = (async () => {
      const response = await downloadFetch('https://api.github.com/repos/' + REPO + '/releases/tags/' + encodeURIComponent(tag), {
        headers: { Accept: 'application/vnd.github+json', 'User-Agent': 'HVMC-Invite-Downloads' },
        redirect: 'error', signal: AbortSignal.timeout(10000)
      });
      if (!response.ok) throw new Error('Release niet beschikbaar.');
      const assets = selectInviteDownloads(await response.json(), tag);
      cache = { tag, assets, until: Date.now() + 60_000 };
      return assets;
    })();
    pending = { tag, promise };
    try { return await promise; } finally { if (pending?.promise === promise) pending = null; }
  }
  app.get('/v1/launcher/downloads', async (_req, res) => {
    res.set('Cache-Control', 'no-store');
    const release = currentDownloadRelease();
    if (!validDownloadRelease(release)) return res.status(404).json({ error: 'Geen goedgekeurde download beschikbaar.' });
    try {
      const assets = await downloadsFor(release);
      if (currentDownloadRelease()?.id !== release.id) return res.status(409).json({ error: 'De release is gewijzigd. Vernieuw de pagina.' });
      res.json({ version: release.version, downloads: assets.map(asset => ({
        ...asset, url: '/v1/launcher/downloads/' + encodeURIComponent(release.sourceRef) + '/' + encodeURIComponent(asset.id)
      })) });
    } catch { res.status(503).json({ error: 'Downloads tijdelijk niet beschikbaar.' }); }
  });
  app.get('/v1/launcher/downloads/:tag/:platform', async (req, res) => {
    res.set('Cache-Control', 'no-store');
    res.set('Referrer-Policy', 'no-referrer');
    const release = currentDownloadRelease();
    if (!validDownloadRelease(release) || req.params.tag !== release.sourceRef)
      return res.status(404).send('Download niet meer beschikbaar. Open de uitnodigingspagina opnieuw.');
    try {
      const assets = await downloadsFor(release);
      if (currentDownloadRelease()?.id !== release.id) return res.status(409).send('Release gewijzigd. Open de uitnodigingspagina opnieuw.');
      const asset = assets.find(item => item.id === req.params.platform);
      if (!asset) return res.status(404).send('Download niet beschikbaar.');
      // Construct a fixed repository asset URL; do not trust browser_download_url.
      res.redirect(302, 'https://github.com/' + REPO + '/releases/download/' + encodeURIComponent(release.sourceRef) + '/' + encodeURIComponent(asset.filename));
    } catch { res.status(503).send('Downloads tijdelijk niet beschikbaar.'); }
  });

  app.get('/v1/admin/releases', (req, res) => {
    if (!requireAdmin(req, res)) return;
    const current = db.prepare('SELECT channel,current_release_id AS currentReleaseId,allow_downgrade AS allowDowngrade FROM release_channels').all().map(row=>({...row,allowDowngrade:row.allowDowngrade===1}));
    const releases = db.prepare(`
      SELECT id,channel,version,source_ref AS sourceRef,notes,minecraft_version AS minecraftVersion,fabric_profile AS fabricProfile,content_folder AS contentFolder,status,created_by AS createdBy,
        created_at AS createdAt,published_at AS publishedAt
      FROM release_versions ORDER BY created_at DESC,id DESC LIMIT 1000
    `).all();
    res.json({ current, releases: releases.map(item=>({...item,autoUpdateSupported:item.channel!=='launcher'||isManagedLauncherVersion(item.version)})) });
  });

  app.get('/v1/admin/releases/github', async (req, res) => {
    if (!requireAdmin(req, res)) return;
    const channel = String(req.query.channel || '').toLowerCase();
    if (!CHANNELS.has(channel)) return res.status(400).json({ error: 'Ongeldig updatekanaal.' });
    try {
      const items = await fetchGitHubCandidates(channel, req.query.q, { olderThanDays: req.query.olderThanDays, dateFrom: req.query.dateFrom });
      if (channel === 'modpack') {
        const latest = db.prepare("SELECT version FROM release_versions WHERE channel='modpack' ORDER BY created_at DESC,id DESC LIMIT 1").get();
        const suggestedVersion = suggestNextModpackVersion(latest?.version);
        for (const item of items) item.suggestedVersion = suggestedVersion;
      }
      res.set('Cache-Control', 'no-store');
      res.json({ items: items.map(item=>({...item,autoUpdateSupported:item.channel!=='launcher'||isManagedLauncherVersion(item.version)})) });
    } catch (error) {
      res.status(502).json({ error: error.message || 'GitHub-versies ophalen mislukt.' });
    }
  });

  app.post('/v1/admin/releases', async (req, res) => {
    if (!requireAdmin(req, res)) return;
    let candidate;
    try {
      candidate = validateReleaseInput(req.body);
      await validateRelease(candidate);
      if (candidate.channel === 'modpack') Object.assign(candidate, await getModpackMetadata(candidate.sourceRef, candidate.contentFolder));
    } catch (error) {
      return res.status(400).json({ error: error.message || 'Releasevalidatie mislukt.' });
    }
    const principal = req.adminPrincipal;
    const createdBy = String(principal?.username || 'admin').slice(0, 100);
    try {
      const result = db.prepare(`
        INSERT INTO release_versions(channel,version,source_ref,notes,status,created_by,created_at,minecraft_version,fabric_profile,content_folder)
        VALUES (?,?,?,?, 'pending', ?, ?, ?, ?, ?)
      `).run(candidate.channel,candidate.version,candidate.sourceRef,candidate.notes,createdBy,new Date().toISOString(),candidate.minecraftVersion || null,candidate.fabricProfile || null,candidate.contentFolder || null);
      res.status(201).json({ ok: true, id: Number(result.lastInsertRowid), status: 'pending' });
    } catch (error) {
      if (String(error.message).includes('UNIQUE')) return res.status(409).json({ error: 'Deze versie is al geregistreerd.' });
      res.status(500).json({ error: 'Release kon niet worden opgeslagen.' });
    }
  });

  app.post('/v1/admin/releases/:id/publish', async (req, res) => {
    if (!requireAdmin(req, res)) return;
    const id = Number(req.params.id);
    const candidate = db.prepare('SELECT * FROM release_versions WHERE id=?').get(id);
    if (!candidate) return res.status(404).json({ error: 'Release niet gevonden.' });
    const explicit = req.body?.allowDowngrade;
    if (explicit !== undefined && typeof explicit !== 'boolean')
      return res.status(400).json({ error: 'allowDowngrade moet een boolean zijn.' });
    const isCurrent = () => db.prepare('SELECT current_release_id FROM release_channels WHERE channel=?').get(candidate.channel)?.current_release_id === id;
    const repin = candidate.channel === 'launcher' && candidate.status === 'published' && explicit === true && isCurrent();
    if (!repin && !['pending','superseded'].includes(candidate.status))
      return res.status(409).json({ error: 'Deze release kan niet worden gepubliceerd.' });
    try {
      await validateRelease({ channel: candidate.channel, version: candidate.version, sourceRef: candidate.source_ref, contentFolder: candidate.content_folder || undefined });
      if (candidate.channel === 'modpack') { const metadata = await getModpackMetadata(candidate.source_ref,candidate.content_folder); db.prepare('UPDATE release_versions SET minecraft_version=?,fabric_profile=?,content_folder=? WHERE id=?').run(metadata.minecraftVersion,metadata.fabricProfile,metadata.contentFolder,id); }
    } catch (error) {
      return res.status(409).json({ error: 'Publicatie geblokkeerd: ' + (error.message || 'validatie mislukt.') });
    }
    const publish = db.transaction(() => {
      const previous = db.prepare('SELECT c.current_release_id,r.version FROM release_channels c LEFT JOIN release_versions r ON r.id=c.current_release_id WHERE c.channel=?').get(candidate.channel);
      const fresh = db.prepare('SELECT status FROM release_versions WHERE id=?').get(id);
      // Recheck the selection after GitHub validation, before changing it.
      if (!fresh || (!['pending','superseded'].includes(fresh.status) &&
          !(repin && fresh.status === 'published' && previous?.current_release_id === id)))
        return false;
      const allowDowngrade = allowLauncherDowngradeOnPublish(candidate.channel, previous?.version, candidate.version, explicit) ? 1 : 0;
      if (previous?.current_release_id && previous.current_release_id !== id)
        db.prepare("UPDATE release_versions SET status='superseded' WHERE id=? AND status='published'").run(previous.current_release_id);
      const publishedAt = new Date().toISOString();
      db.prepare("UPDATE release_versions SET status='published',published_at=? WHERE id=?").run(publishedAt,id);
      db.prepare('UPDATE release_channels SET current_release_id=?,allow_downgrade=? WHERE channel=?').run(id,allowDowngrade,candidate.channel);
      return { publishedAt, allowDowngrade: allowDowngrade === 1 };
    });
    const result = publish.immediate();
    if (!result) return res.status(409).json({ error: 'De releaseselectie is gewijzigd. Probeer opnieuw.' });
    res.json({ ok: true, id, channel: candidate.channel, ...result });
  });

  app.post('/v1/admin/releases/:id/reject', (req, res) => {
    if (!requireAdmin(req, res)) return;
    const id = Number(req.params.id);
    const result = db.prepare("UPDATE release_versions SET status='rejected' WHERE id=? AND status='pending'").run(id);
    if (!result.changes) return res.status(409).json({ error: 'Alleen conceptreleases kunnen worden afgekeurd.' });
    res.json({ ok: true });
  });
}

