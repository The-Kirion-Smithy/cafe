import { defineConfig, loadEnv } from 'vite';
export default defineConfig(({mode})=>{
 const env=loadEnv(mode,process.cwd(),'VITE_');
 if(mode==='operational'&&env.VITE_CAFE_QUALIFICATION_BUSINESS==='1')throw new Error('Operational and qualification profiles are mutually exclusive.');
 return {server:{proxy:{'/health':'http://127.0.0.1:5080','/api':'http://127.0.0.1:5080'}}};
});
