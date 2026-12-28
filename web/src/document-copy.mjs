// Only the server-recorded internal HTML copy is supported; no physical print authority.
const uuid=/^[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}$/i;
export async function verifyDocumentCopy(result, expected) {
  if (!result || !uuid.test(typeof result.printId==='string'?result.printId:'') ||
      !uuid.test(typeof result.documentId==='string'?result.documentId:'') ||
      result.mediaType!=='text/html' || typeof result.base64!=='string' ||
      typeof result.sha256!=='string' || !/^[a-f0-9]{64}$/i.test(result.sha256))
    throw new Error('Invalid server-recorded HTML copy.');
  if (expected && (result.printId!==expected.printId || result.documentId!==expected.documentId))
    throw new Error('Server copy does not match the retained print request.');
  const bytes=Uint8Array.from(atob(result.base64),c=>c.charCodeAt(0));
  const digest=Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256',bytes)),c=>c.toString(16).padStart(2,'0')).join('');
  if(digest!==result.sha256.toLowerCase() ||
     !new TextDecoder('utf-8',{fatal:true}).decode(bytes).includes('<h1>INTERNAL RECORD — NON-FISCAL</h1>'))
    throw new Error('Document integrity or classification check failed.');
  return bytes;
}
