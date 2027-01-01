import test from 'node:test';
import assert from 'node:assert/strict';
import express from 'express';
import Database from 'better-sqlite3';
import { registerReleaseManagement, selectInviteDownloads } from '../release-management.js';

const asset=(name,state='uploaded')=>({name,state,size:2000000,browser_download_url:'https://attacker.invalid/ignored'});
const manifest=tag=>({tag_name:tag,draft:false,prerelease:false,assets:[
  asset('HVMC-Setup.exe'),asset('HVMC.exe'),asset('HVMC-Android.apk'),asset('HVMC-Android.apk.sha256'),
  asset('HVMC-ChromeOS.apk'),asset('HVMC-iOS.ipa','new'),asset('Source.zip'),asset('HVMC-linux-x86_64.AppImage')
]});
test('invite downloads expose only uploaded allowlisted assets; mobile requires checksum',()=>{
  const list=selectInviteDownloads(manifest('v3.106'),'v3.106');
  assert.deepEqual(list.map(i=>i.id),['windows','linux','android']);
  assert.equal(list[0].filename,'HVMC-Setup.exe');
  assert.throws(()=>selectInviteDownloads({...manifest('v3.106'),prerelease:true},'v3.106'));
  assert.throws(()=>selectInviteDownloads(manifest('v3.105'),'v3.106'));
});
test('invite API uses selected release only, caches asset manifest and redirects directly to fixed asset',async()=>{
  const db=new Database(':memory:');const app=express();let calls=0;
  registerReleaseManagement(app,db,{requireAdmin:()=>true,downloadFetch:async url=>{
    calls++;const tag=url.split('/').pop();return {ok:true,json:async()=>manifest(tag)};
  }});
  const insert=db.prepare("INSERT INTO release_versions(channel,version,source_ref,status,created_by,created_at) VALUES('launcher',?,?,'published','test','2026-01-01')");
  const current=insert.run('3.106','v3.106').lastInsertRowid;
  const newer=insert.run('3.107','v3.107').lastInsertRowid;
  const choose=db.prepare("UPDATE release_channels SET current_release_id=? WHERE channel='launcher'");
  const server=await new Promise(resolve=>{const s=app.listen(0,'127.0.0.1',()=>resolve(s))});
  const base='http://127.0.0.1:'+server.address().port;
  try{
    assert.equal((await fetch(base+'/v1/launcher/downloads')).status,404);
    choose.run(current);
    const response=await fetch(base+'/v1/launcher/downloads');
    assert.equal(response.status,200);assert.equal(response.headers.get('cache-control'),'no-store');
    const data=await response.json();assert.equal(data.version,'3.106');assert.equal(data.downloads.length,3);
    const url=data.downloads.find(i=>i.id==='android').url;
    const dl=await fetch(base+url,{redirect:'manual'});
    assert.equal(dl.status,302);
    assert.equal(dl.headers.get('location'),'https://github.com/Bendemen-Studios/HVMC/releases/download/v3.106/HVMC-Android.apk');
    assert.equal(dl.headers.get('referrer-policy'),'no-referrer');assert.equal(calls,1);
    assert.equal((await fetch(base+'/v1/launcher/downloads/v3.106/ios',{redirect:'manual'})).status,404);
    choose.run(newer);
    assert.equal((await fetch(base+url,{redirect:'manual'})).status,404);
    assert.equal((await (await fetch(base+'/v1/launcher/downloads')).json()).version,'3.107');
    assert.equal(calls,2);
  }finally{server.closeAllConnections();await new Promise(resolve=>server.close(resolve));db.close()}
});

test('iOS sideload asset is explicitly labelled and only offered with its checksum',()=>{
  const release=manifest('v3.108');
  release.assets.push(asset('HVMC-iOS-sideload.ipa'));
  assert.equal(selectInviteDownloads(release,'v3.108').some(x=>x.id==='ios-sideload'),false);
  release.assets.push(asset('HVMC-iOS-sideload.ipa.sha256'));
  const download=selectInviteDownloads(release,'v3.108').find(x=>x.id==='ios-sideload');
  assert.equal(download.filename,'HVMC-iOS-sideload.ipa');
  assert.match(download.platform,/signing & JIT required/);
});


