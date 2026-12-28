// One non-deleted PC = one assigned seat; one unexpired code = one reserved seat.
// Keep existing PC IDs and token hashes intact, including blocked devices.
export function initializePcLicenses(db) {
  db.transaction(() => {
    db.exec(`
      CREATE TABLE IF NOT EXISTS pc_license_limits (
        scope_id INTEGER PRIMARY KEY,
        seat_limit INTEGER NOT NULL CHECK(seat_limit >= 0),
        unlimited INTEGER NOT NULL DEFAULT 0 CHECK(unlimited IN (0,1))
      );
      CREATE TABLE IF NOT EXISTS pc_license_migrations (
        version INTEGER PRIMARY KEY
      );
    `);
    if (!db.prepare('PRAGMA table_info(pc_license_limits)').all().some(column => column.name === 'unlimited'))
      db.exec('ALTER TABLE pc_license_limits ADD COLUMN unlimited INTEGER NOT NULL DEFAULT 0 CHECK(unlimited IN (0,1))');
    if (db.prepare('SELECT 1 FROM pc_license_migrations WHERE version=1').get()) return;
    const insert = db.prepare('INSERT INTO pc_license_limits(scope_id,seat_limit) VALUES(?,?)');
    const scopes = [null, ...db.prepare('SELECT id FROM organizations').all().map(row => row.id)];
    for (const id of scopes) {
      const { assigned, reserved } = licenseUsage(db, id);
      insert.run(id ?? 0, assigned + reserved);
    }
    db.prepare('INSERT INTO pc_license_migrations(version) VALUES(1)').run();
  }).immediate();
}

export function licenseUsage(db, organizationId, stamp = new Date().toISOString()) {
  const id = organizationId ?? null;
  const assigned = db.prepare('SELECT COUNT(*) AS n FROM pcs WHERE organization_id IS ? AND deleted=0').get(id).n;
  const reserved = db.prepare('SELECT COUNT(*) AS n FROM pc_auth_codes WHERE organization_id IS ? AND used_at IS NULL AND expires_at>?').get(id, stamp).n;
  const row = db.prepare('SELECT seat_limit,unlimited FROM pc_license_limits WHERE scope_id=?').get(id ?? 0);
  const limit = row?.unlimited ? null : (row?.seat_limit ?? 0);
  return { organizationId: id, limit, assigned, reserved, available: limit === null ? null : Math.max(0, limit - assigned - reserved) };
}

export function setLicenseLimit(db, organizationId, limit) {
  return db.transaction(() => {
    const usage = licenseUsage(db, organizationId);
    if (limit !== null && limit < usage.assigned + usage.reserved) return false;
    db.prepare('INSERT INTO pc_license_limits(scope_id,seat_limit,unlimited) VALUES(?,?,?) ON CONFLICT(scope_id) DO UPDATE SET seat_limit=excluded.seat_limit,unlimited=excluded.unlimited').run(organizationId ?? 0, limit ?? 0, limit === null ? 1 : 0);
    return true;
  }).immediate();
}
