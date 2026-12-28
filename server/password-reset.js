import crypto from 'node:crypto';

const RESET_TTL_MS = 30 * 60 * 1000;
const RESET_COOLDOWN_MS = 60 * 1000;
const MAX_RESET_REQUESTS_PER_WINDOW = 5;
const RESET_WINDOW_MS = 60 * 60 * 1000;
const MIN_PASSWORD_LENGTH = 12;
const MAX_PASSWORD_LENGTH = 200;

function normalizeEmail(value) {
  return String(value || '').trim().toLowerCase();
}

function hash(value) {
  return crypto.createHash('sha256').update(String(value)).digest('hex');
}

function safeEqual(a, b) {
  const left = Buffer.from(String(a));
  const right = Buffer.from(String(b));
  return left.length === right.length && crypto.timingSafeEqual(left, right);
}

function passwordHash(password) {
  const salt = crypto.randomBytes(16);
  const N = 16_384, r = 8, p = 1;
  const derived = crypto.scryptSync(password, salt, 64, { N, r, p, maxmem: 64 * 1024 * 1024 });
  return `scrypt$${N}$${r}$${p}$${salt.toString('base64')}$${derived.toString('base64')}`;
}

function escapeHtml(value) {
  return String(value).replace(/[&<>"']/g, character => ({
    '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;'
  })[character]);
}

