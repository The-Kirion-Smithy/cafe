import {defineConfig} from '../../web/node_modules/@playwright/test';
export default defineConfig({testDir:'.',use:{baseURL:'http://127.0.0.1:4173',trace:'retain-on-failure',screenshot:'only-on-failure'},webServer:{command:'npm run dev -- --port 4173 --strictPort',cwd:process.cwd(),url:'http://127.0.0.1:4173',reuseExistingServer:false}});
