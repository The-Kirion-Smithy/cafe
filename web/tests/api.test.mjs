import test from 'node:test';
import assert from 'node:assert/strict';
import {health,probe,label} from '../src/api.mjs';
const json=(body,status=200)=>new Response(JSON.stringify(body),{status,headers:{'content-type':'application/json'}});
test('health probes only published endpoints with same-origin credentials',async()=>{
 const calls=[];
 const result=await health(async(path,options)=>{calls.push([path,options]);return json({status:path.endsWith('live')?'live':'ready'});});
 assert.deepEqual(result,[{state:'ok'},{state:'ok'}]);
 assert.deepEqual(calls.map(x=>x[0]),['/health/live','/health/ready']);
 assert.ok(calls.every(x=>x[1].credentials==='same-origin'&&x[1].redirect==='error'));
});
test('503 is not ready',async()=>{assert.deepEqual(await probe('/health/ready','ready',async()=>json({},503)),{state:'unavailable',status:503});});
test('HTML fallback is not success',async()=>{assert.deepEqual(await probe('/health/ready','ready',async()=>new Response('<html/>')),{state:'invalid'});});
test('wrong payload is not success',async()=>{assert.deepEqual(await probe('/health/ready','ready',async()=>json({status:'live'})),{state:'invalid'});});
test('network error is unknown',async()=>{assert.deepEqual(await probe('/health/ready','ready',async()=>{throw new Error('network');}),{state:'unreachable'});});
test('labels distinguish unavailable and unverified',()=>{assert.equal(label({state:'unavailable',status:503},'Ready'),'Unavailable (HTTP 503)');assert.equal(label({state:'checking'},'Ready'),'Checking…');});
