// Compiled out of the ordinary application bundle by Vite.
export const qualificationBuild = import.meta.env.VITE_CAFE_QUALIFICATION_BUSINESS === '1';
export const qualification = qualificationBuild && location.protocol==='https:' && ['localhost','127.0.0.1','[::1]'].includes(location.hostname);
export const salesActions=['menu.read','shift.read','orders.read','kitchen.read','report.read','register.manage','open','confirm','cash-intent','cash-complete','kitchen-ack','prepare','ready','fulfill','blind-view','count','close-review','approve-close','close','approve_void','void-intent','void-complete','void-unpaid','approve-exchange-cancel','exchange-cancel'];
export const erpActions=['execute','approve_purchase','purchase_request','purchase_order','purchase_receive','ap_invoice','settle_document','catalog_read','catalog_write','stock_read','stock_setup','party_read','party_write','procurement_read','finance_read','journal_read'];