test('all mobile installers on exact approved release are offered together',()=>{
  const release=manifest('v3.110');
  release.assets.push(asset('HVMC-ChromeOS.apk.sha256'),asset('HVMC-iOS-sideload.ipa'),asset('HVMC-iOS-sideload.ipa.sha256'));
  const list=selectInviteDownloads(release,'v3.110');
  for(const id of ['android','chromeos','ios-sideload']) assert.ok(list.some(x=>x.id===id));
  assert.throws(()=>selectInviteDownloads(release,'v3.111'));
});

test('central admin can explicitly re-pin already published v3.110 without selecting v3.111', async()=>{
  const db=new Database(':memory:');
  const app=express();app.use(express.json());
  registerReleaseManagement(app,db,{requireAdmin:(req,res)=>{if(req.get('x-test-admin')==='yes')return true;res.sendStatus(403);return false;}});
  const insert=db.prepare("INSERT INTO release_versions(channel,version,source_ref,status,created_by,created_at,published_at) VALUES('launcher',?,?,'published','test','2026-01-01','2026-01-01')");
  const current=Number(insert.run('3.110','v3.110').lastInsertRowid);
  db.prepare("UPDATE release_channels SET current_release_id=?,allow_downgrade=0 WHERE channel='launcher'").run(current);
  const nativeFetch=globalThis.fetch;
  globalThis.fetch=async (url,options)=>{
    if(String(url).startsWith('https://api.github.com/repos/Bendemen-Studios/HVMC/releases/tags/')) {
      assert.ok(String(url).endsWith('/v3.110'));
      return {ok:true,json:async()=>manifest('v3.110')};
    }
    return nativeFetch(url,options);
  };
  const server=await new Promise(resolve=>{const s=app.listen(0,'127.0.0.1',()=>resolve(s))});
  const base='http://127.0.0.1:'+server.address().port;
  const path=base+'/v1/admin/releases/'+current+'/publish';
  const options={method:'POST',headers:{'Content-Type':'application/json','x-test-admin':'yes'},body:'{"allowDowngrade":true}'};
  try{
    assert.equal((await (await nativeFetch(base+'/v1/launcher/releases/launcher/current')).json()).allowDowngrade,false);
    assert.equal((await nativeFetch(path,{...options,headers:{'Content-Type':'application/json'}})).status,403);
    assert.equal((await nativeFetch(path,options)).status,200);
    const approved=await (await nativeFetch(base+'/v1/launcher/releases/launcher/current')).json();
    assert.equal(approved.version,'3.110');
    assert.equal(approved.allowDowngrade,true);
    assert.equal(db.prepare("SELECT COUNT(*) AS n FROM release_versions").get().n,1);
  }finally{globalThis.fetch=nativeFetch;server.closeAllConnections();await new Promise(resolve=>server.close(resolve));db.close();}
});


test('all production installer variants are available through the approved invitation release',()=>{
  const tag='v3.114';
  const filenames=['HVMC-Setup.exe','HVMC-windows-x64.exe','HVMC-macos-apple-silicon.dmg','HVMC-macos-intel.zip','HVMC-linux-x86_64.AppImage','HVMC-chromeos-x86_64.AppImage','HVMC-ChromeOS.apk','HVMC-ChromeOS.apk.sha256','HVMC-Android.apk','HVMC-Android.apk.sha256','HVMC-iOS-sideload.ipa','HVMC-iOS-sideload.ipa.sha256'];
  const release={tag_name:tag,draft:false,prerelease:false,assets:filenames.map(name=>asset(name))};
  const selected=selectInviteDownloads(release,tag);
  assert.deepEqual(selected.map(item=>item.id),['windows','macos-arm64','macos-intel','linux','chromeos','chromeos-linux','android','ios-sideload']);
  assert.equal(selected.find(item=>item.id==='macos-intel').filename,'HVMC-macos-intel.zip');
  assert.throws(()=>selectInviteDownloads(release,'v3.115'));
});
