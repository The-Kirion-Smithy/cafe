import {test} from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {verifyDocumentCopy} from '../src/document-copy.mjs';
const printId='11111111-1111-4111-8111-111111111111',documentId='22222222-2222-4222-8222-222222222222';
const expected={printId,documentId};
const html='<!doctype html><h1>INTERNAL RECORD — NON-FISCAL</h1><pre>Recorded copy</pre>';
function receipt(content=html){const bytes=Buffer.from(content);return {...expected,mediaType:'text/html',base64:bytes.toString('base64'),sha256:createHash('sha256').update(bytes).digest('hex')};}
test('recorded internal copy preserves exact verified bytes',async()=>assert.equal(Buffer.from(await verifyDocumentCopy(receipt(),expected)).toString(),html));
test('mismatched print or document identity refuses retained request settlement',async()=>{for(const field of ['printId','documentId'])await assert.rejects(verifyDocumentCopy({...receipt(),[field]:'33333333-3333-4333-8333-333333333333'},expected),/retained print request/);});
test('wrong digest, malformed receipt and non-fiscal marker absence refuse',async()=>{await assert.rejects(verifyDocumentCopy({...receipt(),sha256:'0'.repeat(64)},expected),/integrity/);await assert.rejects(verifyDocumentCopy(receipt('<p>NON-FISCAL</p>'),expected),/classification/);await assert.rejects(verifyDocumentCopy({...receipt(),mediaType:'application/pdf'},expected),/Invalid/);});
