import {db} from "../../helpers/db";
import {getServerUserSession} from "../../helpers/getServerUserSession";
import {ensureDefaultAccounts} from "../../helpers/ensureDefaultAccounts";
import {calculateImportLandedCost,calculatePayrollScenario} from "../../helpers/demoScenarioMath";

const D="DEMO-1405";
const iso=(s:string)=>new Date(s+"T00:00:00.000Z").toISOString();

export async function handle(request:Request){
  try{
    const {user}=await getServerUserSession(request);
    const input=JSON.parse(await request.text());
    // Keep test fixtures out of the user's primary financial company.
    const demoCompanyName="محیط مستقل سناریوی تست - DEMO-1405";
    let company=await db.selectFrom("companies").selectAll().where("ownerUserId","=",String(user.id)).where("name","=",demoCompanyName).executeTakeFirst();
    if(!company && input.action==="reset") return new Response(JSON.stringify({ok:true,message:"محیط آزمایشی وجود ندارد؛ هیچ داده‌ای حذف نشد"}),{headers:{"Content-Type":"application/json"}});
    if(!company) company=await db.insertInto("companies").values({ownerUserId:String(user.id),name:demoCompanyName,fiscalYear:1405,currency:"IRR"}).returningAll().executeTakeFirstOrThrow();
    await ensureDefaultAccounts(String(company.id));

    if(input.action==="reset"){
      await db.transaction().execute(async trx=>{
        const demoVouchers=await trx.selectFrom("vouchers").select("id").where("companyId","=",company.id).where("description","like",D+" |%").execute();
        const demoVoucherIds=demoVouchers.map(x=>x.id);
        const demoShipments=await trx.selectFrom("importShipments").select("id").where("companyId","=",company.id).where("shipmentNo","like",D+"-%").execute();
        const shipmentIds=demoShipments.map(x=>x.id);
        if(shipmentIds.length) await trx.deleteFrom("importShipmentLines").where("shipmentId","in",shipmentIds).execute();
        if(shipmentIds.length) await trx.deleteFrom("importPayments").where("shipmentId","in",shipmentIds).execute();
        if(shipmentIds.length) await trx.deleteFrom("importShipments").where("id","in",shipmentIds).execute();
        await trx.deleteFrom("fxRates").where("companyId","=",company.id).where("source","like",D+" |%").execute();
        await trx.deleteFrom("taxTransactions").where("companyId","=",company.id).where("documentNo","like",D+"-%").execute();
        await trx.deleteFrom("costTransactions").where("companyId","=",company.id).where("description","like",D+" |%").execute();
        const demoElements=await trx.selectFrom("costElements").select("id").where("companyId","=",company.id).where("code","like",D+"-%").execute();
        if(demoElements.length) await trx.deleteFrom("costAllocations").where("companyId","=",company.id).where("sourceCostElementId","in",demoElements.map(x=>x.id)).execute();
        const demoBudgets=await trx.selectFrom("budgets").select("id").where("companyId","=",company.id).where("name","like",D+" |%").execute();
        if(demoBudgets.length) await trx.deleteFrom("budgetLines").where("budgetId","in",demoBudgets.map(x=>x.id)).execute();
        if(demoBudgets.length) await trx.deleteFrom("budgets").where("id","in",demoBudgets.map(x=>x.id)).execute();
        if(demoElements.length) await trx.deleteFrom("costElements").where("id","in",demoElements.map(x=>x.id)).execute();
        await trx.deleteFrom("costCenters").where("companyId","=",company.id).where("code","like",D+"-%").execute();
        if(demoVoucherIds.length) await trx.deleteFrom("bankReconciliationItems").where("bankTransactionId","in",
          trx.selectFrom("bankTransactions").select("id").where("companyId","=",company.id).where("voucherId","in",demoVoucherIds)
        ).execute();
        const demoBanks=await trx.selectFrom("bankAccounts").select("id").where("companyId","=",company.id).where("accountNumber","like",D+"-%").execute();
        const demoBankIds=demoBanks.map(x=>x.id);
        const demoRecs=demoBankIds.length?await trx.selectFrom("bankReconciliations").select("id").where("companyId","=",company.id).where("bankAccountId","in",demoBankIds).execute():[];
        if(demoRecs.length) await trx.deleteFrom("bankReconciliationItems").where("reconciliationId","in",demoRecs.map(x=>x.id)).execute();
        if(demoRecs.length) await trx.deleteFrom("bankReconciliations").where("id","in",demoRecs.map(x=>x.id)).execute();
        if(demoBankIds.length) await trx.deleteFrom("bankStatementLines").where("bankAccountId","in",demoBankIds).execute();
        if(demoBankIds.length) await trx.deleteFrom("bankTransactions").where("bankAccountId","in",demoBankIds).execute();
        if(demoBankIds.length) await trx.deleteFrom("treasuryChecks").where("bankAccountId","in",demoBankIds).execute();
        const demoCash=await trx.selectFrom("treasuryCashAccounts").select("id").where("companyId","=",company.id).where("name","like",D+"-%").execute();
        if(demoCash.length) await trx.deleteFrom("treasuryCashTransactions").where("cashAccountId","in",demoCash.map(x=>x.id)).execute();
        const demoDocs=await trx.selectFrom("inventoryDocuments").select("id").where("companyId","=",company.id).where("documentNo","like",D+"-%").execute();
        const demoDocIds=demoDocs.map(x=>x.id);
        if(demoDocIds.length) await trx.deleteFrom("productionCosts").where("companyId","=",company.id).where("productionOrderId","in",demoDocIds).execute();
        if(demoDocIds.length) await trx.deleteFrom("productionWip").where("companyId","=",company.id).where("productionOrderId","in",demoDocIds).execute();
        if(demoDocs.length) await trx.deleteFrom("inventoryDocumentLines").where("documentId","in",demoDocs.map(x=>x.id)).execute();
        if(demoDocs.length) await trx.deleteFrom("inventoryDocuments").where("id","in",demoDocs.map(x=>x.id)).execute();
        const demoItems=await trx.selectFrom("inventoryItems").select("id").where("companyId","=",company.id).where("sku","like",D+"-%").execute();
        if(demoItems.length) await trx.deleteFrom("inventoryStock").where("itemId","in",demoItems.map(x=>x.id)).execute();
        if(demoVoucherIds.length) await trx.deleteFrom("voucherLines").where("voucherId","in",demoVoucherIds).execute();
        if(demoVoucherIds.length) await trx.deleteFrom("vouchers").where("id","in",demoVoucherIds).execute();
        const partyIds=await trx.selectFrom("parties").select("id").where("companyId","=",company.id).where("code","like",D+"-%").execute();
        if(partyIds.length) await trx.deleteFrom("parties").where("id","in",partyIds.map(x=>x.id)).execute();
        const wh=await trx.selectFrom("inventoryWarehouses").select("id").where("companyId","=",company.id).where("code","like",D+"-%").execute();
        if(wh.length) await trx.deleteFrom("inventoryWarehouses").where("id","in",wh.map(x=>x.id)).execute();
        if(demoItems.length) await trx.deleteFrom("inventoryItems").where("id","in",demoItems.map(x=>x.id)).execute();
        if(demoBanks.length) await trx.deleteFrom("bankAccounts").where("id","in",demoBankIds).execute();
        const cash=await trx.selectFrom("treasuryCashAccounts").select("id").where("companyId","=",company.id).where("name","like",D+"-%").execute();
        if(cash.length) await trx.deleteFrom("treasuryCashAccounts").where("id","in",cash.map(x=>x.id)).execute();
      });
      return new Response(JSON.stringify({ok:true,message:"داده‌های آزمایشی سناریوی تست حذف شد"}),{headers:{"Content-Type":"application/json"}});
    }

    const already=await db.selectFrom("vouchers").select("id").where("companyId","=",company.id).where("description","like",D+" |%").executeTakeFirst();
    if(already) return new Response(JSON.stringify({ok:true,already:true,message:"داده‌های این سناریو قبلاً ایجاد شده‌اند؛ برای بازسازی، ابتدا داده‌های آزمایشی را حذف کنید"}),{headers:{"Content-Type":"application/json"}});

    const result=await db.transaction().execute(async trx=>{
      const ids=new Map<string,string>();
      const account=async(code:string,name:string,type:string,parentCode:string)=>{
        const e=await trx.selectFrom("accounts").selectAll().where("companyId","=",company.id).where("code","=",code).executeTakeFirst();
        if(e){ids.set(code,String(e.id));return String(e.id)}
        const p=await trx.selectFrom("accounts").select("id").where("companyId","=",company.id).where("code","=",parentCode).executeTakeFirstOrThrow();
        const a=await trx.insertInto("accounts").values({companyId:company.id,code,name,accountType:type,parentId:p.id,isActive:true,accountLevel:Math.floor(code.length/2)}).returningAll().executeTakeFirstOrThrow();
        ids.set(code,String(a.id)); return String(a.id);
      };
      const A:any={};
      for(const [c,n,t,p] of [
        ["110202","بانک ملی - حساب جاری پروژه نمونه","دارایی","1102"],
        ["110303","مشتری دندان‌گستر پروژه نمونه","دارایی","1103"],
        ["210102","تأمین‌کننده مدیکال چین پروژه نمونه","بدهی","2101"],
        ["4102","خدمات پس از فروش پروژه نمونه","درآمد","41"],
        ["5104","حمل و ترخیص پروژه نمونه","هزینه","51"]
      ] as string[][]) A[c]=await account(c,n,t,p);
      A["bank"]=A["110202"]; A["customer"]=A["110303"]; A["supplier"]=A["210102"];
      A["cash"]=(await trx.selectFrom("accounts").select("id").where("companyId","=",company.id).where("code","=","110101").executeTakeFirstOrThrow()).id;
      A["capital"]=(await trx.selectFrom("accounts").select("id").where("companyId","=",company.id).where("code","=","3101").executeTakeFirstOrThrow()).id;
      A["inventory"]=(await trx.selectFrom("accounts").select("id").where("companyId","=",company.id).where("code","=","110401").executeTakeFirstOrThrow()).id;
      A["revenue"]=(await trx.selectFrom("accounts").select("id").where("companyId","=",company.id).where("code","=","4101").executeTakeFirstOrThrow()).id;
      A["cogs"]=(await trx.selectFrom("accounts").select("id").where("companyId","=",company.id).where("code","=","5103").executeTakeFirstOrThrow()).id;
      A["inputVat"]=(await trx.selectFrom("accounts").select("id").where("companyId","=",company.id).where("code","=","110501").executeTakeFirstOrThrow()).id;
      A["outputVat"]=(await trx.selectFrom("accounts").select("id").where("companyId","=",company.id).where("code","=","210201").executeTakeFirstOrThrow()).id;
      A["freight"]=A["5104"];
      A["salaryExpense"]=await account("5106","هزینه حقوق و دستمزد سناریو","هزینه","51");
      A["salaryPayable"]=await account("210103","حقوق پرداختنی سناریو","بدهی","2101");
      A["insurancePayable"]=await account("210104","بیمه پرداختنی سناریو","بدهی","2101");
      A["payrollTaxPayable"]=await account("210105","مالیات حقوق پرداختنی سناریو","بدهی","2101");
      A["finishedInventory"]=await account("110402","محصولات تولیدی سناریو","دارایی","1104");
      A["fixedAssetGroup"]=await account("1201","دارایی‌های ثابت سناریو","دارایی","1");
      A["fixedAsset"]=await account("120101","تجهیزات و ماشین‌آلات سناریو","دارایی","1201");
      A["accumulatedDepreciation"]=await account("120102","استهلاک انباشته سناریو","دارایی","1201");
      A["depreciationExpense"]=await account("5105","هزینه استهلاک سناریو","هزینه","51");

      const party=async(code:string,name:string,type:string,rec:any,pay:any)=>{
        const e=await trx.selectFrom("parties").selectAll().where("companyId","=",company.id).where("code","=",code).executeTakeFirst();
        if(e)return e;
        return trx.insertInto("parties").values({companyId:company.id,code,name,partyType:type,nationalId:null,phone:"021-55500000",address:"پروژه نمونه",receivableAccountId:rec||null,payableAccountId:pay||null,isActive:true}).returningAll().executeTakeFirstOrThrow();
      };
      const customer=await party(D+"-CUS","شرکت دندان‌گستر نمونه","customer",A.customer,null);
      const supplier=await party(D+"-SUP","مدیکال چین نمونه","supplier",null,A.supplier);

      const warehouse=async(code:string,name:string)=>{
        const e=await trx.selectFrom("inventoryWarehouses").selectAll().where("companyId","=",company.id).where("code","=",code).executeTakeFirst();
        if(e)return e;
        return trx.insertInto("inventoryWarehouses").values({companyId:company.id,code,name,address:"انبار پروژه نمونه",managerName:"مدیر انبار",isActive:true}).returningAll().executeTakeFirstOrThrow();
      };
      const raw=await warehouse(D+"-RAW","انبار مواد اولیه و قطعات");
      const goods=await warehouse(D+"-COM","انبار کالای تجاری");
      const finished=await warehouse(D+"-FG","انبار محصول نهایی");

      const item=async(sku:string,name:string,unit:string,cat:string,p:number,s:number)=>{
        const e=await trx.selectFrom("inventoryItems").selectAll().where("companyId","=",company.id).where("sku","=",sku).executeTakeFirst();
        if(e)return e;
        return trx.insertInto("inventoryItems").values({companyId:company.id,sku,name,unit,category:cat,barcode:null,purchasePrice:p,salesPrice:s,minStock:1,isActive:true}).returningAll().executeTakeFirstOrThrow();
      };
      const motor=await item(D+"-MOTOR","موتور یونیت دندانپزشکی","عدد","قطعه",20000000,26000000);
      const valve=await item(D+"-VALVE","شیر برقی یونیت","عدد","قطعه",8000000,11000000);
      const unit=await item(D+"-UNIT","یونیت دندانپزشکی مدل X","دستگاه","کالای تجاری",100000000,150000000);
      const gloves=await item(D+"-GLOVE","دستکش معاینه","بسته","کالای مصرفی",500000,800000);
      const monitor=await item(D+"-MONITOR","مانیتور علائم حیاتی","دستگاه","تجهیزات پزشکی",85000000,95000000);
      const pump=await item(D+"-PUMP","پمپ تزریق","دستگاه","تجهیزات پزشکی",58000000,69000000);
      const dental=await item(D+"-DENTAL","یونیت دندان‌پزشکی","دستگاه","تجهیزات پزشکی",280000000,330000000);
      const analyzer=await item(D+"-ANALYZER","آنالایزر آزمایشگاهی","دستگاه","تجهیزات پزشکی",450000000,520000000);
      const consumable=await item(D+"-CONSUMABLE","ست مصرفی پزشکی","بسته","مصرفی",450000,600000);
      const board=await item(D+"-BOARD","برد الکترونیکی","عدد","مواد اولیه",4500000,0);
      const casing=await item(D+"-CASING","بدنه و قطعات","عدد","مواد اولیه",3200000,0);
      const cable=await item(D+"-CABLE","کابل پزشکی","عدد","مواد اولیه",850000,0);
      const sensor=await item(D+"-SENSOR","سنسور اکسیژن","عدد","مواد اولیه",1200000,0);
      const finishedProduct=await item(D+"-FINISHED","محصول نهایی پارس‌مد ۱","دستگاه","محصول تولیدی",14600000,22000000);
      const calibration=await item(D+"-FA-CAL","دستگاه کالیبراسیون","دستگاه","دارایی ثابت",150000000,0);

      const voucher=async(no:string,date:string,desc:string,lines:any[])=>{
        const d=lines.reduce((s,x)=>s+Number(x.debit||0),0),c=lines.reduce((s,x)=>s+Number(x.credit||0),0);
        if(Math.round(d)!==Math.round(c)) throw new Error("سناریوی نمونه: سند نامتوازن "+no);
        const v=await trx.insertInto("vouchers").values({companyId:company.id,createdBy:String(user.id),voucherNo:no,voucherDate:iso(date),description:D+" | "+desc,status:"posted"}).returningAll().executeTakeFirstOrThrow();
        await trx.insertInto("voucherLines").values(lines.map(x=>({voucherId:v.id,accountId:x.accountId,debit:Number(x.debit||0),credit:Number(x.credit||0),description:x.description||desc}))).execute();
        return v;
      };
      const v1=await voucher(D+"-001","2026-03-21","افتتاح سرمایه و موجودی بانک و صندوق",[{accountId:A.bank,debit:500000000},{accountId:A.cash,debit:20000000},{accountId:A.capital,credit:520000000}]);
      const v2=await voucher(D+"-002","2026-04-05","خرید قطعات موتور و شیر برقی",[{accountId:A.inventory,debit:360000000},{accountId:A.inputVat,debit:64800000},{accountId:A.supplier,credit:424800000}]);
      const v3=await voucher(D+"-003","2026-04-12","خرید دو دستگاه یونیت",[{accountId:A.inventory,debit:200000000},{accountId:A.inputVat,debit:36000000},{accountId:A.supplier,credit:236000000}]);
      const v4=await voucher(D+"-004","2026-04-18","هزینه حمل و ترخیص",[{accountId:A.freight,debit:20000000},{accountId:A.bank,credit:20000000}]);
      const v5=await voucher(D+"-005","2026-05-10","فروش یک دستگاه یونیت",[{accountId:A.customer,debit:177000000},{accountId:A.revenue,credit:150000000},{accountId:A.outputVat,credit:27000000},{accountId:A.cogs,debit:100000000},{accountId:A.inventory,credit:100000000}]);
      const v6=await voucher(D+"-006","2026-05-20","دریافت از مشتری",[{accountId:A.bank,debit:100000000},{accountId:A.customer,credit:100000000}]);
      const v7=await voucher(D+"-007","2026-05-25","پرداخت به تأمین‌کننده",[{accountId:A.supplier,debit:150000000},{accountId:A.bank,credit:150000000}]);
      const v8=await voucher(D+"-008","2026-06-01","پرداخت هزینه اداری از صندوق",[{accountId:A.freight,debit:5000000},{accountId:A.cash,credit:5000000}]);

      const stock=async(whId:any,it:any,qty:number,cost:number,type:string,no:string,date:string,partyId:any,total:number,tax:number)=>{
        const incoming=["purchase","receipt","sale_return"].includes(type);
        const old=await trx.selectFrom("inventoryStock").selectAll().where("companyId","=",company.id).where("warehouseId","=",whId).where("itemId","=",it.id).executeTakeFirst();
        const q=incoming?qty:-qty;
        if(old) await trx.updateTable("inventoryStock").set({quantity:Number(old.quantity)+q,averageCost:incoming?((Number(old.quantity)*Number(old.averageCost))+(qty*cost))/Math.max(Number(old.quantity)+qty,1):old.averageCost}).where("id","=",old.id).execute();
        else await trx.insertInto("inventoryStock").values({companyId:company.id,warehouseId:whId,itemId:it.id,quantity:q,averageCost:cost}).execute();
        const doc=await trx.insertInto("inventoryDocuments").values({companyId:company.id,warehouseId:whId,documentType:type,documentNo:no,documentDate:iso(date),partyId:partyId||null,partyName:partyId===customer.id?customer.name:partyId===supplier.id?supplier.name:null,referenceNo:D,status:"posted",discountAmount:0,taxAmount:tax,netAmount:total-tax,totalAmount:total,description:"سناریوی جامع پروژه نمونه"}).returningAll().executeTakeFirstOrThrow();
        await trx.insertInto("inventoryDocumentLines").values({documentId:doc.id,itemId:it.id,quantity:qty,unitPrice:cost,totalPrice:qty*cost}).execute();
        return doc;
      };
      await stock(raw.id,motor,10,20000000,"purchase",D+"-P-001","2026-04-05",supplier.id,236000000,36000000);
      await stock(raw.id,valve,20,8000000,"purchase",D+"-P-002","2026-04-05",supplier.id,188800000,28800000);
      await stock(goods.id,unit,2,100000000,"purchase",D+"-P-003","2026-04-12",supplier.id,236000000,36000000);
      await stock(goods.id,unit,1,100000000,"sale",D+"-S-001","2026-05-10",customer.id,177000000,27000000);

      const rawMaterials=[{item:board,qty:100,cost:4500000},{item:casing,qty:100,cost:3200000},{item:cable,qty:200,cost:850000},{item:sensor,qty:300,cost:1200000}];
      const rawTotal=rawMaterials.reduce((s,x)=>s+x.qty*x.cost,0);
      const rawDoc=await trx.insertInto("inventoryDocuments").values({companyId:company.id,warehouseId:raw.id,documentType:"purchase",documentNo:D+"-RAW-OPENING",documentDate:iso("2026-04-01"),partyId:supplier.id,partyName:supplier.name,referenceNo:D,status:"posted",discountAmount:0,taxAmount:0,netAmount:rawTotal,totalAmount:rawTotal,description:"مواد اولیه افتتاحیه سناریوی تجهیزات پزشکی"}).returningAll().executeTakeFirstOrThrow();
      for(const x of rawMaterials){
        await trx.insertInto("inventoryDocumentLines").values({documentId:rawDoc.id,itemId:x.item.id,quantity:x.qty,unitPrice:x.cost,totalPrice:x.qty*x.cost}).execute();
        await trx.insertInto("inventoryStock").values({companyId:company.id,warehouseId:raw.id,itemId:x.item.id,quantity:x.qty,averageCost:x.cost}).execute();
      }
      await voucher(D+"-009","2026-04-01","افتتاح مواد اولیه تجهیزات پزشکی",[{accountId:A.inventory,debit:rawTotal},{accountId:A.supplier,credit:rawTotal}]);

      const fxRate=100000,foreignGoods=60000,freightForeign=3000,insuranceForeign=500,customsLocal=450000000,localOther=50000000;
      const landedTotal=calculateImportLandedCost({foreignGoods,freightForeign,insuranceForeign,exchangeRate:fxRate,customsLocal,otherLocal:localOther});
      await trx.insertInto("fxRates").values({companyId:company.id,currency:"USD",rate:fxRate,rateDate:iso("2026-04-01"),source:D+" | نرخ آزمایشی واردات"}).execute();
      const shipment=await trx.insertInto("importShipments").values({companyId:company.id,shipmentNo:D+"-IMP-001",direction:"import",documentDate:iso("2026-04-01"),supplierName:"تأمین‌کننده تجهیزات پزشکی چین",originCountry:"China",destinationCountry:"Iran",currency:"USD",exchangeRate:fxRate,foreignAmount:foreignGoods,freightForeign,insuranceForeign,customsAmount:customsLocal,clearanceAmount:0,localOtherCost:localOther,totalLocalCost:landedTotal,foreignPayableAmount:foreignGoods+freightForeign+insuranceForeign,paidForeignAmount:0,realizedFxGainLoss:0,unrealizedFxGainLoss:0,status:"draft",description:"واردات آزمایشی ۱۰۰ مانیتور",warehouseId:goods.id}).returningAll().executeTakeFirstOrThrow();
      const importDoc=await trx.insertInto("inventoryDocuments").values({companyId:company.id,warehouseId:goods.id,documentType:"import_receipt",documentNo:D+"-IMP-001-RCV",documentDate:iso("2026-04-01"),partyId:supplier.id,partyName:"تأمین‌کننده تجهیزات پزشکی چین",referenceNo:shipment.shipmentNo,status:"posted",discountAmount:0,taxAmount:0,netAmount:landedTotal,totalAmount:landedTotal,description:"رسید واردات ۱۰۰ مانیتور با بهای تمام‌شده"}).returningAll().executeTakeFirstOrThrow();
      await trx.insertInto("importShipmentLines").values({shipmentId:shipment.id,itemId:monitor.id,quantity:100,foreignUnitCost:600,baseLocalCost:6000000000,allocatedLandedCost:850000000,finalUnitCost:68500000}).execute();
      await trx.insertInto("inventoryDocumentLines").values({documentId:importDoc.id,itemId:monitor.id,quantity:100,unitPrice:68500000,totalPrice:landedTotal}).execute();
      await trx.insertInto("inventoryStock").values({companyId:company.id,warehouseId:goods.id,itemId:monitor.id,quantity:100,averageCost:68500000}).execute();
      const importVoucher=await voucher(D+"-010","2026-04-01","ثبت بهای تمام‌شده واردات مانیتور",[{accountId:A.inventory,debit:landedTotal},{accountId:A.supplier,credit:landedTotal}]);
      await trx.updateTable("importShipments").set({inventoryDocumentId:importDoc.id,voucherId:importVoucher.id,status:"completed"}).where("id","=",shipment.id).execute();

      const productionNo=D+"-PROD-001",used=[{item:board,qty:50},{item:casing,qty:50},{item:cable,qty:100},{item:sensor,qty:50}],materialCost=530000000,laborCost=120000000,overheadCost=80000000,totalProductionCost=730000000;
      const issue=await trx.insertInto("inventoryDocuments").values({companyId:company.id,warehouseId:raw.id,documentType:"production_issue",documentNo:productionNo+"-MAT",documentDate:iso("2026-05-01"),referenceNo:productionNo,status:"posted",discountAmount:0,taxAmount:0,netAmount:materialCost,totalAmount:materialCost,description:"مصرف مواد اولیه تولید ۵۰ محصول پارس‌مد ۱"}).returningAll().executeTakeFirstOrThrow();
      for(const x of used){
        const st=await trx.selectFrom("inventoryStock").selectAll().where("companyId","=",company.id).where("warehouseId","=",raw.id).where("itemId","=",x.item.id).executeTakeFirstOrThrow();
        await trx.updateTable("inventoryStock").set({quantity:Number(st.quantity)-x.qty}).where("id","=",st.id).execute();
        await trx.insertInto("inventoryDocumentLines").values({documentId:issue.id,itemId:x.item.id,quantity:x.qty,unitPrice:Number(x.item.purchasePrice),totalPrice:x.qty*Number(x.item.purchasePrice)}).execute();
      }
      const receipt=await trx.insertInto("inventoryDocuments").values({companyId:company.id,warehouseId:finished.id,documentType:"production_receipt",documentNo:productionNo+"-FG",documentDate:iso("2026-05-31"),referenceNo:productionNo,status:"posted",discountAmount:0,taxAmount:0,netAmount:totalProductionCost,totalAmount:totalProductionCost,description:"ورود محصول نهایی ۵۰ دستگاه پارس‌مد ۱"}).returningAll().executeTakeFirstOrThrow();
      await trx.insertInto("inventoryDocumentLines").values({documentId:receipt.id,itemId:finishedProduct.id,quantity:50,unitPrice:14600000,totalPrice:totalProductionCost}).execute();
      await trx.insertInto("inventoryStock").values({companyId:company.id,warehouseId:finished.id,itemId:finishedProduct.id,quantity:50,averageCost:14600000}).execute();
      await voucher(D+"-011","2026-05-01","انتقال مواد مصرفی به تولید",[{accountId:A.finishedInventory,debit:materialCost},{accountId:A.inventory,credit:materialCost}]);
      await voucher(D+"-012","2026-05-31","سرمایه‌ای‌سازی دستمزد و سربار تولید",[{accountId:A.finishedInventory,debit:laborCost+overheadCost},{accountId:A.salaryExpense,credit:laborCost+overheadCost}]);
      await trx.insertInto("productionCosts").values({companyId:company.id,productionOrderId:issue.id,finishedItemId:finishedProduct.id,finishedQty:50,periodYear:1405,periodMonth:3,materialCost,laborCost,overheadCost,otherCost:0,subcontractCost:0,totalCost:totalProductionCost,unitCost:totalProductionCost/50,standardUnitCost:14600000,variance:0,status:"calculated"}).execute();
      await trx.insertInto("productionWip").values({companyId:company.id,productionOrderId:issue.id,itemId:finishedProduct.id,periodYear:1405,periodMonth:3,openingWip:0,materialCost,laborCost,overheadCost,otherCost:0,transferredToFg:totalProductionCost,closingWip:0,completionPercent:100,status:"closed"}).execute();
      const exportSales=9000*105000,exportCost=146000000;
      const exportShipment=await trx.insertInto("importShipments").values({companyId:company.id,shipmentNo:D+"-EXP-001",direction:"export",documentDate:iso("2026-06-10"),supplierName:customer.name,originCountry:"Iran",destinationCountry:"UAE",currency:"USD",exchangeRate:105000,foreignAmount:9000,freightForeign:0,insuranceForeign:0,customsAmount:0,clearanceAmount:0,localOtherCost:0,totalLocalCost:exportCost,foreignPayableAmount:0,paidForeignAmount:0,realizedFxGainLoss:0,unrealizedFxGainLoss:0,status:"completed",description:"صادرات ۱۰ محصول پارس‌مد ۱",warehouseId:finished.id}).returningAll().executeTakeFirstOrThrow();
      await trx.insertInto("importShipmentLines").values({shipmentId:exportShipment.id,itemId:finishedProduct.id,quantity:10,foreignUnitCost:14600000,baseLocalCost:exportCost,allocatedLandedCost:0,finalUnitCost:14600000}).execute();
      const exportDoc=await trx.insertInto("inventoryDocuments").values({companyId:company.id,warehouseId:finished.id,documentType:"export_issue",documentNo:D+"-EXP-001-OUT",documentDate:iso("2026-06-10"),partyId:customer.id,partyName:customer.name,referenceNo:exportShipment.shipmentNo,status:"posted",discountAmount:0,taxAmount:0,netAmount:exportSales,totalAmount:exportSales,description:"خروج صادراتی ۱۰ محصول پارس‌مد ۱"}).returningAll().executeTakeFirstOrThrow();
      await trx.insertInto("inventoryDocumentLines").values({documentId:exportDoc.id,itemId:finishedProduct.id,quantity:10,unitPrice:14600000,totalPrice:exportCost}).execute();
      const fgStock=await trx.selectFrom("inventoryStock").selectAll().where("companyId","=",company.id).where("warehouseId","=",finished.id).where("itemId","=",finishedProduct.id).executeTakeFirstOrThrow();
      await trx.updateTable("inventoryStock").set({quantity:Number(fgStock.quantity)-10}).where("id","=",fgStock.id).execute();
      const exportVoucher=await voucher(D+"-013","2026-06-10","ثبت فروش و بهای تمام‌شده صادرات",[{accountId:A.customer,debit:exportSales},{accountId:A.revenue,credit:exportSales},{accountId:A.cogs,debit:exportCost},{accountId:A.finishedInventory,credit:exportCost}]);
      await trx.updateTable("importShipments").set({inventoryDocumentId:exportDoc.id,voucherId:exportVoucher.id}).where("id","=",exportShipment.id).execute();
      const assetDoc=await trx.insertInto("inventoryDocuments").values({companyId:company.id,warehouseId:goods.id,documentType:"fixed_asset",documentNo:D+"-FA-001",documentDate:iso("2026-06-01"),referenceNo:"60",status:"posted",discountAmount:0,taxAmount:0,netAmount:150000000,totalAmount:150000000,description:"دستگاه کالیبراسیون تجهیزات پزشکی"}).returningAll().executeTakeFirstOrThrow();
      await trx.insertInto("inventoryDocumentLines").values({documentId:assetDoc.id,itemId:calibration.id,quantity:1,unitPrice:150000000,totalPrice:150000000}).execute();
      await voucher(D+"-014","2026-06-01","سرمایه‌ای‌سازی دستگاه کالیبراسیون",[{accountId:A.fixedAsset,debit:150000000},{accountId:A.supplier,credit:150000000}]);
      const depreciation=2500000;
      const depreciationDoc=await trx.insertInto("inventoryDocuments").values({companyId:company.id,warehouseId:goods.id,documentType:"fixed_asset_depreciation",documentNo:D+"-FA-DEP-001",documentDate:iso("2026-06-30"),referenceNo:"1",sourceDocumentId:assetDoc.id,status:"posted",discountAmount:0,taxAmount:0,netAmount:depreciation,totalAmount:depreciation,description:"استهلاک یک‌ماهه دستگاه کالیبراسیون"}).returningAll().executeTakeFirstOrThrow();
      await voucher(D+"-015","2026-06-30","ثبت استهلاک دستگاه کالیبراسیون",[{accountId:A.depreciationExpense,debit:depreciation},{accountId:A.accumulatedDepreciation,credit:depreciation}]);

      const employeeRows:[string,string,number][]=[
        ["مدیرعامل","مدیریت عالی",120000000],["مدیر عملیات","مدیریت ارشد",85000000],["مدیر مالی","مدیریت ارشد",90000000],["مدیر فروش","مدیریت",70000000],["مدیر واردات","مدیریت",65000000],["مدیر تولید","مدیریت",70000000],["مدیر کیفیت و رگولاتوری","مدیریت تخصصی",60000000],["مدیر منابع انسانی","مدیریت",55000000],["مدیر فناوری اطلاعات","مدیریت",60000000],["سرپرست حسابداری","سرپرستی",55000000],["حسابدار ارشد","کارشناسی ارشد",45000000],["حسابدار پرداختنی","کارشناسی",35000000],["حسابدار دریافتنی","کارشناسی",35000000],["کارشناس حقوق و دستمزد","کارشناسی",32000000],["حسابدار بهای تمام‌شده","کارشناسی",40000000],["مدیر انبار","مدیریت",40000000],["کنترل‌گر موجودی","کارشناسی",30000000],["انباردار ۱","عملیاتی",22000000],["انباردار ۲","عملیاتی",22000000],["انباردار ۳","عملیاتی",22000000],["کارشناس خرید","کارشناسی",35000000],["کارشناس واردات","کارشناسی",38000000],["کارشناس صادرات","کارشناسی",38000000],["کارشناس فروش ۱","کارشناسی",30000000],["کارشناس فروش ۲","کارشناسی",30000000],["کارشناس فروش ۳","کارشناسی",30000000],["سرپرست تولید","سرپرستی",42000000],["تکنسین تولید ۱","فنی",30000000],["تکنسین تولید ۲","فنی",30000000],["بازرس کیفیت","فنی",28000000]
      ];
      const payrollCalc=calculatePayrollScenario(employeeRows.map(x=>x[2]));
      for(let i=0;i<employeeRows.length;i++){
        const [name,grade,base]=employeeRows[i],no=String(i+1).padStart(2,"0"),pay=payrollCalc.rows[i],gross=pay.gross,empIns=pay.employeeInsurance,tax=pay.tax,net=pay.net,employerIns=pay.employerInsurance,totalCost=pay.totalCost;
        const emp=await trx.insertInto("inventoryDocuments").values({companyId:company.id,warehouseId:raw.id,documentType:"payroll_employee",documentNo:D+"-EMP-"+no,documentDate:iso("2026-06-30"),discountAmount:0,taxAmount:0,netAmount:0,referenceNo:name,totalAmount:0,status:"posted",description:D+" | "+name+" · "+grade+" · حقوق پایه "+base}).returningAll().executeTakeFirstOrThrow();
        const runDoc=await trx.insertInto("inventoryDocuments").values({companyId:company.id,warehouseId:raw.id,documentType:"payroll_run",documentNo:D+"-PAY-"+no,documentDate:iso("2026-06-30"),discountAmount:empIns,taxAmount:tax,netAmount:net,referenceNo:"1405-03",sourceDocumentId:emp.id,totalAmount:totalCost,status:"posted",description:D+" | حقوق "+name}).returningAll().executeTakeFirstOrThrow();
        const v=await trx.insertInto("vouchers").values({companyId:company.id,createdBy:String(user.id),voucherNo:D+"-PAYV-"+no,voucherDate:iso("2026-06-30"),description:D+" | ثبت حقوق "+name,status:"posted"}).returningAll().executeTakeFirstOrThrow();
        await trx.insertInto("voucherLines").values([{voucherId:v.id,accountId:A.salaryExpense,debit:totalCost,credit:0,description:"هزینه حقوق و بیمه کارفرما"},{voucherId:v.id,accountId:A.salaryPayable,debit:0,credit:net,description:"خالص پرداختنی"},{voucherId:v.id,accountId:A.insurancePayable,debit:0,credit:empIns+employerIns,description:"بیمه پرداختنی"},{voucherId:v.id,accountId:A.payrollTaxPayable,debit:0,credit:tax,description:"مالیات حقوق آزمایشی"}]).execute();
        void runDoc;
      }
      const productionCenter=await trx.insertInto("costCenters").values({companyId:company.id,code:D+"-CC-PROD",name:"مرکز هزینه تولید آزمایشی",isActive:true}).returningAll().executeTakeFirstOrThrow();
      const materialElement=await trx.insertInto("costElements").values({companyId:company.id,code:D+"-EL-MAT",name:"مواد مستقیم سناریو",elementType:"material",isActive:true}).returningAll().executeTakeFirstOrThrow();
      const laborElement=await trx.insertInto("costElements").values({companyId:company.id,code:D+"-EL-LAB",name:"دستمزد مستقیم سناریو",elementType:"labor",isActive:true}).returningAll().executeTakeFirstOrThrow();
      const overheadElement=await trx.insertInto("costElements").values({companyId:company.id,code:D+"-EL-OVH",name:"سربار تولید سناریو",elementType:"overhead",isActive:true}).returningAll().executeTakeFirstOrThrow();
      for(const [element,amount,description,qty] of [[materialElement,530000000,"مواد مستقیم تولید",50],[laborElement,120000000,"دستمزد مستقیم تولید",50],[overheadElement,80000000,"سربار تولید",50]] as any[]){
        await trx.insertInto("costTransactions").values({companyId:company.id,transactionDate:iso("2026-05-31"),costCenterId:productionCenter.id,costElementId:element.id,itemId:finishedProduct.id,productionOrderId:issue.id,amount,quantity:qty,allocationBasis:"quantity",sourceType:"scenario",sourceId:issue.id,description:D+" | "+description}).execute();
      }
      await trx.insertInto("costAllocations").values({companyId:company.id,periodYear:1405,periodMonth:3,sourceCostElementId:overheadElement.id,targetCostCenterId:productionCenter.id,basis:"weight",sourceAmount:80000000,allocatedAmount:80000000,productionOrderId:issue.id}).execute();
      const budget=await trx.insertInto("budgets").values({companyId:company.id,name:D+" | بودجه تولید خرداد ۱۴۰۵",fiscalYear:1405,startDate:iso("2026-05-01"),endDate:iso("2026-05-31"),notes:"بودجه فرضی برای آزمون یکپارچه",status:"draft",version:"1"}).returningAll().executeTakeFirstOrThrow();
      await trx.insertInto("budgetLines").values({budgetId:budget.id,periodMonth:3,accountId:A.salaryExpense,costCenterId:productionCenter.id,budgetAmount:1800000000,description:"بودجه حقوق و تولید"}).execute();
      await trx.insertInto("taxTransactions").values([
        {companyId:company.id,transactionDate:iso("2026-04-01"),transactionType:"purchase",baseAmount:600000000,taxRate:9,taxAmount:54000000,withholdingAmount:0,currency:"IRR",documentNo:D+"-TAX-INPUT-01",description:D+" | تراکنش آزمایشی مالیات خرید",inputAccountId:A.inputVat,outputAccountId:null,withholdingAccountId:null,partyId:supplier.id,referenceId:importDoc.id,referenceType:"import",status:"draft"},
        {companyId:company.id,transactionDate:iso("2026-05-10"),transactionType:"sale",baseAmount:150000000,taxRate:9,taxAmount:13500000,withholdingAmount:0,currency:"IRR",documentNo:D+"-TAX-OUTPUT-01",description:D+" | تراکنش آزمایشی مالیات فروش",inputAccountId:null,outputAccountId:A.outputVat,withholdingAccountId:null,partyId:customer.id,referenceId:v5.id,referenceType:"sale",status:"draft"}
      ]).execute();

      const bank=await trx.insertInto("bankAccounts").values({companyId:company.id,accountId:A.bank,bankName:"بانک ملی",branchName:"مرکزی",accountNumber:D+"-001",iban:"IR123456789012345678901234",cardNumber:null,ownerName:company.name,openingBalance:500000000,isActive:true}).returningAll().executeTakeFirstOrThrow();
      const cash=await trx.insertInto("treasuryCashAccounts").values({companyId:company.id,accountId:A.cash,name:D+"-صندوق مرکزی",custodianName:"امین خزانه",openingBalance:20000000,isActive:true}).returningAll().executeTakeFirstOrThrow();

      const bt1=await trx.insertInto("bankTransactions").values({companyId:company.id,bankAccountId:bank.id,transactionType:"receipt",amount:100000000,transactionDate:iso("2026-05-20"),description:"دریافت از مشتری دندان‌گستر",referenceNo:D+"-BT-01",contraBankAccountId:null,voucherId:v6.id}).returningAll().executeTakeFirstOrThrow();
      const bt2=await trx.insertInto("bankTransactions").values({companyId:company.id,bankAccountId:bank.id,transactionType:"payment",amount:150000000,transactionDate:iso("2026-05-25"),description:"پرداخت به تأمین‌کننده",referenceNo:D+"-BT-02",contraBankAccountId:null,voucherId:v7.id}).returningAll().executeTakeFirstOrThrow();
      const bt3=await trx.insertInto("bankTransactions").values({companyId:company.id,bankAccountId:bank.id,transactionType:"payment",amount:20000000,transactionDate:iso("2026-04-18"),description:"حمل و ترخیص",referenceNo:D+"-BT-03",contraBankAccountId:null,voucherId:v4.id}).returningAll().executeTakeFirstOrThrow();
      await trx.insertInto("treasuryCashTransactions").values({companyId:company.id,cashAccountId:cash.id,transactionType:"payment",amount:5000000,transactionDate:iso("2026-06-01"),description:"هزینه اداری",referenceNo:D+"-CT-01",voucherId:v8.id}).execute();

      await trx.insertInto("treasuryChecks").values([
        {companyId:company.id,direction:"received",checkNumber:D+"-RC-01",bankAccountId:bank.id,bankName:"بانک ملی",branchName:"مرکزی",partyName:customer.name,amount:50000000,issueDate:iso("2026-05-20"),dueDate:iso("2026-07-20"),status:"pending",referenceNo:D,description:"چک دریافتی مشتری",voucherId:null},
        {companyId:company.id,direction:"issued",checkNumber:D+"-IC-01",bankAccountId:bank.id,bankName:"بانک ملی",branchName:"مرکزی",partyName:supplier.name,amount:70000000,issueDate:iso("2026-05-25"),dueDate:iso("2026-07-25"),status:"pending",referenceNo:D,description:"چک پرداختی تأمین‌کننده",voucherId:null}
      ]).execute();

      const statementRows=await trx.insertInto("bankStatementLines").values([
        {companyId:company.id,bankAccountId:bank.id,statementDate:iso("2026-04-18"),valueDate:iso("2026-04-18"),externalId:D+"-ST-01",debitAmount:20000000,creditAmount:0,balanceAfter:480000000,rawText:"پرداخت حمل و ترخیص",matchStatus:"matched",matchedBankTransactionId:bt3.id,description:"حمل و ترخیص",referenceNo:D+"-BT-03"},
... (output capped at 40000 chars — continue with read_file path: "endpoints/financial/demoScenario_POST.ts" offset: 274)