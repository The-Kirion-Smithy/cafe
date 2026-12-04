import {defineConfig} from '../../web/node_modules/@playwright/test';
export default defineConfig({testDir:'.',testMatch:['client-recovery.spec.ts','cx06-role-entry.spec.ts'],workers:1,use:{browserName:'chromium',actionTimeout:10000,navigationTimeout:15000,trace:'retain-on-failure',screenshot:'only-on-failure'}});
