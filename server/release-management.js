const REPO = 'Bendemen-Studios/HVMC';
const CHANNELS = new Set(['launcher', 'modpack']);
const VERSION_PATTERN = /^\d{1,3}\.\d{1,3}(?:\.\d{1,3})?$/;
const SHA_PATTERN = /^[a-f0-9]{40}$/i;
const LAUNCHER_ASSETS = [
  'HVMC-windows-x64.zip',
  'HVMC-macos-x64.zip',
  'HVMC-macos-arm64.zip',
  'HVMC-linux-x64.tar.gz',
  'HVMC-chromeos-x64.tar.gz',
  'HVMC-linux-arm64.tar.gz',
  'HVMC-SHA256SUMS.txt'
];

export function validateReleaseInput(input) {
  const channel = String(input?.channel || '').trim().toLowerCase();
  const version = String(input?.version || '').trim();
  const sourceRef = String(input?.sourceRef || '').trim();
  const notes = String(input?.notes || '').trim().slice(0, 4000);

  if (!CHANNELS.has(channel)) throw new Error('Ongeldig updatekanaal.');
  if (!VERSION_PATTERN.test(version)) throw new Error('Gebruik een versienummer zoals 3.63.');
  if (channel === 'launcher' && !/^\d{1,3}\.\d{1,3}$/.test(version)) throw new Error('Launcherreleases gebruiken major.minor, bijvoorbeeld 3.63.');
  if (channel === 'launcher' && sourceRef !== `v${version}`)
    throw new Error('De launcherbron moet overeenkomen met de GitHub-tag v' + version + '.');
  if (channel === 'modpack' && !SHA_PATTERN.test(sourceRef))
    throw new Error('De modpackbron moet een volledige Git-commit-SHA van 40 tekens zijn.');

  return { channel, version, sourceRef, notes };
}

async function validateGitHubRelease(candidate) {
  if (candidate.channel === 'launcher') {
    const response = await fetch(`https://api.github.com/repos/${REPO}/releases/tags/${encodeURIComponent(candidate.sourceRef)}`, {
      headers: { Accept: 'application/vnd.github+json', 'User-Agent': 'HVMC-Release-Manager' },
      signal: AbortSignal.timeout(12000)
    });
    if (!response.ok) throw new Error('GitHub-release niet gevonden of niet beschikbaar.');
    const release = await response.json();
    if (release.draft || release.prerelease || release.tag_name !== candidate.sourceRef)
      throw new Error('De launcherrelease moet een gepubliceerde stabiele GitHub-release zijn.');
    const names = new Set((release.assets || []).map(asset => asset.name));
    const missing = LAUNCHER_ASSETS.filter(name => !names.has(name));
    if (missing.length) throw new Error('Launcherrelease mist bestanden: ' + missing.join(', '));
    return;
  }

  const url = `https://raw.githubusercontent.com/${REPO}/${candidate.sourceRef}/content-index.json`;
  const response = await fetch(url, { signal: AbortSignal.timeout(12000) });
  if (!response.ok) throw new Error('content-index.json niet gevonden voor deze modpackcommit.');
  const index = await response.json();
  if (!index || typeof index.treeSha !== 'string' || !SHA_PATTERN.test(index.treeSha) ||
      !Array.isArray(index.files) || index.files.length === 0)
    throw new Error('De modpack content-index is ongeldig of bevat geen bestanden.');
  for (const file of index.files) {
    if (!file || typeof file.path !== 'string' || !file.path.startsWith('content/') ||
        typeof file.sha !== 'string' || !/^[a-f0-9]{40}$/i.test(file.sha))
      throw new Error('De modpack content-index bevat een ongeldig bestand.');
  }
}

export function registerReleaseManagement(app, db, { requireAdmin }) {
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
  const ensureChannel = db.prepare('INSERT OR IGNORE INTO release_channels(channel,current_release_id) VALUES (?,NULL)');
  ensureChannel.run('launcher');
  ensureChannel.run('modpack');

  app.get('/v1/launcher/releases/:channel/current', (req, res) => {
    const channel = String(req.params.channel || '').toLowerCase();
    if (!CHANNELS.has(channel)) return res.status(404).json({ error: 'Updatekanaal niet gevonden.' });
    const release = db.prepare(`
      SELECT r.id,r.channel,r.version,r.source_ref AS sourceRef,r.notes,r.published_at AS publishedAt
      FROM release_channels c JOIN release_versions r ON r.id=c.current_release_id
      WHERE c.channel=? AND r.status='published'
    `).get(channel);
    res.set('Cache-Control', 'no-store, max-age=0');
    if (!release) return res.status(404).json({ error: 'Er is nog geen goedgekeurde versie gepubliceerd.' });
    res.json(release);
  });

  app.get('/v1/admin/releases', (req, res) => {
    if (!requireAdmin(req, res)) return;
    const current = db.prepare('SELECT channel,current_release_id AS currentReleaseId FROM release_channels').all();
    const releases = db.prepare(`
      SELECT id,channel,version,source_ref AS sourceRef,notes,status,created_by AS createdBy,
        created_at AS createdAt,published_at AS publishedAt
      FROM release_versions ORDER BY created_at DESC,id DESC LIMIT 100
    `).all();
    res.json({ current, releases });
  });

  app.post('/v1/admin/releases', async (req, res) => {
    if (!requireAdmin(req, res)) return;
    let candidate;
    try {
      candidate = validateReleaseInput(req.body);
      await validateGitHubRelease(candidate);
    } catch (error) {
      return res.status(400).json({ error: error.message || 'Releasevalidatie mislukt.' });
    }
    const principal = req.adminPrincipal;
    const createdBy = String(principal?.username || 'admin').slice(0, 100);
    try {
      const result = db.prepare(`
        INSERT INTO release_versions(channel,version,source_ref,notes,status,created_by,created_at)
        VALUES (?,?,?,?, 'pending', ?, ?)
      `).run(candidate.channel,candidate.version,candidate.sourceRef,candidate.notes,createdBy,new Date().toISOString());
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
    if (!['pending','superseded'].includes(candidate.status))
      return res.status(409).json({ error: 'Deze release kan niet worden gepubliceerd.' });
    try {
      await validateGitHubRelease({ channel: candidate.channel, version: candidate.version, sourceRef: candidate.source_ref });
    } catch (error) {
      return res.status(409).json({ error: 'Publicatie geblokkeerd: ' + (error.message || 'validatie mislukt.') });
    }
    const publish = db.transaction(() => {
      const previous = db.prepare('SELECT current_release_id FROM release_channels WHERE channel=?').get(candidate.channel);
      if (previous?.current_release_id && previous.current_release_id !== id)
        db.prepare("UPDATE release_versions SET status='superseded' WHERE id=? AND status='published'").run(previous.current_release_id);
      const publishedAt = new Date().toISOString();
      db.prepare("UPDATE release_versions SET status='published',published_at=? WHERE id=?").run(publishedAt,id);
      db.prepare('UPDATE release_channels SET current_release_id=? WHERE channel=?').run(id,candidate.channel);
    });
    publish();
    res.json({ ok: true, id, channel: candidate.channel, publishedAt: new Date().toISOString() });
  });

  app.post('/v1/admin/releases/:id/reject', (req, res) => {
    if (!requireAdmin(req, res)) return;
    const id = Number(req.params.id);
    const result = db.prepare("UPDATE release_versions SET status='rejected' WHERE id=? AND status='pending'").run(id);
    if (!result.changes) return res.status(409).json({ error: 'Alleen conceptreleases kunnen worden afgekeurd.' });
    res.json({ ok: true });
  });
}
