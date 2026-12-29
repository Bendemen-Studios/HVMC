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
