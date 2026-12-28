import assert from 'node:assert/strict';
import {readdir,readFile} from 'node:fs/promises';
import {join} from 'node:path';
async function scripts(dir){
 const names=await readdir(dir,{recursive:true});
 const js=names.filter(p=>p.endsWith('.js'));
 assert.ok(js.length>0,dir+' missing compiled JavaScript');
 return (await Promise.all(js.map(p=>readFile(join(dir,p),'utf8')))).join('\n');
}
const restricted=await scripts('dist'), qualification=await scripts('dist-qualification'), operational=await scripts('dist-operational');
assert.ok(!restricted.includes('/business/branches/')&&!restricted.includes('/qualification/branches/'),'Restricted build exposes business path');
assert.ok(qualification.includes('/qualification/branches/')&&!qualification.includes('/business/branches/'),'Qualification profile route isolation');
assert.ok(operational.includes('/business/branches/')&&!operational.includes('/qualification/branches/'),'Operational profile route isolation');
assert.ok(operational.includes('cafe-operational-recovery'),'Durable recovery missing from operational bundle');
assert.ok(operational.includes('Secure connection required'),'Insecure origin refusal missing');
console.log('Compiled client profile separation checks passed. No server or installation acceptance implied.');
