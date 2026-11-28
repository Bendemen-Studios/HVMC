import test from 'node:test';
import assert from 'node:assert/strict';
import Database from 'better-sqlite3';
import { accountOrganizationPredicate, canAccessAccount } from '../account-scope.js';

test('account pool query is restricted to the exact organization', () => {
  const db = new Database(':memory:');
  try {
    db.exec(`
      CREATE TABLE accounts (id INTEGER PRIMARY KEY, label TEXT, organization_id INTEGER);
      INSERT INTO accounts (id,label,organization_id) VALUES
        (1,'Global account',NULL),
        (2,'School A account',10),
        (3,'School B account',20);
    `);

    const schoolA = accountOrganizationPredicate(10);
    const schoolB = accountOrganizationPredicate(20);
    const global = accountOrganizationPredicate(null);

    assert.deepEqual(
      db.prepare(`SELECT id FROM accounts WHERE ${schoolA.sql} ORDER BY id`).all(...schoolA.params).map(row => row.id),
      [2]
    );
    assert.deepEqual(
      db.prepare(`SELECT id FROM accounts WHERE ${schoolB.sql} ORDER BY id`).all(...schoolB.params).map(row => row.id),
      [3]
    );
    assert.deepEqual(
      db.prepare(`SELECT id FROM accounts WHERE ${global.sql} ORDER BY id`).all(...global.params).map(row => row.id),
      [1]
    );
  } finally {
    db.close();
  }
});

test('account access never treats a global account as organization-owned', () => {
  assert.equal(canAccessAccount({ organization_id: 10 }, 10), true);
  assert.equal(canAccessAccount({ organization_id: 20 }, 10), false);
  assert.equal(canAccessAccount({ organization_id: null }, 10), false);
  assert.equal(canAccessAccount({ organization_id: null }, null), true);
  assert.equal(canAccessAccount({ organization_id: 10 }, null), false);
});
