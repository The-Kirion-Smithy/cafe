import {defineConfig} from '../../web/node_modules/@playwright/test';
const external=process.env.CAFE_BROWSER_BASE_URL;
export default defineConfig({testDir:'.',use:{baseURL:external||'http://127.0.0.1:4173',ignoreHTTPSErrors:!!external&&new URL(external).hostname==='localhost',actionTimeout:10000,navigationTimeout:15000,trace:'retain-on-failure',screenshot:'only-on-failure'},webServer:external?undefined:{command:'npm run dev -- --port 4173 --strictPort',cwd:process.cwd(),url:'http://127.0.0.1:4173',reuseExistingServer:false}});
