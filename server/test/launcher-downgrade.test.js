import test from 'node:test';
import assert from 'node:assert/strict';
import { isLauncherDowngrade, isManagedLauncherVersion, registerReleaseManagement } from '../release-management.js';
import express from 'express';
import Database from 'better-sqlite3';

test('downgrade authorization compares numeric major/minor, not lexicographic versions', () => {
  assert.equal(isLauncherDowngrade('3.97','3.78'),true);
  assert.equal(isLauncherDowngrade('3.78','3.97'),false);
  assert.equal(isLauncherDowngrade('3.99','3.100'),false);
  assert.equal(isLauncherDowngrade('4.0','3.99'),true);
  assert.equal(isLauncherDowngrade('3.97','3.97'),false);
  assert.equal(isLauncherDowngrade(null,'3.78'),false);
});

test('existing published release does not authorize downgrade until explicitly selected', async () => {
  const db=new Database(':memory:');
  db.exec("CREATE TABLE release_channels(channel TEXT PRIMARY KEY,current_release_id INTEGER); INSERT INTO release_channels VALUES('launcher',NULL)");
  const app=express();
  registerReleaseManagement(app,db,{requireAdmin:()=>true});
  db.prepare("INSERT INTO release_versions(channel,version,source_ref,status,created_by,created_at,published_at) VALUES('launcher','3.81','v3.81','published','test','2026-01-01','2026-01-01')").run();
  db.exec("UPDATE release_channels SET current_release_id=1 WHERE channel='launcher'");
  const server=await new Promise(resolve=>{const s=app.listen(0,'127.0.0.1',()=>resolve(s))});
  try {
    const url='http://127.0.0.1:'+server.address().port+'/v1/launcher/releases/launcher/current';
    let response=await fetch(url);
    assert.equal((await response.json()).allowDowngrade,false);
    assert.match(response.headers.get('cache-control'),/no-store/);
    db.exec("UPDATE release_channels SET allow_downgrade=1 WHERE channel='launcher'");
    response=await fetch(url);
    assert.equal((await response.json()).allowDowngrade,true);
  } finally {server.closeAllConnections();await new Promise(resolve=>server.close(resolve));db.close();}
});


test('legacy versions remain historical but cannot be published or served for automatic installation', async () => {
  assert.equal(isManagedLauncherVersion('3.78'),false);
  assert.equal(isManagedLauncherVersion('3.80'),false);
  assert.equal(isManagedLauncherVersion('3.81'),true);
  assert.equal(isManagedLauncherVersion('3.100'),true);
  assert.equal(isManagedLauncherVersion('4.0'),true);
  const db=new Database(':memory:');
  const app=express();
  app.use(express.json());
  registerReleaseManagement(app,db,{requireAdmin:()=>true});
  db.prepare("INSERT INTO release_versions(channel,version,source_ref,status,created_by,created_at,published_at) VALUES('launcher','3.78','v3.78','published','test','2026-01-01','2026-01-01')").run();
  db.prepare("INSERT INTO release_versions(channel,version,source_ref,status,created_by,created_at) VALUES('launcher','3.80','v3.80','pending','test','2026-01-01')").run();
  db.exec("UPDATE release_channels SET current_release_id=1,allow_downgrade=1 WHERE channel='launcher'");
  const server=await new Promise(resolve=>{const s=app.listen(0,'127.0.0.1',()=>resolve(s))});
  const base='http://127.0.0.1:'+server.address().port;
  try {
    let response=await fetch(base+'/v1/launcher/releases/launcher/current');
    assert.equal(response.status,409);
    assert.equal((await response.json()).minimumManagedVersion,'3.81');
    response=await fetch(base+'/v1/admin/releases/2/publish',{method:'POST'});
    assert.equal(response.status,409);
    response=await fetch(base+'/v1/admin/releases',{method:'POST',headers:{'content-type':'application/json'},body:JSON.stringify({channel:'launcher',version:'3.79',sourceRef:'v3.79'})});
    assert.equal(response.status,400);
    response=await fetch(base+'/v1/admin/releases');
    const data=await response.json();
    assert.equal(data.releases.length,2);
    assert.ok(data.releases.every(x=>x.autoUpdateSupported===false));
    assert.equal(data.current.find(x=>x.channel==='launcher').currentReleaseId,1);
  } finally {server.closeAllConnections();await new Promise(resolve=>server.close(resolve));db.close();}
});
