import test from 'node:test';
import assert from 'node:assert/strict';
import Database from 'better-sqlite3';
import { initializeMicrosoftLinkState, refreshError, persistMicrosoftRefresh, markMicrosoftRelinkRequired } from '../microsoft-link-state.js';

function setup() {
  const db=new Database(':memory:');
  db.exec("CREATE TABLE accounts(id INTEGER PRIMARY KEY,microsoft_oid TEXT,microsoft_username TEXT,microsoft_refresh_token_enc TEXT); INSERT INTO accounts VALUES(1,'oid','person@example.test','encrypted-old')");
  initializeMicrosoftLinkState(db);
  initializeMicrosoftLinkState(db);
  return db;
}
const row=db=>db.prepare('SELECT * FROM accounts WHERE id=1').get();
test('migration preserves historical identity and encrypted credential',()=>{
  const db=setup();try{
    assert.equal(row(db).microsoft_oid,'oid');assert.equal(row(db).microsoft_refresh_token_enc,'encrypted-old');assert.equal(row(db).microsoft_relink_required,0);
  }finally{db.close()}
});
test('persist rotated credential before downstream failure; transient error cannot erase the link',()=>{
  const db=setup();try{
    const token=persistMicrosoftRefresh(db,1,'encrypted-old','new',s=>'encrypted-'+s,'2027-01-01');
    assert.equal(token,'encrypted-new');
    assert.equal(markMicrosoftRelinkRequired(db,1,token,new Error('Xbox invalid_grant')),false);
    assert.equal(row(db).microsoft_refresh_token_enc,'encrypted-new');assert.equal(row(db).microsoft_oid,'oid');
    assert.equal(row(db).microsoft_token_updated_at,'2027-01-01');
  }finally{db.close()}
});
test('definitive OAuth failure retains identity, marks reauthentication, not transient network failure',()=>{
  const db=setup();try{
    for(const status of [429,500,503])assert.equal(markMicrosoftRelinkRequired(db,1,'encrypted-old',refreshError({error:'invalid_grant'},status)),false);
    assert.equal(markMicrosoftRelinkRequired(db,1,'encrypted-old',refreshError({error:'invalid_grant'},400)),true);
    assert.equal(row(db).microsoft_relink_required,1);assert.equal(row(db).microsoft_username,'person@example.test');assert.equal(row(db).microsoft_refresh_token_enc,'encrypted-old');
    assert.equal(persistMicrosoftRefresh(db,1,'encrypted-old','new',s=>'encrypted-'+s),null);
  }finally{db.close()}
});
test('stale requests cannot overwrite a newly linked or explicitly removed credential',()=>{
  const db=setup();try{
    db.exec("UPDATE accounts SET microsoft_refresh_token_enc='newer' WHERE id=1");
    assert.equal(persistMicrosoftRefresh(db,1,'encrypted-old','stale',s=>s),null);
    assert.equal(markMicrosoftRelinkRequired(db,1,'encrypted-old',refreshError({error:'invalid_grant'},400)),false);
    assert.equal(row(db).microsoft_refresh_token_enc,'newer');
    db.exec("UPDATE accounts SET microsoft_oid=NULL,microsoft_refresh_token_enc=NULL WHERE id=1");
    assert.equal(persistMicrosoftRefresh(db,1,'newer','stale',s=>s),null);
    assert.equal(row(db).microsoft_oid,null);
  }finally{db.close()}
});
