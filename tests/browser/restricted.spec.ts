import {test,expect} from '../../web/node_modules/@playwright/test';
test('protected screens stay restricted; no write requests',async({page})=>{
 const writes:string[]=[];
 page.on('request',r=>{if(!['GET','HEAD','OPTIONS'].includes(r.method()))writes.push(r.url());});
 await page.goto('/#/pos');await expect(page.getByText('Access restricted')).toBeVisible();await expect(page.getByText('Catalog not connected')).toBeVisible();
 await page.goto('/#/kitchen');await expect(page.getByText('Queue unavailable').first()).toBeVisible();
 await page.goto('/#/owner');await expect(page.getByText('No authorized branch data')).toBeVisible();
 await page.goto('/#/admin');await expect(page.getByText('Effective module and action grants')).toBeVisible();
 expect(writes).toEqual([]);
});
for(const width of [360,768,1440])test('restricted layout '+width,async({page})=>{
 await page.setViewportSize({width,height:900});await page.goto('/#/pos');
 await expect(page.getByRole('heading',{name:'Point of sale'})).toBeVisible();
 expect(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth)).toBeTruthy();
 if(width<=800){await page.getByRole('button',{name:'Menu'}).click();await page.getByRole('link',{name:'Kitchen display'}).click();await expect(page.getByRole('heading',{name:'Kitchen display'})).toBeVisible();}
});
