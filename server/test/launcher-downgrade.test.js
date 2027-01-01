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

test('fleet rollout upgrades once, checks migration assets, preserves history and never downgrades', async () => {
  const { rolloutLauncherUpgrade } = await import('../release-management.js');
  const db = new Database(':memory:');
  const app = express();
  registerReleaseManagement(app, db, { requireAdmin:()=>true });
  db.prepare("INSERT INTO release_versions(channel,version,source_ref,status,created_by,created_at,published_at) VALUES('launcher','3.97','v3.97','published','test','2026-01-01','2026-01-01')").run();
  db.exec("UPDATE release_channels SET current_release_id=1 WHERE channel='launcher'");
  const checked = [];
  const validate = async (candidate, options) => { checked.push([candidate.sourceRef,options.requireMigrationAgent]); };
  try {
    await assert.rejects(rolloutLauncherUpgrade(db,'3.101',{validate:async()=>{throw Error('missing asset');}}),/missing asset/);
    assert.equal(db.prepare("SELECT current_release_id FROM release_channels WHERE channel='launcher'").get().current_release_id,1);
    const first = await rolloutLauncherUpgrade(db,'3.101',{validate});
    assert.equal(first.changed,true);
    assert.deepEqual(checked,[['v3.101',true]]);
    assert.equal(db.prepare("SELECT status FROM release_versions WHERE id=1").get().status,'superseded');
    const before = db.prepare("SELECT published_at FROM release_versions WHERE id=?").get(first.id).published_at;
    assert.equal((await rolloutLauncherUpgrade(db,'3.101',{validate})).changed,false);
    assert.equal(db.prepare("SELECT published_at FROM release_versions WHERE id=?").get(first.id).published_at,before);
    assert.equal(db.prepare("SELECT allow_downgrade FROM release_channels WHERE channel='launcher'").get().allow_downgrade,0);
    await rolloutLauncherUpgrade(db,'3.102',{validate});
    await assert.rejects(rolloutLauncherUpgrade(db,'3.101',{validate}),/downgrade/);
  } finally { db.close(); }
});


test('publishing a lower launcher automatically permits downgrades; later upgrade clears it', async () => {
  const db=new Database(':memory:');
  const app=express();
  app.use(express.json());
  registerReleaseManagement(app,db,{requireAdmin:(req,res)=>{if(req.get('Authorization')==='Bearer test-admin')return true;res.sendStatus(403);return false;},validateRelease:async()=>{}});
  const insert=db.prepare("INSERT INTO release_versions(channel,version,source_ref,status,created_by,created_at,published_at) VALUES('launcher',?,?,?,?,?,?)");
  insert.run('3.111','v3.111','published','test','2026-01-01','2026-01-01');
  insert.run('3.110','v3.110','superseded','test','2026-01-01','2026-01-01');
  insert.run('3.112','v3.112','pending','test','2026-01-01',null);
  db.exec("UPDATE release_channels SET current_release_id=1 WHERE channel='launcher'");
  const server=await new Promise(resolve=>{const s=app.listen(0,'127.0.0.1',()=>resolve(s))});
  const base='http://127.0.0.1:'+server.address().port;
  const current=async()=>await (await fetch(base+'/v1/launcher/releases/launcher/current')).json();
  const publish=async(id,body,authorized=true)=>await fetch(base+'/v1/admin/releases/'+id+'/publish',{method:'POST',headers:{'Content-Type':'application/json',...(authorized?{Authorization:'Bearer test-admin'}:{})},body:JSON.stringify(body)});
  try {
    assert.equal((await publish(2,{},false)).status,403);
    assert.equal((await current()).version,'3.111');
    let response=await publish(2,{});
    assert.equal(response.status,200);
    assert.equal((await response.json()).allowDowngrade,true);
    assert.equal((await current()).version,'3.110');
    assert.equal((await current()).allowDowngrade,true);
    response=await publish(3,{allowDowngrade:true});
    assert.equal(response.status,200);
    assert.equal((await current()).allowDowngrade,false);
    response=await publish(3,{allowDowngrade:true});
    assert.equal(response.status,200);
    assert.equal((await current()).allowDowngrade,true);
    response=await publish(2,{allowDowngrade:false});
    assert.equal(response.status,200);
    assert.equal((await current()).version,'3.110');
    assert.equal((await current()).allowDowngrade,true);
  } finally {server.closeAllConnections();await new Promise(resolve=>server.close(resolve));db.close();}
});
