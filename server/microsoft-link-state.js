// Preserve the Microsoft identity even if its credential needs renewed consent.
export function initializeMicrosoftLinkState(db) {
  const columns = db.prepare('PRAGMA table_info(accounts)').all().map(row => row.name);
  if (!columns.includes('microsoft_relink_required'))
    db.exec('ALTER TABLE accounts ADD COLUMN microsoft_relink_required INTEGER NOT NULL DEFAULT 0 CHECK(microsoft_relink_required IN (0,1))');
  if (!columns.includes('microsoft_token_updated_at'))
    db.exec('ALTER TABLE accounts ADD COLUMN microsoft_token_updated_at TEXT');
}

// Only a definitive OAuth token endpoint response can request reauthentication.
// Transport failures, throttling, Xbox and Minecraft errors must never unlink.
export function refreshError(data, status) {
  const error = new Error('Microsoft refresh failed');
  error.relinkRequired = status === 400 && ['invalid_grant','interaction_required','consent_required'].includes(data?.error);
  return error;
}

// Persist rotated refresh credentials before another network operation. Compare
// the previous encrypted token so stale requests cannot undo a manual relink
// or unlink. Return the exact persisted credential for the final lease check.
export function persistMicrosoftRefresh(db, accountId, previous, rotated, encrypt, stamp = new Date().toISOString()) {
  if (typeof rotated !== 'string' || !rotated) return previous;
  const encrypted = encrypt(rotated);
  const result = db.prepare(`UPDATE accounts SET microsoft_refresh_token_enc=?,microsoft_token_updated_at=?,microsoft_relink_required=0
    WHERE id=? AND microsoft_refresh_token_enc=? AND microsoft_oid IS NOT NULL AND microsoft_relink_required=0`)
    .run(encrypted, stamp, accountId, previous);
  return result.changes === 1 ? encrypted : null;
}

export function markMicrosoftRelinkRequired(db, accountId, previous, error) {
  if (error?.relinkRequired !== true) return false;
  return db.prepare(`UPDATE accounts SET microsoft_relink_required=1
    WHERE id=? AND microsoft_refresh_token_enc=? AND microsoft_oid IS NOT NULL`).run(accountId,previous).changes === 1;
}
