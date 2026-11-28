// Keep leases reserved briefly when a recent client heartbeat was interrupted by a server restart.
export function recoverRecentLeasesAfterRestart(db, {
  now = Date.now(),
  lookbackMs = 10 * 60_000,
  recoveryMs = 3 * 60_000
} = {}) {
  if (!Number.isFinite(now) || !Number.isFinite(lookbackMs) || lookbackMs < 0 ||
      !Number.isFinite(recoveryMs) || recoveryMs < 0) {
    throw new TypeError('Lease recovery timing values must be finite non-negative numbers.');
  }

  const cutoff = new Date(now - lookbackMs).toISOString();
  const recoveryExpires = new Date(now + recoveryMs).toISOString();
  const nowIso = new Date(now).toISOString();

  return db.prepare(`UPDATE leases
    SET expires_at = ?
    WHERE heartbeat_at >= ?
      AND expires_at <= ?`).run(recoveryExpires, cutoff, nowIso);
}
