import test from 'node:test';
import assert from 'node:assert/strict';
import express from 'express';
import Database from 'better-sqlite3';
import { registerPcManagement, launcherUpdateStatus } from '../pc-management.js';
import { initializePcLicenses, licenseUsage } from '../pc-licenses.js';

async function createFixture() {
  const app = express();
  app.use(express.json());
  const db = new Database(':memory:');
  db.pragma('foreign_keys = ON');
  db.exec(`
    CREATE TABLE accounts (id INTEGER PRIMARY KEY, slot TEXT, label TEXT, microsoft_username TEXT, organization_id INTEGER);
    CREATE TABLE leases (id TEXT PRIMARY KEY, account_id INTEGER, client_id TEXT, expires_at TEXT);
  `);
  const authorize = (req, res) => {
    const role = String(req.headers['x-test-role'] || 'admin');
    if (role === 'unauthorized') { res.status(401).json({ error: 'unauthorized' }); return false; }
    req.adminPrincipal = {
      username: 'test',
      role,
      organizationId: req.headers['x-test-org'] ? Number(req.headers['x-test-org']) : null
    };
    return true;
  };
  const requireSuperAdmin = (req, res) => {
    if (!authorize(req, res)) return false;
    if (req.adminPrincipal.role !== 'admin') { res.status(403).json({ error: 'forbidden' }); return false; }
    return true;
  };
  const requirePcWrite = (req, res) => {
    if (!authorize(req, res)) return false;
    if (req.adminPrincipal.role === 'org_viewer') { res.status(403).json({ error: 'read only' }); return false; }
    return true;
  };
  registerPcManagement(app, db, {
    requireAdmin: requireSuperAdmin,
    requirePcRead: authorize,
    requirePcWrite,
    reservedAdminUsername: 'test-root'
  });
  // Probe the same device middleware used by every launcher lease endpoint.
  app.post('/v1/launcher/lease/test', (req, res) => res.json({ ok: true }));
  db.prepare('UPDATE pc_license_limits SET seat_limit=100 WHERE scope_id=0').run();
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

function adminHeaders(role = 'admin', organizationId = null) {
  return {
    ...(role ? { 'x-test-role': role } : {}),
    ...(organizationId !== null ? { 'x-test-org': String(organizationId) } : {})
  };
}

async function issueOrgCode(baseUrl, organizationId, role = 'org_admin') {
  const quota = await fetch(`${baseUrl}/v1/admin/pc-licenses`, {method:'PUT',headers:{'content-type':'application/json'},body:JSON.stringify({organizationId,limit:10})});
  assert.equal(quota.status,200);
  const response = await fetch(`${baseUrl}/v1/admin/pc-codes`, {
    method: 'POST',
    headers: adminHeaders(role, organizationId)
  });
  assert.equal(response.status, 200);
  return (await response.json()).code;
}

test('organization administrators can only see and manage their own PCs', async () => {
  const fixture = await createFixture();
  try {
    const orgA = Number(fixture.db.prepare('INSERT INTO organizations(name,created_at) VALUES(?,?)').run('School A', new Date().toISOString()).lastInsertRowid);
    const orgB = Number(fixture.db.prepare('INSERT INTO organizations(name,created_at) VALUES(?,?)').run('School B', new Date().toISOString()).lastInsertRowid);

    const codeA = await issueOrgCode(fixture.baseUrl, orgA);
    const codeB = await issueOrgCode(fixture.baseUrl, orgB);
    const [registeredA, registeredB] = await Promise.all([
      registerPc(fixture.baseUrl, 'school-a-pc', codeA),
      registerPc(fixture.baseUrl, 'school-b-pc', codeB)
    ]);
    assert.equal(registeredA.status, 200);
    assert.equal(registeredB.status, 200);
    const pcA = await registeredA.json();
    const pcB = await registeredB.json();

    const listA = await fetch(`${fixture.baseUrl}/v1/admin/pcs`, { headers: adminHeaders('org_admin', orgA) });
    assert.equal(listA.status, 200);
    const visibleA = (await listA.json()).pcs;
    assert.deepEqual(visibleA.map(pc => pc.client_id), ['school-a-pc']);

    const orgListA = await fetch(`${fixture.baseUrl}/v1/admin/organizations`, { headers: adminHeaders('org_admin', orgA) });
    assert.equal(orgListA.status, 200);
    assert.deepEqual((await orgListA.json()).organizations.map(org => org.id), [orgA]);

    const crossOrgPatch = await fetch(`${fixture.baseUrl}/v1/admin/pcs/${pcB.pcId}`, {
      method: 'PATCH',
      headers: { ...adminHeaders('org_admin', orgA), 'content-type': 'application/json' },
      body: JSON.stringify({ blocked: true })
    });
    assert.equal(crossOrgPatch.status, 404);

    const crossOrgDelete = await fetch(`${fixture.baseUrl}/v1/admin/pcs/${pcB.pcId}`, {
      method: 'DELETE',
      headers: adminHeaders('org_admin', orgA)
    });
    assert.equal(crossOrgDelete.status, 404);

    const movePc = await fetch(`${fixture.baseUrl}/v1/admin/pcs/${pcA.pcId}`, {
      method: 'PATCH',
      headers: { ...adminHeaders('org_admin', orgA), 'content-type': 'application/json' },
      body: JSON.stringify({ organizationId: orgB })
    });
    assert.equal(movePc.status, 403);
  } finally {
    await fixture.close();
  }
});

test('organization viewers are read-only and cannot issue registration codes', async () => {
  const fixture = await createFixture();
  try {
    const orgId = Number(fixture.db.prepare('INSERT INTO organizations(name,created_at) VALUES(?,?)').run('Viewer School', new Date().toISOString()).lastInsertRowid);
    const read = await fetch(`${fixture.baseUrl}/v1/admin/pcs`, { headers: adminHeaders('org_viewer', orgId) });
    assert.equal(read.status, 200);

    const code = await fetch(`${fixture.baseUrl}/v1/admin/pc-codes`, {
      method: 'POST',
      headers: adminHeaders('org_viewer', orgId)
    });
    assert.equal(code.status, 403);

    const createOrg = await fetch(`${fixture.baseUrl}/v1/admin/organizations`, {
      method: 'POST',
      headers: { ...adminHeaders('org_viewer', orgId), 'content-type': 'application/json' },
      body: JSON.stringify({ name: 'Not allowed' })
    });
    assert.equal(createOrg.status, 403);
  } finally {
    await fixture.close();
  }
});

test('super administrators can create organization admins without exposing password hashes', async () => {
  const fixture = await createFixture();
  try {
    const orgId = Number(fixture.db.prepare('INSERT INTO organizations(name,created_at) VALUES(?,?)').run('Managed School', new Date().toISOString()).lastInsertRowid);
    const response = await fetch(`${fixture.baseUrl}/v1/admin/organizations/${orgId}/admins`, {
      method: 'POST',
      headers: { ...adminHeaders('admin'), 'content-type': 'application/json' },
      body: JSON.stringify({
        username: 'school.manager',
        email: 'manager@example.org',
        password: 'a-long-test-password-123',
        role: 'org_admin'
      })
    });
    assert.equal(response.status, 201);
    const created = await response.json();
    assert.equal(created.role, 'org_admin');
    assert.equal('password_hash' in created, false);

    const stored = fixture.db.prepare('SELECT password_hash FROM organization_admins WHERE username=?').get('school.manager');
    assert.ok(stored.password_hash.startsWith('scrypt$'));
    assert.notEqual(stored.password_hash, 'a-long-test-password-123');

    const listing = await fetch(`${fixture.baseUrl}/v1/admin/organizations/${orgId}/admins`, { headers: adminHeaders('admin') });
    assert.equal(listing.status, 200);
    assert.equal((await listing.json()).admins.length, 1);

    const reserved = await fetch(`${fixture.baseUrl}/v1/admin/organizations/${orgId}/admins`, {
      method: 'POST',
      headers: { ...adminHeaders('admin'), 'content-type': 'application/json' },
      body: JSON.stringify({
        username: 'test-root',
        email: 'reserved@example.org',
        password: 'a-long-test-password-456',
        role: 'org_admin'
      })
    });
    assert.equal(reserved.status, 409);
  } finally {
    await fixture.close();
  }
});

test('organizations cannot be deleted while they own accounts', async () => {
  const fixture = await createFixture();
  try {
    const orgId = Number(fixture.db.prepare('INSERT INTO organizations(name,created_at) VALUES(?,?)').run('Account School', new Date().toISOString()).lastInsertRowid);
    fixture.db.prepare('INSERT INTO accounts (slot,label,organization_id) VALUES (?,?,?)').run('school-01', 'School account', orgId);

    const response = await fetch(`${fixture.baseUrl}/v1/admin/organizations/${orgId}`, {
      method: 'DELETE',
      headers: adminHeaders('admin')
    });
    assert.equal(response.status, 409);
    assert.ok(fixture.db.prepare('SELECT 1 FROM organizations WHERE id=?').get(orgId));
    assert.ok(fixture.db.prepare('SELECT 1 FROM accounts WHERE organization_id=?').get(orgId));
  } finally {
    await fixture.close();
  }
});


test('license migration preserves existing devices, accounts, pending codes and limits on rerun', async () => {
  const fixture = await createFixture();
  try {
    const db = fixture.db;
    const org = Number(db.prepare('INSERT INTO organizations(name,created_at) VALUES(?,?)').run('Legacy',new Date().toISOString()).lastInsertRowid);
    const stamp = new Date().toISOString();
    db.prepare('INSERT INTO accounts(slot,label,organization_id) VALUES(?,?,?)').run('001','Microsoft account',org);
    db.prepare('INSERT INTO pcs(client_id,name,device_token_hash,organization_id,blocked,created_at) VALUES(?,?,?,?,?,?)').run('old-pc','Old PC','old-hash',org,0,stamp);
    db.prepare('INSERT INTO pcs(client_id,name,device_token_hash,organization_id,blocked,created_at) VALUES(?,?,?,?,?,?)').run('blocked-pc','Blocked PC','blocked-hash',org,1,stamp);
    db.prepare('INSERT INTO pcs(client_id,name,device_token_hash,organization_id,deleted,created_at) VALUES(?,?,?,?,?,?)').run('deleted-pc','Deleted PC','deleted-hash',org,1,stamp);
    db.prepare('INSERT INTO pc_auth_codes(code_hash,expires_at,created_at,organization_id) VALUES(?,?,?,?)').run('pending',new Date(Date.now()+3600000).toISOString(),stamp,org);
    db.exec('DROP TABLE pc_license_limits; DROP TABLE pc_license_migrations;');
    initializePcLicenses(db);
    assert.deepEqual(licenseUsage(db,org),{organizationId:org,limit:3,assigned:2,reserved:1,available:0});
    assert.equal(db.prepare('SELECT device_token_hash FROM pcs WHERE client_id=?').get('old-pc').device_token_hash,'old-hash');
    assert.equal(db.prepare('SELECT blocked FROM pcs WHERE client_id=?').get('blocked-pc').blocked,1);
    assert.equal(db.prepare('SELECT COUNT(*) AS n FROM accounts').get().n,1);
    db.prepare('UPDATE pc_license_limits SET seat_limit=100 WHERE scope_id=?').run(org);
    initializePcLicenses(db);
    assert.equal(licenseUsage(db,org).limit,100);
  } finally { await fixture.close(); }
});

test('organization license reservation, redemption, expiration, revocation and scope isolation', async () => {
  const fixture = await createFixture();
  try {
    const org = Number(fixture.db.prepare('INSERT INTO organizations(name,created_at) VALUES(?,?)').run('School quota',new Date().toISOString()).lastInsertRowid);
    const other = Number(fixture.db.prepare('INSERT INTO organizations(name,created_at) VALUES(?,?)').run('Other school',new Date().toISOString()).lastInsertRowid);
    const request = (path, method, body, role='admin', scope=null) => fetch(fixture.baseUrl+path,{method,headers:{...adminHeaders(role,scope),'content-type':'application/json'},...(body===undefined?{}:{body:JSON.stringify(body)})});
    const quota = (limit,role='admin') => request('/v1/admin/pc-licenses','PUT',{organizationId:org,limit},role,org);
    const issue = () => request('/v1/admin/pc-codes','POST',{},'org_admin',org);
    assert.equal((await issue()).status,409);
    assert.equal((await quota(2,'org_admin')).status,403);
    assert.equal((await quota(2)).status,200);
    assert.equal((await request('/v1/admin/pc-codes','POST',{organizationId:other},'org_admin',org)).status,403);
    const attempts = await Promise.all([issue(),issue(),issue()]);
    assert.equal(attempts.filter(x=>x.status===200).length,2);
    const [a,b]=await Promise.all(attempts.filter(x=>x.ok).map(x=>x.json()));
    assert.equal(a.activationPath,'/activate.html#'+a.code);
    assert.equal(licenseUsage(fixture.db,org).reserved,2);
    assert.equal((await quota(1)).status,409);
    assert.equal((await request('/v1/admin/pc-codes/'+b.id,'DELETE',undefined,'org_admin',other)).status,404);
    assert.equal((await request('/v1/admin/pc-codes/'+b.id,'DELETE',undefined,'org_admin',org)).status,200);
    assert.equal((await registerPc(fixture.baseUrl,'revoked',b.code)).status,401);
    const registered = await registerPc(fixture.baseUrl,'licensed',a.code);
    assert.equal(registered.status,200);
    const pc=await registered.json();
    assert.equal(licenseUsage(fixture.db,org).assigned,1);
    const next=await (await issue()).json();
    fixture.db.prepare('UPDATE pc_auth_codes SET expires_at=? WHERE id=?').run('2000-01-01T00:00:00.000Z',next.id);
    assert.equal(licenseUsage(fixture.db,org).available,1);
    assert.equal((await registerPc(fixture.baseUrl,'expired',next.code)).status,401);
    assert.equal((await request('/v1/admin/pcs/'+pc.pcId,'PATCH',{blocked:true},'org_admin',org)).status,200);
    assert.equal(licenseUsage(fixture.db,org).assigned,1);
    assert.equal((await request('/v1/admin/pcs/'+pc.pcId,'PATCH',{organizationId:other})).status,409);
    assert.equal((await request('/v1/admin/pcs/'+pc.pcId,'DELETE',undefined,'org_admin',org)).status,200);
    assert.equal(licenseUsage(fixture.db,org).available,2);
    const r=await request('/v1/admin/pc-licenses','GET',undefined,'org_viewer',org);
    assert.deepEqual((await r.json()).licenses.map(x=>x.organizationId),[org]);
  } finally { await fixture.close(); }
});

test('unlimited quota reserves and assigns seats without a cap; finite conversion cannot undercut usage', async () => {
  const f=await createFixture();
  try {
    const put=limit=>fetch(f.baseUrl+'/v1/admin/pc-licenses',{method:'PUT',headers:{'content-type':'application/json'},body:JSON.stringify({organizationId:null,limit})});
    assert.equal((await put(null)).status,200);
    assert.equal(licenseUsage(f.db,null).available,null);
    const code=await issueCode(f.baseUrl);
    assert.equal((await registerPc(f.baseUrl,'unlimited-pc',code)).status,200);
    await issueCode(f.baseUrl);
    assert.equal(licenseUsage(f.db,null).limit,null);
    assert.equal((await put(1)).status,409);
    assert.equal((await put(2)).status,200);
    assert.equal(licenseUsage(f.db,null).available,0);
  } finally {await f.close();}
});


test('school admin revokes an active PC license, releases its seat and lease, and invalidates the old token', async () => {
  const f = await createFixture();
  try {
    const org = Number(f.db.prepare('INSERT INTO organizations(name,created_at) VALUES(?,?)').run('School revoke',new Date().toISOString()).lastInsertRowid);
    const other = Number(f.db.prepare('INSERT INTO organizations(name,created_at) VALUES(?,?)').run('Other school revoke',new Date().toISOString()).lastInsertRowid);
    const code = await issueOrgCode(f.baseUrl, org);
    f.db.prepare('UPDATE pc_license_limits SET seat_limit=1 WHERE scope_id=?').run(org);
    const pc = await (await registerPc(f.baseUrl,'revoked-school-pc',code)).json();
    const device = token => ({'content-type':'application/json','x-hvmc-device-token':token,'x-hvmc-client-id':'revoked-school-pc'});
    const heartbeat = (path, token=pc.deviceToken) => fetch(f.baseUrl+path,{method:'POST',headers:device(token),body:JSON.stringify({clientId:'revoked-school-pc'})});
    const revoke = (role,scope) => fetch(f.baseUrl+'/v1/admin/pcs/'+pc.pcId,{method:'DELETE',headers:adminHeaders(role,scope)});
    f.db.prepare('INSERT INTO accounts(id,slot,label,organization_id) VALUES(1,?,?,?)').run('001','Linked account',org);
    f.db.prepare('INSERT INTO leases(id,account_id,client_id,expires_at) VALUES(?,?,?,?)').run('active-lease',1,'revoked-school-pc',new Date(Date.now()+60000).toISOString());
    assert.equal((await heartbeat('/v1/launcher/pc/heartbeat')).status,200);
    assert.equal((await heartbeat('/v1/launcher/lease/test')).status,200);
    assert.equal(licenseUsage(f.db,org).available,0);
    assert.equal((await revoke('org_viewer',org)).status,403);
    assert.equal((await revoke('org_admin',other)).status,404);
    assert.equal(f.db.prepare('SELECT COUNT(*) AS n FROM leases').get().n,1);
    const result = await revoke('org_admin',org);
    assert.equal(result.status,200);
    const usage = await result.json();
    assert.equal(usage.releasedLeases,1);
    assert.equal(usage.available,1);
    assert.equal(f.db.prepare('SELECT COUNT(*) AS n FROM leases').get().n,0);
    assert.equal(f.db.prepare('SELECT COUNT(*) AS n FROM accounts').get().n,1);
    assert.equal((await revoke('org_admin',org)).status,404);
    for(const path of ['/v1/launcher/pc/heartbeat','/v1/launcher/lease/test']){
      const response=await heartbeat(path);
      assert.equal(response.status,403);
      assert.deepEqual(await response.json(),{error:'Deze PC-licentie is ingetrokken.',blocked:true,codeRequired:true,licenseRevoked:true});
    }
    const status=await fetch(f.baseUrl+'/v1/launcher/pc/status?clientId=revoked-school-pc',{headers:device(pc.deviceToken)});
    assert.equal(status.status,404);
    assert.equal((await status.json()).codeRequired,true);
    const invitation=await fetch(f.baseUrl+'/v1/admin/pc-codes',{method:'POST',headers:adminHeaders('org_admin',org)});
    assert.equal(invitation.status,200);
    const next=await invitation.json();
    assert.equal(licenseUsage(f.db,org).available,0);
    assert.equal((await registerPc(f.baseUrl,'revoked-school-pc',code)).status,401);
    const fresh=await (await registerPc(f.baseUrl,'revoked-school-pc',next.code)).json();
    assert.equal(fresh.pcId,pc.pcId);
    assert.notEqual(fresh.deviceToken,pc.deviceToken);
    const stale=await heartbeat('/v1/launcher/lease/test');
    assert.equal(stale.status,403);
    assert.equal((await stale.json()).blocked,true);
    assert.equal((await heartbeat('/v1/launcher/pc/heartbeat',fresh.deviceToken)).status,200);
    assert.equal(licenseUsage(f.db,org).assigned,1);
  } finally { await f.close(); }
});

test('production server isolates organization sessions from the central pool, including direct pages and stale leases', async () => {
  const { spawn } = await import('node:child_process');
  const { mkdtemp, rm } = await import('node:fs/promises');
  const { tmpdir } = await import('node:os');
  const { join } = await import('node:path');
  const { createHash } = await import('node:crypto');
  const dir = await mkdtemp(join(tmpdir(),'hvmc-tenant-'));
  const dbPath = join(dir,'test.db');
  const hash = value => createHash('sha256').update(value).digest('hex');
  const child = spawn(process.execPath,['server.js'],{
    cwd:new URL('../',import.meta.url),
    env:{...process.env,PORT:'0',DB_PATH:dbPath,MICROSOFT_CLIENT_ID:'test-client',ADMIN_USERNAME:'test-root',ADMIN_PASSWORD_HASH:'unused',POOL_ENCRYPTION_KEY:Buffer.alloc(32).toString('base64'),ADMIN_TOKEN:''},
    stdio:['ignore','pipe','pipe']
  });
  let db;
  try {
    const port = await new Promise((resolve,reject)=>{
      const timer=setTimeout(()=>reject(new Error('server startup timeout')),10000);
      child.stdout.on('data',chunk=>{
        const match=String(chunk).match(/listening on 127\.0\.0\.1:(\d+)/);
        if(match){clearTimeout(timer);resolve(Number(match[1]));}
      });
      child.once('error',error=>{clearTimeout(timer);reject(error);});
      child.once('exit',code=>{clearTimeout(timer);reject(new Error('server exited '+code));});
    });
    db=new Database(dbPath);
    const stamp=new Date().toISOString(),future=new Date(Date.now()+3600000).toISOString();
    db.prepare("INSERT INTO organizations(id,name,created_at) VALUES (10,'School A',?),(20,'School B',?)").run(stamp,stamp);
    db.prepare("INSERT INTO organization_admins(organization_id,username,email,password_hash,role,created_at) VALUES (10,'school','school@example.test','unused','org_admin',?)").run(stamp);
    const session=db.prepare('INSERT INTO admin_sessions(token_hash,username,role,expires_at,created_at,organization_id) VALUES (?,?,?,?,?,?)');
    session.run(hash('school-token'),'school','org_admin',future,stamp,10);
    session.run(hash('root-token'),'test-root','admin',future,stamp,null);
    session.run(hash('orphan-token'),'school','org_admin',future,stamp,null);
    const insertPc=db.prepare('INSERT INTO pcs(client_id,name,device_token_hash,organization_id,created_at) VALUES(?,?,?,?,?)');
    const pc=insertPc.run('school-pc','School PC',hash('device-token'),10,stamp).lastInsertRowid;
    const central=insertPc.run('central-pc','Central PC',hash('central-device'),null,stamp).lastInsertRowid;
    const account=db.prepare('SELECT id FROM accounts WHERE organization_id IS NULL LIMIT 1').get().id;
    db.prepare('INSERT INTO leases(id,account_id,client_id,acquired_at,heartbeat_at,expires_at) VALUES(?,?,?,?,?,?)').run('bad-lease',account,'school-pc',stamp,stamp,future);
    const base='http://127.0.0.1:'+port, auth={Authorization:'Bearer school-token'};
    for(const [method,path] of [['GET','/v1/status'],['GET','/v1/admin/releases'],['POST','/v1/admin/accounts'],['PATCH','/v1/admin/accounts/'+account],['DELETE','/v1/admin/accounts/'+account],['POST','/v1/admin/accounts/'+account+'/link/start'],['PUT','/v1/admin/pc-licenses']]){
      const r=await fetch(base+path,{method,headers:auth});assert.equal(r.status,403,path);
    }
    for(const path of ['/admin','/admin.html','/org-admins.html']){
      const r=await fetch(base+path,{headers:{Cookie:'hvmc_admin_session=school-token'},redirect:'manual'});
      assert.equal(r.status,302,path);assert.equal(r.headers.get('location'),'/admin/pcs');
    }
    assert.equal((await fetch(base+'/v1/status',{headers:{Authorization:'Bearer invalid',Cookie:'hvmc_admin_session=root-token'}})).status,401);
    assert.equal((await fetch(base+'/v1/admin/pcs',{headers:{Authorization:'Bearer orphan-token'}})).status,401);
    assert.equal((await fetch(base+'/v1/status',{headers:{Authorization:'Bearer root-token'}})).status,200);
    const insertAccount=db.prepare('INSERT INTO accounts(slot,label,enabled,created_at,organization_id,microsoft_oid,microsoft_username,microsoft_refresh_token_enc) VALUES(?,?,1,?,?,?,?,?)');
    const ownAccount=insertAccount.run('own-slot','Own Minecraft',stamp,10,'own-oid','own@example.test','secret-token').lastInsertRowid;
    insertAccount.run('other-slot','Other Minecraft',stamp,20,'other-oid','other@example.test','other-secret');
    const scopedPath='/v1/admin/organization/accounts';
    const ownResponse=await fetch(base+scopedPath+'?organizationId=20',{headers:auth});
    assert.equal(ownResponse.status,200);
    const own=await ownResponse.json();
    assert.deepEqual(own.accounts.map(x=>x.id),[Number(ownAccount)]);
    assert.equal(own.accounts[0].microsoft_username,'own@example.test');
    assert.equal(own.accounts[0].linked,1);
    assert.ok(!JSON.stringify(own).includes('secret-token'));
    assert.ok(!('microsoft_oid' in own.accounts[0]));
    assert.equal((await fetch(base+'/v1/admin/accounts/'+ownAccount,{method:'PATCH',headers:auth})).status,403);
    assert.equal((await fetch(base+scopedPath,{headers:{Authorization:'Bearer orphan-token'}})).status,401);
    assert.equal((await fetch(base+scopedPath,{headers:{Authorization:'Bearer root-token'}})).status,403);
    db.prepare("INSERT INTO organization_admins(organization_id,username,email,password_hash,role,created_at) VALUES (10,'viewer','viewer@example.test','unused','org_viewer',?)").run(stamp);
    session.run(hash('viewer-token'),'viewer','org_viewer',future,stamp,10);
    const viewer=await fetch(base+scopedPath,{headers:{Authorization:'Bearer viewer-token'}});
    assert.equal(viewer.status,200);
    assert.deepEqual((await viewer.json()).accounts.map(x=>x.id),[Number(ownAccount)]);
    const pcs=await (await fetch(base+'/v1/admin/pcs',{headers:auth})).json();
    assert.equal(pcs.pcs.length,1);assert.equal(pcs.pcs[0].id,Number(pc));assert.equal(pcs.pcs[0].account_label,null);assert.equal(pcs.pcs[0].lease_id,null);
    const licenses=await (await fetch(base+'/v1/admin/pc-licenses',{headers:auth})).json();
    assert.deepEqual(licenses.licenses.map(x=>x.organizationId),[10]);
    assert.equal((await fetch(base+'/v1/admin/pcs/'+central,{method:'DELETE',headers:auth})).status,404);
    assert.equal((await fetch(base+'/v1/admin/pcs/'+pc,{method:'PATCH',headers:{...auth,'content-type':'application/json'},body:JSON.stringify({organizationId:null})})).status,403);
    // Pupils behind the same NAT must have independent heartbeat limits.
    db.prepare('DELETE FROM leases WHERE id=?').run('bad-lease');
    const insertLease=db.prepare('INSERT INTO leases(id,account_id,client_id,acquired_at,heartbeat_at,expires_at) VALUES(?,?,?,?,?,?)');
    insertLease.run('school-lease',ownAccount,'school-pc',stamp,stamp,future);
    insertLease.run('central-lease',account,'central-pc',stamp,stamp,future);
    const heartbeat=(clientId,leaseId,token)=>fetch(base+'/v1/launcher/lease/heartbeat',{
      method:'POST',headers:{'content-type':'application/json','x-hvmc-device-token':token},
      body:JSON.stringify({clientId,leaseId})
    });
    for(let i=0;i<20;i++){
      assert.equal((await heartbeat('school-pc','school-lease','device-token')).status,200);
      assert.equal((await heartbeat('central-pc','central-lease','central-device')).status,200);
    }
    for(let i=0;i<10;i++) assert.equal((await heartbeat('school-pc','school-lease','device-token')).status,200);
    assert.equal((await heartbeat('school-pc','school-lease','device-token')).status,429);
    const renewed=await heartbeat('central-pc','central-lease','central-device');
    assert.equal(renewed.status,200);
    assert.ok((await renewed.json()).leaseTtlSeconds>=15);
    const registrationBefore=db.prepare('SELECT device_token_hash,deleted,blocked,organization_id FROM pcs WHERE client_id=?').get('central-pc');
    const released=await fetch(base+'/v1/launcher/lease/release',{
      method:'POST',headers:{'content-type':'application/json','x-hvmc-device-token':'central-device'},
      body:JSON.stringify({clientId:'central-pc',leaseId:'central-lease'})
    });
    assert.equal(released.status,200);
    assert.equal(db.prepare('SELECT id FROM leases WHERE id=?').get('central-lease'),undefined);
    assert.deepEqual(db.prepare('SELECT device_token_hash,deleted,blocked,organization_id FROM pcs WHERE client_id=?').get('central-pc'),registrationBefore);
    const ended=await heartbeat('central-pc','central-lease','central-device');
    assert.equal(ended.status,403);
    const endedBody=await ended.json();assert.equal(endedBody.leaseEnded,true);assert.equal(endedBody.licenseRevoked,undefined);assert.equal(endedBody.codeRequired,undefined);
    const stillRegistered=await fetch(base+'/v1/launcher/pc/status?clientId=central-pc',{headers:{'x-hvmc-device-token':'central-device'}});
    assert.equal(stillRegistered.status,200);assert.equal((await stillRegistered.json()).authorized,true);
    db.prepare("UPDATE organization_admins SET active=0 WHERE username='school'").run();
    assert.equal((await fetch(base+'/v1/admin/pcs',{headers:auth})).status,401);
  } finally {
    db?.close();child.kill();await new Promise(resolve=>{if(child.exitCode!==null||child.signalCode!==null)resolve();else child.once('exit',resolve);});await rm(dir,{recursive:true,force:true});
  }
});

 test('fleet tracker compares numeric versions without implying installation', () => {
  const approved = {version:'3.108',allowDowngrade:false};
  assert.equal(launcherUpdateStatus('3.99', approved),'behind');
  assert.equal(launcherUpdateStatus('3.78', approved),'behind');
  assert.equal(launcherUpdateStatus('3.108.0.0', approved),'current');
  assert.equal(launcherUpdateStatus('3.109', approved),'ahead');
  assert.equal(launcherUpdateStatus('3.109', {...approved,allowDowngrade:true}),'downgrade_approved');
  assert.equal(launcherUpdateStatus('garbage', approved),'unknown');
  assert.equal(launcherUpdateStatus('3.108', null),'no_release');
  assert.equal(launcherUpdateStatus('3.108', approved,true),'blocked');
});

test('fleet status uses the approved release and last reported version', async () => {
  const f = await createFixture();
  try {
    f.db.exec(`CREATE TABLE release_versions(id INTEGER PRIMARY KEY, version TEXT);
      CREATE TABLE release_channels(channel TEXT, current_release_id INTEGER, allow_downgrade INTEGER);
      INSERT INTO release_versions VALUES(1,'3.108');
      INSERT INTO release_channels VALUES('launcher',1,0);`);
    const code = await issueCode(f.baseUrl);
    const r=await registerPc(f.baseUrl,'fleet-pc',code);
    const d=await r.json();
    const headers={'content-type':'application/json','x-hvmc-device-token':d.deviceToken};
    await fetch(f.baseUrl+'/v1/launcher/pc/heartbeat',{method:'POST',headers,body:JSON.stringify({clientId:'fleet-pc',launcherVersion:'3.99'})});
    let result=await (await fetch(f.baseUrl+'/v1/admin/pcs')).json();
    assert.deepEqual(result.launcherRelease,{version:'3.108',allowDowngrade:false});
    assert.equal(result.pcs[0].launcherUpdateStatus,'behind');
    await fetch(f.baseUrl+'/v1/launcher/pc/heartbeat',{method:'POST',headers,body:JSON.stringify({clientId:'fleet-pc',launcherVersion:'3.108'})});
    result=await (await fetch(f.baseUrl+'/v1/admin/pcs')).json();
    assert.equal(result.pcs[0].launcherUpdateStatus,'current');
  } finally { await f.close(); }
});

test('updater reports use the PC token, remain separate from launcher heartbeat, and respect organization scope', async () => {
  const f=await createFixture();
  try {
    const d=await (await registerPc(f.baseUrl,'tracker-pc',await issueCode(f.baseUrl))).json();
    const before=f.db.prepare('SELECT last_seen_at FROM pcs WHERE client_id=?').get('tracker-pc').last_seen_at;
    const report={clientId:'tracker-pc',installedVersion:'3.108',agentVersion:'3.109',approvedVersion:'3.108',state:'current'};
    const send=(token,body=report)=>fetch(f.baseUrl+'/v1/launcher/pc/update-status',{method:'POST',headers:{'content-type':'application/json','x-hvmc-device-token':token},body:JSON.stringify(body)});
    assert.equal((await send('invalid')).status,403);
    assert.equal((await send(d.deviceToken,{...report,state:'arbitrary'})).status,400);
    assert.equal((await send(d.deviceToken)).status,200);
    const pc=f.db.prepare('SELECT last_seen_at,launcher_version FROM pcs WHERE client_id=?').get('tracker-pc');
    assert.equal(pc.last_seen_at,before);
    assert.equal(pc.launcher_version,null);
    let list=await (await fetch(f.baseUrl+'/v1/admin/pcs')).json();
    assert.equal(list.pcs[0].agentInstalledVersion,'3.108');
    assert.equal(list.pcs[0].agentOnline,true);
    const org=f.db.prepare('INSERT INTO organizations(name,created_at) VALUES(?,?)').run('Other school',new Date().toISOString()).lastInsertRowid;
    const other=await (await fetch(f.baseUrl+'/v1/admin/pcs',{headers:{'x-test-role':'org_admin','x-test-org':String(org)}})).json();
    assert.equal(other.pcs.length,0);
    f.db.prepare('UPDATE pcs SET organization_id=? WHERE client_id=?').run(org,'tracker-pc');
    const own=await (await fetch(f.baseUrl+'/v1/admin/pcs',{headers:{'x-test-role':'org_admin','x-test-org':String(org)}})).json();
    assert.equal(own.pcs[0].agentVersion,'3.109');
    f.db.prepare('UPDATE pcs SET blocked=1 WHERE client_id=?').run('tracker-pc');
    assert.equal((await send(d.deviceToken)).status,403);
  } finally { await f.close(); }
});

test('remote update check is scoped, only available to writers, and acknowledged once by the PC token', async () => {
  const f=await createFixture();
  try {
    f.db.exec(`CREATE TABLE release_versions(id INTEGER PRIMARY KEY, version TEXT);
      CREATE TABLE release_channels(channel TEXT, current_release_id INTEGER, allow_downgrade INTEGER);
      INSERT INTO release_versions VALUES(1,'3.108');
      INSERT INTO release_channels VALUES('launcher',1,0);`);
    const d=await (await registerPc(f.baseUrl,'remote-pc',await issueCode(f.baseUrl))).json();
    const org=Number(f.db.prepare('INSERT INTO organizations(name,created_at) VALUES(?,?)').run('School',new Date().toISOString()).lastInsertRowid);
    f.db.prepare('UPDATE pcs SET organization_id=? WHERE id=?').run(org,d.pcId);
    const queue=(role,organization)=>fetch(f.baseUrl+'/v1/admin/pcs/'+d.pcId+'/check-update',{method:'POST',headers:{'x-test-role':role,'x-test-org':String(organization)}});
    const poll=token=>fetch(f.baseUrl+'/v1/launcher/pc/update-request',{method:'POST',headers:{'content-type':'application/json','x-hvmc-device-token':token},body:JSON.stringify({clientId:'remote-pc'})});
    assert.equal((await queue('org_admin',org+1)).status,404);
    assert.equal((await queue('org_viewer',org)).status,403);
    assert.equal((await queue('admin',0)).status,200);
    assert.equal((await queue('org_admin',org)).status,200);
    assert.equal((await poll('bad')).status,403);
    assert.deepEqual(await (await poll(d.deviceToken)).json(),{checkApprovedRelease:true});
    assert.deepEqual(await (await poll(d.deviceToken)).json(),{checkApprovedRelease:false});
    const rows=await (await fetch(f.baseUrl+'/v1/admin/pcs')).json();
    assert.ok(rows.pcs[0].updateAcknowledgedAt);
    f.db.prepare('UPDATE pcs SET blocked=1 WHERE id=?').run(d.pcId);
    assert.equal((await queue('org_admin',org)).status,409);
    assert.equal((await poll(d.deviceToken)).status,403);
  } finally { await f.close(); }
});
