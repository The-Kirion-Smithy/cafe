export type ProbeResult = {state:'ok'|'checking'|'invalid'|'unreachable'} | {state:'unavailable';status:number};
export function probe(path:string,expected:string,fetcher?:typeof fetch,signal?:AbortSignal):Promise<ProbeResult>;
export function health(fetcher?:typeof fetch,signal?:AbortSignal):Promise<[ProbeResult,ProbeResult]>;
export function label(result:ProbeResult,success:string):string;
