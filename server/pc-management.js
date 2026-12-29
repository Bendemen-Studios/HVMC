import crypto from 'node:crypto';
import { initializePcLicenses, licenseUsage, setLicenseLimit } from './pc-licenses.js';

// HVMC PC authorization, organization and scoped administrator management.
const PC_ONLINE_MS = 90_000;
const PC_CODE_TTL_MS = 7 * 24 * 60 * 60_000;
const PC_CODE_RE = /^[A-Z0-9]{10}$/;
const DEVICE_TOKEN_HEADER = 'x-hvmc-device-token';

function passwordHash(password) {
  const salt = crypto.randomBytes(16);
  const N = 16_384, r = 8, p = 1;
  const derived = crypto.scryptSync(password, salt, 64, { N, r, p, maxmem: 64 * 1024 * 1024 });
  return `scrypt$${N}$${r}$${p}$${salt.toString('base64')}$${derived.toString('base64')}`;
}

// Read-only fleet tracker; version reports are observations, not proof of installation.
function launcherApproval(db) {
  const tables = db.prepare("SELECT COUNT(*) AS n FROM sqlite_master WHERE type='table' AND name IN ('release_channels','release_versions')").get().n;
  if (tables !== 2) return null;
  const columns = db.prepare('PRAGMA table_info(release_channels)').all();
  const flag = columns.some(c => c.name === 'allow_downgrade') ? 'c.allow_downgrade' : '0';
  const row = db.prepare(`SELECT r.version, ${flag} AS allowDowngrade FROM release_channels c JOIN release_versions r ON r.id=c.current_release_id WHERE c.channel='launcher'`).get();
  return row ? { version: row.version, allowDowngrade: Boolean(row.allowDowngrade) } : null;
}

export function launcherUpdateStatus(reported, approval, blocked = false) {
  if (blocked) return 'blocked';
  const parse = value => {
    const m = /^(?:v)?(\d{1,3})\.(\d{1,3})(?:\.0(?:\.0)?)?$/.exec(String(value ?? '').trim());
    return m ? [Number(m[1]), Number(m[2])] : null;
  };
  if (!approval) return 'no_release';
  const target = parse(approval.version);
  const local = parse(reported);
  if (!target || !local) return 'unknown';
  const delta = local[0] - target[0] || local[1] - target[1];
  if (!delta) return 'current';
  if (delta < 0) return 'behind';
  return approval.allowDowngrade ? 'downgrade_approved' : 'ahead';
}

