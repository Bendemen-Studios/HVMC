import test from 'node:test';
import assert from 'node:assert/strict';
import express from 'express';
import Database from 'better-sqlite3';
import { registerPcManagement } from '../pc-management.js';

async function createFixture() {
  const app = express();
  app.use(express.json());
  const db = new Database(':memory:');
  db.pragma('foreign_keys = ON');
  db.exec(`
    CREATE TABLE accounts (id INTEGER PRIMARY KEY, slot TEXT, label TEXT, microsoft_username TEXT);
    CREATE TABLE leases (id TEXT PRIMARY KEY, account_id INTEGER, client_id TEXT, expires_at TEXT);
  `);
  registerPcManagement(app, db, () => true);
  const server = await new Promise((resolve, reject) => {
    const instance = app.listen(0, '127.0.0.1', () => resolve(instance));
    instance.on('error', reject);
  });
  const baseUrl = `http://127.0.0.1:${server.address().port}`;
  return {
    db,
    baseUrl,
    async close() {
      server.closeAllConnections();
      await new Promise((resolve, reject) => server.close(error => error ? reject(error) : resolve()));
      db.close();
    }
  };
}

async function issueCode(baseUrl) {
  const response = await fetch(`${baseUrl}/v1/admin/pc-codes`, { method: 'POST' });
  assert.equal(response.status, 200);
  return (await response.json()).code;
}

async function registerPc(baseUrl, clientId, code) {
  return fetch(`${baseUrl}/v1/launcher/pc/register`, {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ clientId, code, name: `Test ${clientId}` })
  });
}

test('registration code is single-use and device token authorizes status and heartbeat', async () => {
  const fixture = await createFixture();
  try {
    const code = await issueCode(fixture.baseUrl);
    const registration = await registerPc(fixture.baseUrl, 'pc-one', code);
    assert.equal(registration.status, 200);
    const registered = await registration.json();
    assert.ok(registered.deviceToken);

    const headers = { 'x-hvmc-device-token': registered.deviceToken };
    const status = await fetch(`${fixture.baseUrl}/v1/launcher/pc/status?clientId=pc-one`, { headers });
    assert.equal(status.status, 200);
    assert.equal((await status.json()).authorized, true);

    const heartbeat = await fetch(`${fixture.baseUrl}/v1/launcher/pc/heartbeat`, {
      method: 'POST',
      headers: { ...headers, 'content-type': 'application/json' },
      body: JSON.stringify({ clientId: 'pc-one', osVersion: 'test-os', launcherVersion: 'test' })
    });
    assert.equal(heartbeat.status, 200);
    assert.equal((await heartbeat.json()).online, true);

    const reused = await registerPc(fixture.baseUrl, 'pc-two', code);
    assert.equal(reused.status, 401);
  } finally {
    await fixture.close();
  }
});

test('two devices racing for one registration code cannot both register', async () => {
  const fixture = await createFixture();
  try {
    const code = await issueCode(fixture.baseUrl);
    const responses = await Promise.all([
      registerPc(fixture.baseUrl, 'race-pc-a', code),
      registerPc(fixture.baseUrl, 'race-pc-b', code)
    ]);
    const statuses = responses.map(response => response.status);
    assert.equal(statuses.filter(status => status === 200).length, 1);
    assert.ok(statuses.every(status => status === 200 || status === 401 || status === 409));
    const count = fixture.db.prepare('SELECT COUNT(*) AS count FROM pcs').get().count;
    assert.equal(count, 1);
  } finally {
    await fixture.close();
  }
});

test('invalid and blocked device credentials are rejected', async () => {
  const fixture = await createFixture();
  try {
    const code = await issueCode(fixture.baseUrl);
    const registration = await registerPc(fixture.baseUrl, 'blocked-pc', code);
    assert.equal(registration.status, 200);
    const registered = await registration.json();

    const invalid = await fetch(`${fixture.baseUrl}/v1/launcher/pc/status?clientId=blocked-pc`, {
      headers: { 'x-hvmc-device-token': 'not-the-device-token' }
    });
    assert.equal(invalid.status, 403);

    const blocked = await fetch(`${fixture.baseUrl}/v1/admin/pcs/${registered.pcId}`, {
      method: 'PATCH',
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify({ blocked: true })
    });
    assert.equal(blocked.status, 200);

    const status = await fetch(`${fixture.baseUrl}/v1/launcher/pc/status?clientId=blocked-pc`, {
      headers: { 'x-hvmc-device-token': registered.deviceToken }
    });
    assert.equal(status.status, 403);
    assert.equal((await status.json()).blocked, true);

    const heartbeat = await fetch(`${fixture.baseUrl}/v1/launcher/pc/heartbeat`, {
      method: 'POST',
      headers: { 'content-type': 'application/json', 'x-hvmc-device-token': registered.deviceToken },
      body: JSON.stringify({ clientId: 'blocked-pc' })
    });
    assert.equal(heartbeat.status, 403);
  } finally {
    await fixture.close();
  }
});