export function registerPasswordReset(app, db, {
  requirePcRead,
  adminUsername,
  adminEmail,
  allowedAdminEmails,
  sendEmail,
  publicBaseUrl = ''
}) {
  db.exec(`
    CREATE TABLE IF NOT EXISTS password_reset_tokens (
      token_hash TEXT PRIMARY KEY,
      username TEXT NOT NULL,
      expires_at TEXT NOT NULL,
      created_at TEXT NOT NULL,
      used_at TEXT
    );
    CREATE INDEX IF NOT EXISTS idx_password_reset_expiry ON password_reset_tokens(expires_at);
    CREATE TRIGGER IF NOT EXISTS invalidate_org_password_reset_on_update
      AFTER UPDATE OF username,email,password_hash,active ON organization_admins
      WHEN OLD.username IS NOT NEW.username OR OLD.email IS NOT NEW.email
        OR OLD.password_hash IS NOT NEW.password_hash OR OLD.active IS NOT NEW.active
      BEGIN DELETE FROM password_reset_tokens WHERE username=OLD.username; END;
    CREATE TRIGGER IF NOT EXISTS invalidate_org_password_reset_on_delete
      AFTER DELETE ON organization_admins
      BEGIN DELETE FROM password_reset_tokens WHERE username=OLD.username; END;

    CREATE TABLE IF NOT EXISTS password_reset_rate (
      rate_key TEXT PRIMARY KEY,
      window_started_at INTEGER NOT NULL,
      request_count INTEGER NOT NULL,
      last_sent_at INTEGER NOT NULL
    );
  `);

  const allowedMasterEmails = new Set([...Array.from(allowedAdminEmails || [], normalizeEmail), normalizeEmail(adminEmail)].filter(Boolean));
  const baseUrl = () => String(publicBaseUrl || `${process.env.PUBLIC_BASE_URL || ''}`).replace(/\/$/, '');
  const masterEmail = normalizeEmail(adminEmail);
  const genericMessage = 'Als het account bestaat en een e-mailadres heeft, ontvang je een wachtwoord-resetmail. Controleer ook je spammap.';

  function findAccount(identifier) {
    const normalized = String(identifier || '').trim();
    if (!normalized) return null;

    if (normalized.toLowerCase() === String(adminUsername).toLowerCase()) {
      if (!masterEmail || !allowedMasterEmails.has(masterEmail)) return null;
      return { username: adminUsername, email: masterEmail, isMaster: true };
    }

    const row = db.prepare(
      'SELECT username,email FROM organization_admins WHERE active=1 AND (lower(username)=lower(?) OR lower(email)=lower(?))'
    ).get(normalized, normalizeEmail(normalized));
    return row ? { username: row.username, email: normalizeEmail(row.email), isMaster: false } : null;
  }

  async function issueReset(req, account) {
    const ip = String(req.ip || req.socket.remoteAddress || 'unknown');
    const rateKey = hash(`${ip}|${account.email}`);
    const now = Date.now();
    db.prepare('DELETE FROM password_reset_rate WHERE window_started_at<?').run(now - RESET_WINDOW_MS);
    db.prepare('DELETE FROM password_reset_tokens WHERE expires_at<=?').run(new Date(now).toISOString());
    const current = db.prepare('SELECT * FROM password_reset_rate WHERE rate_key=?').get(rateKey);
    if (current && now - current.window_started_at < RESET_WINDOW_MS) {
      if (current.request_count >= MAX_RESET_REQUESTS_PER_WINDOW || now - current.last_sent_at < RESET_COOLDOWN_MS) {
        return { sent: false, throttled: true };
      }
      db.prepare('UPDATE password_reset_rate SET request_count=request_count+1,last_sent_at=? WHERE rate_key=?').run(now, rateKey);
    } else {
      db.prepare('INSERT OR REPLACE INTO password_reset_rate(rate_key,window_started_at,request_count,last_sent_at) VALUES(?,?,1,?)').run(rateKey, now, now);
    }

    const rawToken = crypto.randomBytes(32).toString('base64url');
    const tokenHash = hash(rawToken);
    const createdAt = new Date(now).toISOString();
    const expiresAt = new Date(now + RESET_TTL_MS).toISOString();
    db.prepare('DELETE FROM password_reset_tokens WHERE username=? OR expires_at<=?').run(account.username, createdAt);
    db.prepare('INSERT INTO password_reset_tokens(token_hash,username,expires_at,created_at) VALUES(?,?,?,?)')
      .run(tokenHash, account.username, expiresAt, createdAt);

    const origin = baseUrl() || 'https://accounts.hvmc.nl';
    const resetUrl = `${origin}/profile?reset=${encodeURIComponent(rawToken)}`;
    const safeName = escapeHtml(account.username);
    try {
      await sendEmail({
        from: { name: 'HVMC Accountbeheer', address: process.env.EMAIL_FROM || 'automail@hvmc.nl' },
        to: account.email,
        subject: 'Wachtwoord opnieuw instellen voor HVMC',
        text: `Hallo ${account.username},\n\nEr is een verzoek gedaan om je HVMC-wachtwoord opnieuw in te stellen. Open deze link om een nieuw wachtwoord te kiezen:\n${resetUrl}\n\nDe link is 30 minuten geldig en kan maar één keer worden gebruikt. Heb je dit niet aangevraagd? Negeer deze e-mail dan. Je huidige wachtwoord blijft ongewijzigd.\n`,
        html: `<div style="font-family:Arial,sans-serif;max-width:560px;margin:auto;color:#20251f"><h2>HVMC wachtwoord resetten</h2><p>Hallo ${safeName},</p><p>Er is een verzoek gedaan om je HVMC-wachtwoord opnieuw in te stellen.</p><p><a href="${escapeHtml(resetUrl)}" style="display:inline-block;padding:13px 18px;background:#c9972e;color:#211b0e;text-decoration:none;border-radius:10px;font-weight:700">Nieuw wachtwoord instellen</a></p><p>Deze link is 30 minuten geldig en kan maar één keer worden gebruikt.</p><p>Heb je dit niet aangevraagd? Negeer deze e-mail dan. Je huidige wachtwoord blijft ongewijzigd.</p></div>`
      });
      return { sent: true };
    } catch (error) {
      db.prepare('DELETE FROM password_reset_tokens WHERE token_hash=?').run(tokenHash);
      throw error;
    }
  }

  app.post('/v1/admin/password-reset/request', async (req, res) => {
    const identifier = String(req.body?.usernameOrEmail || req.body?.username || '').trim().slice(0, 200);
    const account = findAccount(identifier);
    if (account) {
      try {
        const result = await issueReset(req, account);
        if (result.throttled) return res.json({ ok: true, message: genericMessage });
      } catch (error) {
        console.error('HVMC password reset email failed:', error?.message || error);
        return res.status(502).json({ error: 'De resetmail kon niet worden verzonden. Probeer het later opnieuw.' });
      }
    }
    return res.json({ ok: true, message: genericMessage });
  });

  app.post('/v1/admin/password-reset/complete', (req, res) => {
    const token = String(req.body?.token || '');
    const password = String(req.body?.password || '');
    if (!token || token.length > 200) return res.status(400).json({ error: 'Deze resetlink is ongeldig of verlopen.' });
    if (password.length < MIN_PASSWORD_LENGTH || password.length > MAX_PASSWORD_LENGTH) {
      return res.status(400).json({ error: `Kies een wachtwoord van minimaal ${MIN_PASSWORD_LENGTH} en maximaal ${MAX_PASSWORD_LENGTH} tekens.` });
    }

    const tokenHash = hash(token);
    const reset = db.prepare('SELECT * FROM password_reset_tokens WHERE token_hash=? AND used_at IS NULL AND expires_at>?')
      .get(tokenHash, new Date().toISOString());
    if (!reset) return res.status(400).json({ error: 'Deze resetlink is ongeldig, verlopen of al gebruikt. Vraag een nieuwe resetmail aan.' });

    const nextHash = passwordHash(password);
    const stamp = new Date().toISOString();
    const complete = db.transaction(() => {
      const current = db.prepare('SELECT token_hash FROM password_reset_tokens WHERE token_hash=? AND used_at IS NULL AND expires_at>?')
        .get(tokenHash, stamp);
      if (!current) return false;

      if (reset.username.toLowerCase() === String(adminUsername).toLowerCase()) {
        db.prepare("INSERT OR REPLACE INTO pool_meta(key,value) VALUES('admin_password_hash_override',?)").run(nextHash);
      } else {
        const updated = db.prepare('UPDATE organization_admins SET password_hash=? WHERE username=? AND active=1')
          .run(nextHash, reset.username);
        if (!updated.changes) return false;
      }

      db.prepare('UPDATE password_reset_tokens SET used_at=? WHERE username=? AND used_at IS NULL').run(stamp, reset.username);
      db.prepare('DELETE FROM admin_sessions WHERE username=?').run(reset.username);
      return true;
    })();

    if (!complete) return res.status(400).json({ error: 'Het account is niet meer actief. Vraag zo nodig een nieuwe resetmail aan.' });
    return res.json({ ok: true, message: 'Je wachtwoord is gewijzigd. Je kunt nu opnieuw inloggen.' });
  });

  app.post('/v1/admin/profile/password-reset', async (req, res) => {
    if (!requirePcRead(req, res)) return;
    const username = req.adminPrincipal.username;
    const account = findAccount(username);
    if (!account) return res.status(400).json({ error: 'Voor dit account is geen geldig reset-e-mailadres ingesteld. Neem contact op met HVMC-beheer.' });
    try {
      const result = await issueReset(req, account);
      if (result.throttled) return res.status(429).json({ error: 'Er is recent al een resetmail aangevraagd. Wacht even en probeer opnieuw.' });
      return res.json({ ok: true, message: `Er is een wachtwoord-resetmail verstuurd naar ${account.email}. Gebruik de link in die e-mail om een nieuw wachtwoord te kiezen.` });
    } catch (error) {
      console.error('HVMC profile password reset email failed:', error?.message || error);
      return res.status(502).json({ error: 'De resetmail kon niet worden verzonden. Probeer het later opnieuw.' });
    }
  });

  app.get('/v1/admin/profile', (req, res) => {
    if (!requirePcRead(req, res)) return;
    const username = req.adminPrincipal.username;
    const account = findAccount(username);
    res.json({
      username,
      role: req.adminPrincipal.role,
      email: account?.email || '',
      canResetPassword: Boolean(account?.email)
    });
  });
}

