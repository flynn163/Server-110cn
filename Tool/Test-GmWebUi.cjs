const assert = require('node:assert/strict');
const {sendBatch} = require('../Server/src/Serve100.Host/GmWeb/s9a1.js');
async function scenario(priorStatus) {
  let stored = '[]';
  const storage={getItem(){return stored},setItem(key,value){stored=value}};
  const record={request:{characterId:1,templateId:110,count:3,requestId:'fixed-operation',sourceIdentity:'same-source'},
    status:priorStatus,target:'Test',name:'Test item',created:new Date().toISOString(),result:{messageId:123}};
  await sendBatch([record],{storage,send:async(path,request)=>{
    assert.equal(path,'/api/s9a1/grant');
    assert.equal(request.requestId,'fixed-operation');
    throw Object.assign(Error('Target is offline'),{rejected:true});
  }});
  return JSON.parse(stored)[0];
}
(async()=>{
  assert.equal((await scenario('unknown')).status,'unknown','lost reply then offline retry must remain unresolved');
  assert.equal((await scenario('submitted')).status,'unknown','reloaded submitted request may have committed');
  assert.equal((await scenario('confirmed')).status,'confirmed','a failed recheck must preserve confirmed receipt');
  assert.equal((await scenario('prepared')).status,'rejected','first attempt definitive rejection can be corrected');
  console.log('PASS: lost-reply/offline-retry, reload, confirmed receipt preservation, initial rejection');
})().catch(error=>{console.error(error);process.exitCode=1});
