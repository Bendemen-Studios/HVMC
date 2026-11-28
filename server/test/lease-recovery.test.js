import test from 'node:test';
import assert from 'node:assert/strict';
import Database from 'better-sqlite3';
import { recoverRecentLeasesAfterRestart } from '../lease-recovery.js';

function createDatabase() {
  const db = new Database(':memory:');
  db.exec(`
    CREATE TABLE leases (
      id TEXT PRIMARY KEY,
      heartbeat_at TEXT NOT NULL,
      expires_at TEXT NOT NULL
    );
  `);
  return db;
}

test('recently active leases are extended after a restart', () => {
  const db = createDatabase();
  try {
    const now = Date.parse('2026-11-28T12:00:00.000Z');
    db.prepare('INSERT INTO leases VALUES (?, ?, ?)').run(
      'recent', new Date(now - 30_000).toISOString(), new Date(now - 1_000).toISOString()
    );

    const result = recoverRecentLeasesAfterRestart(db, {
      now, lookbackMs: 10 * 60_000, recoveryMs: 3 * 60_000
    });

    assert.equal(result.changes, 1);
    assert.equal(
      db.prepare('SELECT expires_at FROM leases WHERE id = ?').get('recent').expires_at,
      '2026-11-28T12:03:00.000Z'
    );
  } finally {
    db.close();
  }
});

test('stale leases are not resurrected', () => {
  const db = createDatabase();
  try {
    const now = Date.parse('2026-11-28T12:00:00.000Z');
    const expiredAt = '2026-11-28T11:40:00.000Z';
    db.prepare('INSERT INTO leases VALUES (?, ?, ?)').run(
      'stale', '2026-11-28T11:30:00.000Z', expiredAt
    );

    const result = recoverRecentLeasesAfterRestart(db, {
      now, lookbackMs: 10 * 60_000, recoveryMs: 3 * 60_000
    });

    assert.equal(result.changes, 0);
    assert.equal(db.prepare('SELECT expires_at FROM leases WHERE id = ?').get('stale').expires_at, expiredAt);
  } finally {
    db.close();
  }
});

test('leases that have not expired are left untouched', () => {
  const db = createDatabase();
  try {
    const now = Date.parse('2026-11-28T12:00:00.000Z');
    const futureExpiry = '2026-11-28T12:00:30.000Z';
    db.prepare('INSERT INTO leases VALUES (?, ?, ?)').run(
      'still-active', '2026-11-28T11:59:50.000Z', futureExpiry
    );

    const result = recoverRecentLeasesAfterRestart(db, {
      now, lookbackMs: 10 * 60_000, recoveryMs: 3 * 60_000
    });

    assert.equal(result.changes, 0);
    assert.equal(db.prepare('SELECT expires_at FROM leases WHERE id = ?').get('still-active').expires_at, futureExpiry);
  } finally {
    db.close();
  }
});

test('lease recovery rejects invalid timing configuration', () => {
  const db = createDatabase();
  try {
    assert.throws(
      () => recoverRecentLeasesAfterRestart(db, { now: Number.NaN }),
      { name: 'TypeError' }
    );
    assert.throws(
      () => recoverRecentLeasesAfterRestart(db, { lookbackMs: -1 }),
      { name: 'TypeError' }
    );
  } finally {
    db.close();
  }
});
