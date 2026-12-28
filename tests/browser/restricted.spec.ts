import {test,expect} from '../../web/node_modules/@playwright/test';
test('unauthenticated deep links do not expose operations',async({page})=>{
 for(const path of ['pos','kitchen','owner','admin','erp']){
  await page.goto('/#/'+path);
  await expect(page.getByRole('button',{name:'Sign in',exact:true})).toBeVisible();
  await expect(page.getByText('Order summary')).toHaveCount(0);
  await expect(page.getByText('Role permissions')).toHaveCount(0);
 }
});
for(const width of [320,768,1440])test('responsive unauthenticated '+width,async({page},info)=>{
 await page.setViewportSize({width,height:900});await page.goto('/#/login');
 await expect(page.getByRole('button',{name:'Sign in',exact:true})).toBeVisible();
 expect(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth)).toBeTruthy();
 await page.screenshot({path:info.outputPath('login-'+width+'.png'),fullPage:true});
});
