import {operational} from './qualification-mode';
// W04 c3fbe1b7 IAM-API.md; no bearer token or persistent credential.
export type Session={actorId:string;username:string;displayName:string;expiresAt:string};
export type Branch={branchId:string;name:string;isOwner:boolean};
export type Permission={feature:string;action:string};
export type Feature={feature:string;enabled:boolean;available:boolean};
export type Effective={branchId:string;features:Feature[];permissions:Permission[]};
export type Role={roleId:string;name:string;permissions:Permission[]};
export type Member={actorId:string;username:string;displayName:string;roleId:string|null;isOwner:boolean;enabled?:boolean};
export type Admin={roles:Role[];members:Member[];features:Feature[];permissionCatalog?:Permission[]};
export class ApiError extends Error {
 constructor(public status:number,detail?:string){
  const fallback=({0:'Connection lost or response uncertain. Recheck server state before retrying.',400:'Invalid request. Review the entered values.',401:'Session expired or credentials invalid.',403:'Access denied. Permissions may have changed.',409:'Conflict. Refresh server state before retrying.',429:'Too many attempts. Try again later.'} as Record<number,string>)[status]??'Service unavailable or unexpected response.';
  const safe=typeof detail==='string'&&detail.trim().length>0&&detail.trim().length<=180?detail.trim():'';
  super(safe&&(status===400||status===409)?safe:fallback);
 }
}
const root='/api/v1';
export async function request<T>(path:string,method='GET',body?:unknown,csrf?:string,signal?:AbortSignal,expectedStatus?:number):Promise<T>{
 try{
  const response=await fetch(root+path,{method,credentials:'same-origin',cache:'no-store',redirect:'error',signal,headers:{Accept:'application/json',...(body!==undefined?{'Content-Type':'application/json'}:{}),...(csrf?{'X-CSRF-TOKEN':csrf}:{})},body:body===undefined?undefined:JSON.stringify(body)});
  if(!response.ok){
   let detail:string|undefined;
   if(response.headers.get('content-type')?.includes('application/json')){
    try{const j=await response.json() as {detail?:unknown};if(typeof j?.detail==='string')detail=j.detail;}catch{}
   }
   throw new ApiError(response.status,detail);
  }
  if(expectedStatus!==undefined&&response.status!==expectedStatus)throw new ApiError(502);
  if(response.status===204)return undefined as T;
  if(!response.headers.get('content-type')?.includes('application/json'))throw new ApiError(502);
  return await response.json() as T;
 }catch(error){if(error instanceof ApiError)throw error;throw new ApiError(0);}
}
export async function change<T>(path:string,method:string,body?:unknown,expectedStatus?:number):Promise<T>{
 const {token}=await request<{token:string}>('/auth/csrf');
 if(typeof token!=='string'||!token)throw new ApiError(502);
 return request<T>(path,method,body,token,undefined,expectedStatus);
}
// Named cookie session is shared across same-origin tabs. Serialize auth/pairing with business requests.
export async function withSessionLock<T>(work:()=>Promise<T>):Promise<T>{
 if(!operational)return work();
 if(!navigator.locks)throw new Error('Browser session serialization unavailable.');
 return navigator.locks.request('cafe-operational/session',{mode:'exclusive',ifAvailable:true},async lock=>{
  if(!lock)throw Error('Another tab is handling this session. Refresh and retry.');
  return work();
 });
}
const scoped=(branch:string)=>'/platform/branches/'+encodeURIComponent(branch);
const admin=(branch:string)=>scoped(branch)+'/iam';
export const iam={
 session:(signal?:AbortSignal)=>request<Session>('/auth/session','GET',undefined,undefined,signal),
 login:(username:string,password:string)=>withSessionLock(()=>change<Session>('/auth/login','POST',{username,password})),
 logout:()=>withSessionLock(()=>change<void>('/auth/logout','POST')),
 revoke:(expectedActor?:string)=>withSessionLock(async()=>{
  if(expectedActor&&(await request<Session>('/auth/session')).actorId!==expectedActor)throw Error('Named operator changed. Refresh account security before continuing.');
  return change<void>('/auth/revoke-all','POST',undefined,204);
 }),
 changePassword:(currentPassword:string,newPassword:string)=>withSessionLock(()=>change<void>('/auth/change-password','POST',{currentPassword,newPassword},204)),
 branches:(signal?:AbortSignal)=>request<Branch[]>('/platform/branches','GET',undefined,undefined,signal),
 effective:(branch:string,signal?:AbortSignal)=>request<Effective>(scoped(branch)+'/permissions','GET',undefined,undefined,signal),
 admin:(branch:string,signal?:AbortSignal)=>request<Admin>(admin(branch),'GET',undefined,undefined,signal),
 role:(branch:string,id:string,name:string,permissions:Permission[])=>change<void>(admin(branch)+'/roles/'+encodeURIComponent(id),'PUT',{name,permissions}),
 user:(branch:string,username:string,displayName:string,password:string,roleId:string)=>change<void>(admin(branch)+'/users','POST',{username,displayName,password,roleId}),
 assign:(branch:string,actorId:string,roleId:string)=>change<void>(admin(branch)+'/members/'+encodeURIComponent(actorId)+'/role','PUT',{roleId}),
 setMemberStatus:(branch:string,actorId:string,enabled:boolean)=>change<void>(admin(branch)+'/members/'+encodeURIComponent(actorId)+'/status','PUT',{enabled},204),
 resetPassword:(branch:string,actorId:string,newPassword:string)=>change<void>(admin(branch)+'/users/'+encodeURIComponent(actorId)+'/reset-password','POST',{newPassword},204),
 revokeUserSessions:(branch:string,actorId:string)=>change<void>(admin(branch)+'/users/'+encodeURIComponent(actorId)+'/revoke-sessions','POST',undefined,204),
 feature:(branch:string,feature:string,enabled:boolean)=>change<void>(admin(branch)+'/features/'+encodeURIComponent(feature),'PUT',{enabled})
};
export function has(effective:Effective|null,feature:string,action:string){
 return !!effective?.features.some(x=>x.feature===feature&&x.available&&x.enabled)&&effective.permissions.some(x=>x.feature===feature&&x.action===action);
}
export function reason(error:unknown){return error instanceof ApiError?error.message:'Unexpected response. Refresh before retrying.';}
