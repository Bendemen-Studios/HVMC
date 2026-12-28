import test from 'node:test';
import assert from 'node:assert/strict';
import express from 'express';
import Database from 'better-sqlite3';
import { registerPasswordReset } from '../password-reset.js';

test('password reset uses trusted origin and invalidates outstanding tokens when account changes', async () => {
  const db = new Database(':memory:');
  db.exec(`CREATE TABLE organization_admins(username TEXT PRIMARY KEY,email TEXT,password_hash TEXT,active INTEGER);
    CREATE TABLE pool_meta(key TEXT PRIMARY KEY,value TEXT);
    CREATE TABLE admin_sessions(username TEXT);
    INSERT INTO organization_admins VALUES('school','school@example.test','old',1);`);
  let mail;
  const app = express();
  app.use(express.json());
  registerPasswordReset(app, db, {
    requirePcRead: () => false, adminUsername: 'root', adminEmail: 'root@example.test',
    allowedAdminEmails: [], sendEmail: async value => { mail = value; }
  });
  const server = app.listen(0, '127.0.0.1');
  await new Promise(resolve => server.once('listening', resolve));
  const base = 'http://127.0.0.1:' + server.address().port;
  const post = (path, body) => fetch(base + path, { method:'POST',
    headers:{'content-type':'application/json',host:'attacker.example.test'},body:JSON.stringify(body) });
  try {
    assert.equal((await post('/v1/admin/password-reset/request',{usernameOrEmail:'school'})).status,200);
    const link = new URL(mail.text.match(/https?:\/\/[^\s]+/)[0]);
    assert.equal(link.origin, new URL(process.env.PUBLIC_BASE_URL || 'https://accounts.hvmc.nl').origin);
    const token = link.searchParams.get('reset');
    assert.ok(token);
    db.prepare("UPDATE organization_admins SET email='new@example.test' WHERE username='school'").run();
    assert.equal((await post('/v1/admin/password-reset/complete',{token,password:'new-password-123'})).status,400);
    assert.equal(db.prepare("SELECT password_hash FROM organization_admins WHERE username='school'").get().password_hash,'old');
  } finally { await new Promise(resolve=>server.close(resolve)); db.close(); }
});