export function registerPcManagement(app, db, {
  requireAdmin,
  requirePcRead,
  requirePcWrite,
  reservedAdminUsername = ''
}) {
  db.exec(`
    CREATE TABLE IF NOT EXISTS organizations (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      name TEXT NOT NULL UNIQUE,
      created_at TEXT NOT NULL
    );
    CREATE TABLE IF NOT EXISTS pcs (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      client_id TEXT NOT NULL UNIQUE,
      name TEXT NOT NULL,
      device_token_hash TEXT NOT NULL,
      blocked INTEGER NOT NULL DEFAULT 0,
      deleted INTEGER NOT NULL DEFAULT 0,
      organization_id INTEGER REFERENCES organizations(id) ON DELETE SET NULL,
      last_seen_at TEXT,
      last_ip TEXT,
      os_version TEXT,
      launcher_version TEXT,
      created_at TEXT NOT NULL
    );
    CREATE INDEX IF NOT EXISTS idx_pcs_org ON pcs(organization_id);
    CREATE TABLE IF NOT EXISTS pc_update_reports (
      pc_id INTEGER PRIMARY KEY REFERENCES pcs(id) ON DELETE CASCADE,
      installed_version TEXT,
      agent_version TEXT NOT NULL,
      approved_version TEXT,
      state TEXT NOT NULL,
      reported_at TEXT NOT NULL
    );
    CREATE TABLE IF NOT EXISTS pc_update_requests (
      pc_id INTEGER PRIMARY KEY REFERENCES pcs(id) ON DELETE CASCADE,
      requested_at TEXT NOT NULL,
      acknowledged_at TEXT
    );
    CREATE TABLE IF NOT EXISTS pc_auth_codes (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      code_hash TEXT NOT NULL UNIQUE,
      expires_at TEXT NOT NULL,
      used_at TEXT,
      created_at TEXT NOT NULL,
      organization_id INTEGER REFERENCES organizations(id) ON DELETE SET NULL
    );
    CREATE TABLE IF NOT EXISTS organization_admins (
      id INTEGER PRIMARY KEY AUTOINCREMENT,
      organization_id INTEGER NOT NULL REFERENCES organizations(id) ON DELETE CASCADE,
      username TEXT NOT NULL UNIQUE,
      email TEXT NOT NULL UNIQUE,
      password_hash TEXT NOT NULL,
      role TEXT NOT NULL CHECK(role IN ('org_admin','org_viewer')),
      active INTEGER NOT NULL DEFAULT 1,
      created_at TEXT NOT NULL
    );
    CREATE INDEX IF NOT EXISTS idx_org_admins_org ON organization_admins(organization_id);
  `);
  try { db.exec('ALTER TABLE pc_auth_codes ADD COLUMN organization_id INTEGER REFERENCES organizations(id) ON DELETE SET NULL'); } catch {}

  initializePcLicenses(db);

  const hash = value => crypto.createHash('sha256').update(String(value)).digest('hex');
  const now = () => new Date().toISOString();
  const cleanup = () => db.prepare('DELETE FROM pc_auth_codes WHERE expires_at<=? OR used_at IS NOT NULL').run(now());

  function device(req, res, touch = true) {
    const clientId = String(req.body?.clientId || req.headers['x-hvmc-client-id'] || '').trim().slice(0, 200);
    const token = String(req.headers[DEVICE_TOKEN_HEADER] || '').trim();
    if (!clientId || !token) {
      res.status(401).json({ error: 'Deze pc is nog niet geautoriseerd.', codeRequired: true });
      return null;
    }
    const pc = db.prepare('SELECT * FROM pcs WHERE client_id=?').get(clientId);
    // Existing launchers stop Minecraft on a forbidden/blocked heartbeat.
    // A revoked seat must trigger that path, but /pc/status still allows fresh activation.
    if (pc?.deleted) {
      res.status(403).json({ error: 'Deze PC-licentie is ingetrokken.', blocked: true, codeRequired: true, licenseRevoked: true });
      return null;
    }
    if (!pc) {
      res.status(403).json({ error: 'Deze pc is nog niet geautoriseerd.', codeRequired: true });
      return null;
    }
    const suppliedHash = Buffer.from(hash(token));
    const storedHash = Buffer.from(pc.device_token_hash || '');
    if (suppliedHash.length !== storedHash.length || !crypto.timingSafeEqual(suppliedHash, storedHash)) {
      res.status(403).json({ error: 'Ongeldige pc-autorisatie.', blocked: true, codeRequired: true });
      return null;
    }
    if (pc.blocked) {
      res.status(403).json({ error: 'Deze pc is door een beheerder geblokkeerd.', blocked: true });
      return null;
    }
    if (touch) db.prepare('UPDATE pcs SET last_seen_at=?,last_ip=? WHERE id=?')
      .run(now(), String(req.ip || req.socket.remoteAddress || ''), pc.id);
    return pc;
  }

  function requestedScope(req, res, raw) {
    const principal = req.adminPrincipal;
    const id = raw === undefined ? principal.organizationId : raw;
    if (id !== null && (!Number.isSafeInteger(id) || id <= 0 ||
        !db.prepare('SELECT 1 FROM organizations WHERE id=?').get(id))) {
      res.status(400).json({ error: 'Ongeldige organisatie.' });
      return undefined;
    }
    if (principal.role !== 'admin' && id !== principal.organizationId) {
      res.status(403).json({ error: 'Geen toegang tot deze organisatie.' });
      return undefined;
    }
    return id;
  }

  app.get('/v1/admin/pc-licenses', (req, res) => {
    if (!requirePcRead(req, res)) return;
    const principal = req.adminPrincipal;
    const scopes = principal.role === 'admin'
      ? [{ id: null, name: 'Centrale pool' }, ...db.prepare('SELECT id,name FROM organizations ORDER BY name').all()]
      : db.prepare('SELECT id,name FROM organizations WHERE id=?').all(principal.organizationId);
    const stamp = now();
    res.json({ licenses: scopes.map(scope => ({
      name: scope.name, ...licenseUsage(db, scope.id, stamp),
      accounts: db.prepare('SELECT COUNT(*) AS n FROM accounts WHERE organization_id IS ?').get(scope.id).n,
      invitations: db.prepare('SELECT id,created_at,expires_at FROM pc_auth_codes WHERE organization_id IS ? AND used_at IS NULL AND expires_at>? ORDER BY created_at DESC').all(scope.id, stamp)
    })) });
  });

  app.put('/v1/admin/pc-licenses', (req, res) => {
    if (!requireAdmin(req, res)) return;
    const id = requestedScope(req, res, req.body?.organizationId);
    if (id === undefined) return;
    const limit = req.body?.limit;
    if (limit !== null && (!Number.isSafeInteger(limit) || limit < 0 || limit > 1000000))
      return res.status(400).json({ error: 'Vul een geldig licentietegoed in (0–1000000).' });
    if (!setLicenseLimit(db, id, limit))
      return res.status(409).json({ error: 'Het tegoed mag niet lager zijn dan toegewezen en gereserveerde licenties.' });
    res.json({ ok: true, ...licenseUsage(db, id) });
  });

  app.delete('/v1/admin/pc-codes/:id', (req, res) => {
    if (!requirePcWrite(req, res)) return;
    const row = db.prepare('SELECT id,organization_id FROM pc_auth_codes WHERE id=? AND used_at IS NULL AND expires_at>?').get(Number(req.params.id), now());
    if (!row || (req.adminPrincipal.role !== 'admin' && row.organization_id !== req.adminPrincipal.organizationId))
      return res.status(404).json({ error: 'Uitnodiging niet gevonden.' });
    db.prepare('DELETE FROM pc_auth_codes WHERE id=? AND used_at IS NULL').run(row.id);
    res.json({ ok: true });
  });

  app.post('/v1/admin/pc-codes', (req, res) => {
    if (!requirePcWrite(req, res)) return;
    const organizationId = requestedScope(req, res, req.body?.organizationId);
    if (organizationId === undefined) return;
    const result = db.transaction(() => {
      cleanup();
      if (licenseUsage(db, organizationId).available === 0) return null;
      const alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
      let code;
      do {
        code = Array.from({ length: 10 }, () => alphabet[crypto.randomInt(alphabet.length)]).join('');
      } while (db.prepare('SELECT 1 FROM pc_auth_codes WHERE code_hash=?').get(hash(code)));
      const expiresAt = new Date(Date.now() + PC_CODE_TTL_MS).toISOString();
      const info = db.prepare('INSERT INTO pc_auth_codes(code_hash,expires_at,created_at,organization_id) VALUES(?,?,?,?)')
        .run(hash(code), expiresAt, now(), organizationId);
      return { ok: true, id: Number(info.lastInsertRowid), code, expiresAt, activationPath: '/activate.html#' + code };
    }).immediate();
    if (!result) return res.status(409).json({ error: 'Geen vrije PC-licenties. Vraag de HVMC-beheerder om meer licenties.' });
    res.set('Cache-Control', 'no-store').json(result);
  });

  app.post('/v1/launcher/pc/register', (req, res) => {
    cleanup();
    const clientId = String(req.body?.clientId || '').trim().slice(0, 200);
    const code = String(req.body?.code || '').trim().toUpperCase();
    const name = String(req.body?.name || 'HVMC-PC').trim().slice(0, 120) || 'HVMC-PC';
    if (!clientId || !PC_CODE_RE.test(code)) return res.status(400).json({ error: 'Ongeldige autorisatiecode.' });
    const token = crypto.randomBytes(32).toString('base64url');
    const stamp = now();
    const id = db.transaction(() => {
      const existing = db.prepare('SELECT * FROM pcs WHERE client_id=?').get(clientId);
      if (existing && !existing.deleted) return -1;
      const auth = db.prepare('SELECT * FROM pc_auth_codes WHERE code_hash=? AND used_at IS NULL AND expires_at>?').get(hash(code), stamp);
      if (!auth) return null;
      const consumed = db.prepare('UPDATE pc_auth_codes SET used_at=? WHERE id=? AND used_at IS NULL AND expires_at>?')
        .run(stamp, auth.id, stamp);
      if (!consumed.changes) return null;
      if (existing) {
        db.prepare('UPDATE pcs SET name=?,device_token_hash=?,blocked=0,deleted=0,organization_id=?,last_seen_at=?,last_ip=NULL,created_at=? WHERE id=?')
          .run(name, hash(token), auth.organization_id ?? null, stamp, stamp, existing.id);
        return existing.id;
      }
      const info = db.prepare('INSERT INTO pcs (client_id,name,device_token_hash,organization_id,created_at,last_seen_at) VALUES(?,?,?,?,?,?)')
        .run(clientId, name, hash(token), auth.organization_id ?? null, stamp, stamp);
      return Number(info.lastInsertRowid);
    }).immediate();
    if (id === -1) return res.status(409).json({ error: 'Deze pc is al geautoriseerd of geblokkeerd.' });
    if (!id) return res.status(401).json({ error: 'Licentiecode is ongeldig, verlopen of al gebruikt.' });
    res.json({ ok: true, pcId: id, clientId, name, deviceToken: token });
  });

  app.post('/v1/launcher/pc/heartbeat', (req, res) => {
    const pc = device(req, res);
    if (!pc) return;
    const osVersion = String(req.body?.osVersion || '').slice(0, 120);
    const launcherVersion = String(req.body?.launcherVersion || '').slice(0, 80);
    db.prepare('UPDATE pcs SET os_version=?,launcher_version=?,last_seen_at=?,last_ip=? WHERE id=?')
      .run(osVersion || null, launcherVersion || null, now(), String(req.ip || req.socket.remoteAddress || ''), pc.id);
    res.json({ ok: true, online: true });
  });

  app.post('/v1/launcher/pc/update-status', (req, res) => {
    const pc = device(req, res, false);
    if (!pc) return;
    const { installedVersion, agentVersion, approvedVersion, state } = req.body || {};
    const validVersion = v => typeof v === 'string' && /^\d{1,4}\.\d{1,4}$/.test(v);
    const validOptional = v => v == null || validVersion(v);
    const states = new Set(['checking','current','downloading','pending','installing','updated','retry','error','blocked_downgrade','no_release']);
    if (!validOptional(installedVersion) || !validVersion(agentVersion) || !validOptional(approvedVersion) || !states.has(state)) {
      return res.status(400).json({ error: 'Ongeldige updaterstatus.' });
    }
    const stamp = now();
    db.prepare(`INSERT INTO pc_update_reports(pc_id,installed_version,agent_version,approved_version,state,reported_at)
      VALUES(?,?,?,?,?,?) ON CONFLICT(pc_id) DO UPDATE SET installed_version=excluded.installed_version,
      agent_version=excluded.agent_version,approved_version=excluded.approved_version,state=excluded.state,reported_at=excluded.reported_at`)
      .run(pc.id, installedVersion ?? null, agentVersion, approvedVersion ?? null, state, stamp);
    res.json({ ok: true });
  });

  // A request only asks the authenticated HVMC updater to recheck the globally
  // approved release. No executable URL, shell command or version comes from an administrator.
  app.post('/v1/launcher/pc/update-request', (req, res) => {
    const pc = device(req, res, false);
    if (!pc) return;
    const min = new Date(Date.now() - 7 * 86400000).toISOString();
    const result = db.prepare(`UPDATE pc_update_requests SET acknowledged_at=?
      WHERE pc_id=? AND acknowledged_at IS NULL AND requested_at>=? AND requested_at>=?`)
      .run(now(), pc.id, min, pc.created_at);
    res.json({ checkApprovedRelease: result.changes === 1 });
  });

  app.get('/v1/launcher/pc/status', (req, res) => {
    const clientId = String(req.query?.clientId || '').trim();
    const token = String(req.headers[DEVICE_TOKEN_HEADER] || '').trim();
    const pc = db.prepare('SELECT id,client_id,name,blocked,deleted,last_seen_at,device_token_hash FROM pcs WHERE client_id=?')
      .get(clientId);
    if (!pc || pc.deleted) return res.status(404).json({ error: 'Deze pc is nog niet geautoriseerd.', codeRequired: true });
    if (pc.blocked) return res.status(403).json({ error: 'Deze pc is door een beheerder geblokkeerd.', blocked: true });
    if (!token) return res.status(401).json({ error: 'Deze pc moet eenmalig worden geautoriseerd.', codeRequired: true });
    const suppliedHash = Buffer.from(hash(token));
    const storedHash = Buffer.from(pc.device_token_hash || '');
    if (suppliedHash.length !== storedHash.length || !crypto.timingSafeEqual(suppliedHash, storedHash)) {
      return res.status(403).json({ error: 'Ongeldige pc-autorisatie.', codeRequired: true });
    }
    res.json({
      ok: true,
      authorized: true,
      online: pc.last_seen_at ? Date.now() - Date.parse(pc.last_seen_at) < PC_ONLINE_MS : false,
      name: pc.name
    });
  });

  app.get('/v1/admin/organizations', (req, res) => {
    if (!requirePcRead(req, res)) return;
    const principal = req.adminPrincipal;
    const organizations = principal.role === 'admin'
      ? db.prepare('SELECT id,name,created_at FROM organizations ORDER BY name').all()
      : db.prepare('SELECT id,name,created_at FROM organizations WHERE id=?').all(principal.organizationId);
    res.json({ organizations });
  });

  app.post('/v1/admin/organizations', (req, res) => {
    if (!requireAdmin(req, res)) return;
    const name = String(req.body?.name || '').trim().slice(0, 120);
    if (!name) return res.status(400).json({ error: 'Naam is verplicht.' });
    try {
      const info = db.prepare('INSERT INTO organizations(name,created_at) VALUES(?,?)').run(name, now());
      res.json({ ok: true, id: Number(info.lastInsertRowid), name });
    } catch {
      res.status(409).json({ error: 'Organisatie bestaat al.' });
    }
  });

  app.delete('/v1/admin/organizations/:id', (req, res) => {
    if (!requireAdmin(req, res)) return;
    const id = Number(req.params.id);
    if (db.prepare('SELECT 1 FROM accounts WHERE organization_id=? LIMIT 1').get(id)) {
      return res.status(409).json({ error: 'Verplaats eerst alle accounts uit deze organisatie voordat je de organisatie verwijdert.' });
    }
    const deleted = db.transaction(() => {
      const usage = licenseUsage(db, id);
      if (usage.assigned || usage.reserved) return false;
      db.prepare('DELETE FROM pc_auth_codes WHERE organization_id=?').run(id);
      db.prepare('DELETE FROM admin_sessions WHERE organization_id=?').run(id);
      db.prepare('DELETE FROM organizations WHERE id=?').run(id);
      db.prepare('DELETE FROM pc_license_limits WHERE scope_id=?').run(id);
      return true;
    }).immediate();
    if (!deleted) return res.status(409).json({ error: 'Verplaats of verwijder eerst alle PC-licenties en trek openstaande uitnodigingen in.' });
    res.json({ ok: true });
  });

  app.get('/v1/admin/organizations/:id/admins', (req, res) => {
    if (!requireAdmin(req, res)) return;
    const organizationId = Number(req.params.id);
    const organization = db.prepare('SELECT id FROM organizations WHERE id=?').get(organizationId);
    if (!organization) return res.status(404).json({ error: 'Organisatie niet gevonden.' });
    const admins = db.prepare('SELECT id,username,email,role,active,created_at FROM organization_admins WHERE organization_id=? ORDER BY username')
      .all(organizationId);
    res.json({ admins });
  });

  app.post('/v1/admin/organizations/:id/admins', (req, res) => {
    if (!requireAdmin(req, res)) return;
    const organizationId = Number(req.params.id);
    if (!db.prepare('SELECT 1 FROM organizations WHERE id=?').get(organizationId)) {
      return res.status(404).json({ error: 'Organisatie niet gevonden.' });
    }
    const username = String(req.body?.username || '').trim();
    const email = String(req.body?.email || '').trim().toLowerCase();
    const password = String(req.body?.password || '');
    const role = String(req.body?.role || 'org_admin');
    if (!/^[a-zA-Z0-9._-]{3,60}$/.test(username)) return res.status(400).json({ error: 'Gebruikersnaam moet 3-60 tekens bevatten (letters, cijfers, punt, _ of -).' });
    if (username.toLowerCase() === String(reservedAdminUsername).toLowerCase()) return res.status(409).json({ error: 'Deze gebruikersnaam is gereserveerd.' });
    if (!/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email)) return res.status(400).json({ error: 'Vul een geldig e-mailadres in.' });
    if (password.length < 12 || password.length > 200) return res.status(400).json({ error: 'Wachtwoord moet minimaal 12 tekens bevatten.' });
    if (!['org_admin', 'org_viewer'].includes(role)) return res.status(400).json({ error: 'Ongeldige beheerdersrol.' });
    try {
      const info = db.prepare('INSERT INTO organization_admins (organization_id,username,email,password_hash,role,created_at) VALUES (?,?,?,?,?,?)')
        .run(organizationId, username, email, passwordHash(password), role, now());
      res.status(201).json({ ok: true, id: Number(info.lastInsertRowid), organizationId, username, email, role });
    } catch (error) {
      if (String(error.code || '').startsWith('SQLITE_CONSTRAINT')) return res.status(409).json({ error: 'Gebruikersnaam of e-mailadres is al in gebruik.' });
      throw error;
    }
  });

  app.patch('/v1/admin/organization-admins/:id', (req, res) => {
    if (!requireAdmin(req, res)) return;
    const id = Number(req.params.id);
    const admin = db.prepare('SELECT * FROM organization_admins WHERE id=?').get(id);
    if (!admin) return res.status(404).json({ error: 'Organisatiebeheerder niet gevonden.' });
    const active = req.body?.active === undefined ? admin.active : (req.body.active ? 1 : 0);
    const role = req.body?.role === undefined ? admin.role : String(req.body.role);
    if (!['org_admin', 'org_viewer'].includes(role)) return res.status(400).json({ error: 'Ongeldige beheerdersrol.' });
    const password = req.body?.password === undefined ? '' : String(req.body.password);
    if (password && (password.length < 12 || password.length > 200)) return res.status(400).json({ error: 'Wachtwoord moet minimaal 12 tekens bevatten.' });
    if (password) {
      db.prepare('UPDATE organization_admins SET active=?,role=?,password_hash=? WHERE id=?')
        .run(active, role, passwordHash(password), id);
    } else {
      db.prepare('UPDATE organization_admins SET active=?,role=? WHERE id=?').run(active, role, id);
    }
    // Revoke every active session after any privilege or credential change.
    db.prepare('DELETE FROM admin_sessions WHERE organization_id=? AND username=?').run(admin.organization_id, admin.username);
    res.json({ ok: true });
  });

  app.delete('/v1/admin/organization-admins/:id', (req, res) => {
    if (!requireAdmin(req, res)) return;
    const id = Number(req.params.id);
    const admin = db.prepare('SELECT * FROM organization_admins WHERE id=?').get(id);
    if (!admin) return res.status(404).json({ error: 'Organisatiebeheerder niet gevonden.' });
    db.prepare('DELETE FROM admin_sessions WHERE organization_id=? AND username=?').run(admin.organization_id, admin.username);
    db.prepare('DELETE FROM organization_admins WHERE id=?').run(id);
    res.json({ ok: true });
  });

  app.get('/v1/admin/pcs', (req, res) => {
    if (!requirePcRead(req, res)) return;
    const principal = req.adminPrincipal;
    const where = principal.role === 'admin' ? 'WHERE pcs.deleted=0' : 'WHERE pcs.deleted=0 AND pcs.organization_id=?';
    const rows = db.prepare(`SELECT pcs.id,pcs.client_id,pcs.name,pcs.blocked,pcs.deleted,pcs.organization_id,organizations.name AS organization_name,pcs.last_seen_at,pcs.last_ip,pcs.os_version,pcs.launcher_version,leases.id AS lease_id,leases.expires_at,accounts.slot AS account_slot,accounts.label AS account_label,accounts.microsoft_username,pc_update_reports.installed_version AS agentInstalledVersion,pc_update_reports.agent_version AS agentVersion,pc_update_reports.approved_version AS agentApprovedVersion,pc_update_reports.state AS agentState,pc_update_reports.reported_at AS agentReportedAt,pc_update_requests.requested_at AS updateRequestedAt,pc_update_requests.acknowledged_at AS updateAcknowledgedAt FROM pcs LEFT JOIN pc_update_requests ON pc_update_requests.pc_id=pcs.id AND pc_update_requests.requested_at>=pcs.created_at AND pc_update_requests.requested_at>=? LEFT JOIN pc_update_reports ON pc_update_reports.pc_id=pcs.id AND pc_update_reports.reported_at>=pcs.created_at LEFT JOIN organizations ON organizations.id=pcs.organization_id LEFT JOIN leases ON leases.client_id=pcs.client_id AND EXISTS (SELECT 1 FROM accounts a WHERE a.id=leases.account_id AND a.organization_id IS pcs.organization_id) LEFT JOIN accounts ON accounts.id=leases.account_id AND accounts.organization_id IS pcs.organization_id ${where} ORDER BY COALESCE(organizations.name,''),pcs.name`)
      .all(new Date(Date.now() - 7 * 86400000).toISOString(), ...(principal.role === 'admin' ? [] : [principal.organizationId]));
    const timestamp = Date.now();
    const approval = launcherApproval(db);
    res.json({ launcherRelease: approval, pcs: rows.map(row => ({
      ...row,
      online: row.last_seen_at ? timestamp - Date.parse(row.last_seen_at) < PC_ONLINE_MS : false,
      launcherUpdateStatus: launcherUpdateStatus(row.launcher_version, approval, Boolean(row.blocked)),
      agentOnline: !row.blocked && Boolean(row.agentReportedAt && timestamp - Date.parse(row.agentReportedAt) < 15 * 60 * 1000),
      agentUpdateStatus: launcherUpdateStatus(row.agentInstalledVersion, approval, Boolean(row.blocked))
    })) });
  });

  app.post('/v1/admin/pcs/:id/check-update', (req, res) => {
    if (!requirePcWrite(req, res)) return;
    const principal = req.adminPrincipal;
    const pc = db.prepare('SELECT * FROM pcs WHERE id=? AND deleted=0').get(Number(req.params.id));
    if (!pc || (principal.role !== 'admin' && pc.organization_id !== principal.organizationId))
      return res.status(404).json({ error: 'PC niet gevonden.' });
    if (pc.blocked) return res.status(409).json({ error: 'PC is geblokkeerd.' });
    if (!launcherApproval(db)) return res.status(409).json({ error: 'Geen goedgekeurde release.' });
    const stamp = now();
    const recent = new Date(Date.now() - 60000).toISOString();
    db.prepare(`INSERT INTO pc_update_requests(pc_id,requested_at,acknowledged_at) VALUES(?,?,NULL)
      ON CONFLICT(pc_id) DO UPDATE SET requested_at=excluded.requested_at,acknowledged_at=NULL
      WHERE pc_update_requests.requested_at<?`).run(pc.id, stamp, recent);
    res.json({ ok: true, queued: true });
  });

  app.patch('/v1/admin/pcs/:id', (req, res) => {
    if (!requirePcWrite(req, res)) return;
    const principal = req.adminPrincipal;
    const id = Number(req.params.id);
    const pc = db.prepare('SELECT * FROM pcs WHERE id=? AND deleted=0').get(id);
    if (!pc || (principal.role !== 'admin' && pc.organization_id !== principal.organizationId)) {
      return res.status(404).json({ error: 'PC niet gevonden.' });
    }
    const name = req.body?.name !== undefined ? String(req.body.name).trim().slice(0, 120) : pc.name;
    const blocked = req.body?.blocked !== undefined ? (req.body.blocked ? 1 : 0) : pc.blocked;
    const organizationId = req.body?.organizationId === null || req.body?.organizationId === ''
      ? null
      : (req.body?.organizationId !== undefined ? Number(req.body.organizationId) : pc.organization_id);
    if (principal.role !== 'admin' && organizationId !== principal.organizationId) {
      return res.status(403).json({ error: 'Je kunt een pc niet naar een andere organisatie verplaatsen.' });
    }
    if (organizationId !== null && !db.prepare('SELECT 1 FROM organizations WHERE id=?').get(organizationId)) {
      return res.status(400).json({ error: 'Organisatie bestaat niet.' });
    }
    const updated = db.transaction(() => {
      const current = db.prepare('SELECT organization_id FROM pcs WHERE id=? AND deleted=0').get(id);
      if (!current) return false;
      const moved = organizationId !== current.organization_id;
      if (moved && licenseUsage(db, organizationId).available === 0) return false;
      db.prepare('UPDATE pcs SET name=?,blocked=?,organization_id=? WHERE id=?').run(name, blocked, organizationId, id);
      if (blocked || moved) {
        db.prepare('DELETE FROM leases WHERE client_id=?').run(pc.client_id);
        db.prepare('DELETE FROM pc_update_requests WHERE pc_id=?').run(pc.id);
      }
      return true;
    }).immediate();
    if (!updated) return res.status(409).json({ error: 'PC niet beschikbaar of geen vrije licentie in de doelorganisatie.' });
    res.json({ ok: true });
  });

  app.delete('/v1/admin/pcs/:id', (req, res) => {
    if (!requirePcWrite(req, res)) return;
    const principal = req.adminPrincipal;
    const id = Number(req.params.id);
    const result = db.transaction(() => {
      const pc = db.prepare('SELECT client_id,organization_id FROM pcs WHERE id=? AND deleted=0').get(id);
      if (!pc || (principal.role !== 'admin' && pc.organization_id !== principal.organizationId)) return null;
      const released = db.prepare('DELETE FROM leases WHERE client_id=?').run(pc.client_id);
      db.prepare('DELETE FROM pc_update_requests WHERE pc_id=?').run(id);
      db.prepare('DELETE FROM pc_update_reports WHERE pc_id=?').run(id);
      db.prepare('UPDATE pcs SET deleted=1,blocked=1,device_token_hash=? WHERE id=?')
        .run(hash(crypto.randomBytes(32).toString('base64url')), id);
      return { ok: true, releasedLeases: released.changes, ...licenseUsage(db, pc.organization_id) };
    }).immediate();
    if (!result) return res.status(404).json({ error: 'PC niet gevonden.' });
    res.json(result);
  });

  app.use('/v1/launcher/lease', (req, res, next) => {
    const pc = device(req, res);
    if (!pc) return;
    req.hvmcPc = pc;
    next();
  });
}

