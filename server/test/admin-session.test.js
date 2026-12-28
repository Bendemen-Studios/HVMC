import test from 'node:test';
import assert from 'node:assert/strict';
import vm from 'node:vm';
import { readFileSync } from 'node:fs';

const code = readFileSync(new URL('../public/admin-session.js',import.meta.url),'utf8');

function fixture(status=200) {
  const local = new Map([['hvmc_admin_session','current']]);
  const challenges = new Map([['hvmc_admin_challenge','old-challenge']]);
  const storage = map => ({getItem:key=>map.get(key), removeItem:key=>map.delete(key)});
  const urls=[], requests=[], listeners={}, timers=[];
  const window={addEventListener:(name,fn)=>listeners[name]=fn};
  let reply=status;
  vm.runInNewContext(code,{
    window, localStorage:storage(local), sessionStorage:storage(challenges),
    location:{replace:url=>urls.push(url)},
    document:{addEventListener:(name,fn)=>listeners[name]=fn,hidden:false},
    setInterval:(fn,delay)=>timers.push({fn,delay}),
    Headers,
    fetch:async(url,options)=>{
      requests.push({url,options});
      if(reply==='offline')throw new Error('offline');
      return {status:reply,ok:reply===200,json:async()=>({authenticated:true,role:'admin'})};
    }
  });
  return {api:window.HvmcAdminSession,local,challenges,urls,requests,listeners,timers,setStatus:value=>reply=value};
}

test('expired authenticated request clears credentials and returns directly to login',async()=>{
  const f=fixture(401);
  await assert.rejects(f.api.request('/v1/admin/pcs',{},'current'),/verlopen/);
  assert.deepEqual(f.urls,['/admin?session=expired']);
  assert.equal(f.local.has('hvmc_admin_session'),false);
  assert.equal(f.challenges.has('hvmc_admin_challenge'),false);
});

test('idle polling and tab focus detect expired sessions without extending them',async()=>{
  const f=fixture();
  f.api.watch(()=> 'current');
  assert.equal(f.timers[0].delay,15000);
  await f.timers[0].fn();
  assert.equal(f.requests[0].options.headers.get('X-HVMC-Background'),'1');
  f.setStatus(401);
  await f.listeners.focus();
  assert.deepEqual(f.urls,['/admin?session=expired']);
});

test('permission failures and network errors do not log out a valid session',async()=>{
  const f=fixture(403);
  const response=await f.api.request('/v1/admin/pcs',{},'current');
  assert.equal(response.status,403);
  f.setStatus('offline');
  await assert.rejects(f.api.check('current'),/offline/);
  assert.equal(f.local.get('hvmc_admin_session'),'current');
  assert.deepEqual(f.urls,[]);
});

test('late response for an older token cannot remove a newer login',async()=>{
  const f=fixture(401);
  f.local.set('hvmc_admin_session','newer');
  await assert.rejects(f.api.request('/v1/admin/pcs',{},'old'),/verlopen/);
  assert.equal(f.local.get('hvmc_admin_session'),'newer');
  assert.deepEqual(f.urls,[]);
});

test('logging out in another tab redirects an open protected page',()=>{
  const f=fixture();
  f.api.watch(()=> 'current');
  f.local.delete('hvmc_admin_session');
  f.listeners.storage({key:'hvmc_admin_session',newValue:null});
  assert.deepEqual(f.urls,['/admin?session=expired']);
});

test('logout invalidates the server session before clearing local credentials',async()=>{
  const f=fixture();
  await f.api.logout();
  assert.equal(f.requests[0].url,'/v1/admin/logout');
  assert.equal(f.requests[0].options.method,'POST');
  assert.equal(f.local.has('hvmc_admin_session'),false);
  assert.deepEqual(f.urls,['/admin']);
});
test('failed logout keeps the session and does not report success',async()=>{
  const f=fixture(500);
  await assert.rejects(f.api.logout(),/Uitloggen mislukt/);
  assert.equal(f.local.get('hvmc_admin_session'),'current');
  assert.deepEqual(f.urls,[]);
});
