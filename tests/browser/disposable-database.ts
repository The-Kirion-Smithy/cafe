import {readFileSync} from 'node:fs';
import {execFileSync} from 'node:child_process';

// Verification-only guard. Identity receipt must come from the container creation step.
// The SQL check runs on the SAME connection/transaction as each fixture command.
export function disposableSql(sql:string):string{
 if(process.env.CAFE_REQUIRE_BUSINESS!=='1'||process.env.CAFE_BROWSER_BASE_URL!=='https://localhost:5443'||!process.env.CAFE_DISPOSABLE_RECEIPT)throw Error('Explicit disposable database identity receipt required');
 const r=JSON.parse(readFileSync(process.env.CAFE_DISPOSABLE_RECEIPT,'utf8'));
 if(!['issue59-continuation03','issue59-continuation04','issue59-continuation05','issue59-acceptance-correction001','issue59-acceptance-correction001-r1'].includes(r.assignment)||!/^\d+$/.test(r.systemIdentifier)||!r.nonce||!r.volume)throw Error('Invalid disposable identity receipt');
 const c=JSON.parse(execFileSync('docker',['inspect',r.containerId],{encoding:'utf8'}))[0];
 if(c.Id!==r.containerId||!c.State.Running||c.Image!==r.imageId||c.Config.Labels['cafe.nonce']!==r.nonce||c.Config.Labels['cafe.assignment']!==r.assignment||!c.Mounts.some((m:any)=>m.Type==='volume'&&m.Name===r.volume)||JSON.stringify(c.NetworkSettings.Ports['5432/tcp'])!==JSON.stringify([{HostIp:'127.0.0.1',HostPort:'5432'}]))throw Error('Disposable container identity changed');
 const guard=`DO $$ BEGIN IF current_database()<>'cafe_qualification' OR (SELECT system_identifier::text FROM pg_control_system())<>'${r.systemIdentifier}' THEN RAISE EXCEPTION 'Disposable database identity mismatch'; END IF; END $$;`;
 return execFileSync('psql',['-X','-qAt','-h','127.0.0.1','-U','cafe','-d','cafe_qualification','-v','ON_ERROR_STOP=1','-c',guard+sql],{env:{...process.env,PGPASSWORD:'synthetic_ci_only'},encoding:'utf8'}).trim();
}
