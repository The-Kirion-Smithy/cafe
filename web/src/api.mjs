// Only endpoints observed in W04 Program.cs. Never infer authentication from health.
export async function probe(path, expected, fetcher = fetch, signal) {
  try {
    const response = await fetcher(path, {method:'GET',credentials:'same-origin',cache:'no-store',headers:{Accept:'application/json'},signal,redirect:'error'});
    if (!response.ok) return {state:'unavailable',status:response.status};
    if (!response.headers.get('content-type')?.includes('application/json')) return {state:'invalid'};
    const payload = await response.json();
    return payload?.status === expected ? {state:'ok'} : {state:'invalid'};
  } catch {
    return {state:'unreachable'};
  }
}
export function health(fetcher = fetch, signal) {
  return Promise.all([probe('/health/live','live',fetcher,signal),probe('/health/ready','ready',fetcher,signal)]);
}
export function label(result, success) {
  switch(result.state) {
    case 'ok': return success;
    case 'checking': return 'Checking…';
    case 'unavailable': return 'Unavailable (HTTP '+result.status+')';
    case 'invalid': return 'Unexpected response';
    default: return 'Unreachable / unknown';
  }
}
