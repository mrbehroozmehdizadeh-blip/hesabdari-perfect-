import {db} from "../../helpers/db";
import {getServerUserSession} from "../../helpers/getServerUserSession";

const DEMO = "DEMO-1405";
const round = (n:number) => Math.round(n);

export async function handle(request:Request) {
  try {
    const {user}=await getServerUserSession(request);
    // Report only the isolated scenario company, never the primary financial company.
    const company=await db.selectFrom("companies").selectAll()
      .where("ownerUserId","=",String(user.id)).where("name","=","محیط مستقل سناریوی تست - DEMO-1405").executeTakeFirst();
    if(!company) return new Response(JSON.stringify({company:"محیط آزمایشی هنوز ساخته نشده",exists:false,allCorePassed:false,moduleCoverage:[],checks:{vouchers:0,voucherLines:0,voucherBalanced:false,inventoryDocuments:0,inventoryDocumentLines:0,items:0,parties:0,bankAccounts:0,cashAccounts:0,checks:0,statementLines:0,matchedStatementLines:0,reconciliations:0,reconciliationDifference:null,bankMatch:false,bankBalance:0,cashBalance:0,control:{inventoryAccountingMatch:false,balanceSheetBalanced:false}},stock:[]}),{headers:{"Content-Type":"application/json"}});

    const [
      vouchers, voucherLines, docs, items, stock, parties, banks, cash, checks,
      statementLines, reconciliations, docLines, reconciliationItems, bankTx,
      cashTx, taxTransactions, taxPeriods, shipments, shipmentLines, costTransactions,
      allocations, productionCosts, wip, budgets, fxRates, centers, elements, payrollEmployees, payrollRuns, fixedAssets, depreciationDocs
    ]=await Promise.all([
      db.selectFrom("vouchers").selectAll().where("companyId","=",company.id).where("description","like",DEMO+" |%").execute(),
      db.selectFrom("voucherLines").innerJoin("vouchers","vouchers.id","voucherLines.voucherId")
        .select(["voucherLines.debit","voucherLines.credit"]).where("vouchers.companyId","=",company.id)
        .where("vouchers.description","like",DEMO+" |%").execute(),
      db.selectFrom("inventoryDocuments").selectAll().where("companyId","=",company.id).where("documentNo","like",DEMO+"-%")
        .where("documentType","in",["purchase","receipt","sale_return","sale","export_issue","import_receipt","production_issue","production_receipt"]).execute(),
      db.selectFrom("inventoryItems").selectAll().where("companyId","=",company.id).where("sku","like",DEMO+"-%").execute(),
      db.selectFrom("inventoryStock").innerJoin("inventoryItems","inventoryItems.id","inventoryStock.itemId")
        .select(["inventoryStock.quantity","inventoryStock.averageCost","inventoryItems.name","inventoryStock.warehouseId"])
        .where("inventoryStock.companyId","=",company.id).where("inventoryItems.sku","like",DEMO+"-%").execute(),
      db.selectFrom("parties").selectAll().where("companyId","=",company.id).where("code","like",DEMO+"-%").execute(),
      db.selectFrom("bankAccounts").selectAll().where("companyId","=",company.id).where("accountNumber","like",DEMO+"-%").execute(),
      db.selectFrom("treasuryCashAccounts").selectAll().where("companyId","=",company.id).where("name","like",DEMO+"-%").execute(),
      db.selectFrom("treasuryChecks").selectAll().where("companyId","=",company.id).where("referenceNo","=",DEMO).execute(),
      db.selectFrom("bankStatementLines").selectAll().where("companyId","=",company.id).where("externalId","like",DEMO+"-%").execute(),
      db.selectFrom("bankReconciliations").innerJoin("bankAccounts","bankAccounts.id","bankReconciliations.bankAccountId")
        .selectAll("bankReconciliations").where("bankReconciliations.companyId","=",company.id).where("bankAccounts.accountNumber","like",DEMO+"-%").execute(),
      db.selectFrom("inventoryDocumentLines").innerJoin("inventoryDocuments","inventoryDocuments.id","inventoryDocumentLines.documentId")
        .select(["inventoryDocumentLines.id"]).where("inventoryDocuments.companyId","=",company.id)
        .where("inventoryDocuments.documentNo","like",DEMO+"-%").execute(),
      db.selectFrom("bankReconciliationItems").innerJoin("bankReconciliations","bankReconciliations.id","bankReconciliationItems.reconciliationId")
        .select(["bankReconciliationItems.id","bankReconciliationItems.itemStatus","bankReconciliationItems.bankTransactionId"])
        .where("bankReconciliations.companyId","=",company.id).where("bankReconciliations.bankAccountId","in",
          db.selectFrom("bankAccounts").select("id").where("companyId","=",company.id).where("accountNumber","like",DEMO+"-%")).execute(),
      db.selectFrom("bankTransactions").innerJoin("bankAccounts","bankAccounts.id","bankTransactions.bankAccountId")
        .select(["bankTransactions.id","bankTransactions.transactionType","bankTransactions.amount"])
        .where("bankTransactions.companyId","=",company.id).where("bankAccounts.accountNumber","like",DEMO+"-%").execute(),
      db.selectFrom("treasuryCashTransactions").innerJoin("treasuryCashAccounts","treasuryCashAccounts.id","treasuryCashTransactions.cashAccountId")
        .select(["treasuryCashTransactions.id"]).where("treasuryCashTransactions.companyId","=",company.id)
        .where("treasuryCashAccounts.name","like",DEMO+"-%").execute(),
      db.selectFrom("taxTransactions").select("id").where("companyId","=",company.id).where("documentNo","like",DEMO+"-%").execute(),
      db.selectFrom("taxPeriods").select("id").where("companyId","=",company.id).where("periodYear","=",1405).where("periodMonth","=",3).execute(),
      db.selectFrom("importShipments").select(["id","direction","totalLocalCost","foreignAmount","exchangeRate","shipmentNo"]).where("companyId","=",company.id).where("shipmentNo","like",DEMO+"-%").execute(),
      db.selectFrom("importShipmentLines").innerJoin("importShipments","importShipments.id","importShipmentLines.shipmentId")
        .select(["importShipmentLines.id"]).where("importShipments.companyId","=",company.id).where("importShipments.shipmentNo","like",DEMO+"-%").execute(),
      db.selectFrom("costTransactions").select(["id","amount"]).where("companyId","=",company.id).where("description","like",DEMO+" |%").execute(),
      db.selectFrom("costAllocations").innerJoin("costElements","costElements.id","costAllocations.sourceCostElementId")
        .select(["costAllocations.id"]).where("costAllocations.companyId","=",company.id).where("costElements.code","like",DEMO+"-%").execute(),
      db.selectFrom("productionCosts").innerJoin("inventoryDocuments","inventoryDocuments.id","productionCosts.productionOrderId")
        .select(["productionCosts.id","productionCosts.totalCost","productionCosts.finishedQty"]).where("productionCosts.companyId","=",company.id).where("inventoryDocuments.documentNo","like",DEMO+"-%").execute(),
      db.selectFrom("productionWip").innerJoin("inventoryDocuments","inventoryDocuments.id","productionWip.productionOrderId")
        .select(["productionWip.id","productionWip.transferredToFg","productionWip.closingWip"]).where("productionWip.companyId","=",company.id).where("inventoryDocuments.documentNo","like",DEMO+"-%").execute(),
      db.selectFrom("budgets").select("id").where("companyId","=",company.id).where("name","like",DEMO+" |%").execute(),
      db.selectFrom("fxRates").select("id").where("companyId","=",company.id).where("source","like",DEMO+" |%").execute(),
      db.selectFrom("costCenters").select("id").where("companyId","=",company.id).where("code","like",DEMO+"-%").execute(),
      db.selectFrom("costElements").select("id").where("companyId","=",company.id).where("code","like",DEMO+"-%").execute(),
      db.selectFrom("inventoryDocuments").selectAll().where("companyId","=",company.id).where("documentNo","like",DEMO+"-%").where("documentType","=","payroll_employee").execute(),
      db.selectFrom("inventoryDocuments").selectAll().where("companyId","=",company.id).where("documentNo","like",DEMO+"-%").where("documentType","=","payroll_run").execute(),
      db.selectFrom("inventoryDocuments").select("id").where("companyId","=",company.id).where("documentNo","like",DEMO+"-%").where("documentType","=","fixed_asset").execute(),
      db.selectFrom("inventoryDocuments").select("id").where("companyId","=",company.id).where("documentNo","like",DEMO+"-%").where("documentType","=","fixed_asset_depreciation").execute()
    ]);

    const debit=voucherLines.reduce((s,x)=>s+Number(x.debit),0);
    const credit=voucherLines.reduce((s,x)=>s+Number(x.credit),0);
    const balanceByCode=(code:string)=>voucherLinesWithCodes.filter(x=>x.code===code)
      .reduce((s,x)=>s+Number(x.debit)-Number(x.credit),0);
    const voucherLinesWithCodes=await db.selectFrom("voucherLines")
      .innerJoin("vouchers","vouchers.id","voucherLines.voucherId")
      .innerJoin("accounts","accounts.id","voucherLines.accountId")
      .select(["accounts.code","voucherLines.debit","voucherLines.credit"])
      .where("vouchers.companyId","=",company.id).where("vouchers.description","like",DEMO+" |%").execute();
    const inventoryStockValue=stock.reduce((s,x)=>s+Number(x.quantity)*Number(x.averageCost),0);
    const inventoryLedger=balanceByCode("110401")+balanceByCode("110402");
    const assets=balanceByCode("110202")+balanceByCode("110303")+balanceByCode("110101")+inventoryLedger+balanceByCode("110501")+balanceByCode("120101")+balanceByCode("120102");
    const liabilitiesAndEquity=-(balanceByCode("210102")+balanceByCode("210201")+balanceByCode("210103")+balanceByCode("210104")+balanceByCode("210105")+balanceByCode("3101")+balanceByCode("4101"))+balanceByCode("5103")+balanceByCode("5104")+balanceByCode("5105")+balanceByCode("5106");
    const payableBalance=-(balanceByCode("210102")+balanceByCode("210201")+balanceByCode("210103")+balanceByCode("210104")+balanceByCode("210105"));
    const bank=banks[0]?Number(banks[0].openingBalance):0;
    const bankBalance=bank+bankTx.reduce((s,x)=>s+(x.transactionType==="receipt"||x.transactionType==="transfer_in"?1:-1)*Number(x.amount),0);
    const actualCashTx=cash[0]?await db.selectFrom("treasuryCashTransactions").selectAll()
      .where("companyId","=",company.id).where("cashAccountId","=",cash[0].id).execute():[];
    const calculatedCash=cash[0]?Number(cash[0].openingBalance)+actualCashTx.reduce((s,x)=>s+(x.transactionType==="receipt"?1:-1)*Number(x.amount),0):0;
    const reconciliation=reconciliations[0];
    const matchedStatementLines=statementLines.filter(x=>x.matchStatus==="matched"&&x.matchedBankTransactionId!==null).length;
    const inventoryMatch=round(inventoryStockValue)===round(inventoryLedger);
    const balanceSheetMatch=round(assets)===round(liabilitiesAndEquity);
    const voucherMatch=round(debit)===round(credit);
    const reconciledTransactionIds=new Set(reconciliationItems.map(x=>String(x.bankTransactionId)));
    const demoTransactionIds=new Set(bankTx.map(x=>String(x.id)));
    const bankMatch=Boolean(reconciliation)&&round(Number(reconciliation.difference))===0&&
      statementLines.length>0&&matchedStatementLines===statementLines.length&&
      reconciliationItems.length===bankTx.length&&reconciledTransactionIds.size===bankTx.length&&
      [...reconciledTransactionIds].every(id=>demoTransactionIds.has(id))&&
      reconciliationItems.every(x=>x.itemStatus==="matched");
    const control={
      inventoryAccountingMatch:inventoryMatch,balanceSheetBalanced:balanceSheetMatch,
      bankExpected:430000000,cashExpected:15000000,receivableExpected:77000000,
      payableExpected:10704300000,inventoryExpected:8664000000,profitExpected:-845000000,
      assets,assetsExpected:10379300000,liabilitiesAndEquity,payableBalance,inventoryStockValue,inventoryLedger,
      profit:-balanceByCode("4101")-balanceByCode("5103")-balanceByCode("5104")-balanceByCode("5105")-balanceByCode("5106"),
      bankBalance,calculatedCash
    };

    // The registry is deliberately additive: when a new module is implemented, add its gate here.
    // A module with no scenario fixture is reported as not_tested, never as passed.
    const moduleCoverage=[
      {key:"accounting",label:"حسابداری، تراز اسناد و ترازنامه",status:vouchers.length>=40&&voucherLines.length>=100&&voucherMatch&&balanceSheetMatch&&round(assets)===10379300000&&round(payableBalance)===10704300000&&round(inventoryStockValue)===8664000000&&round(-balanceByCode("4101")-balanceByCode("5103")-balanceByCode("5104")-balanceByCode("5105")-balanceByCode("5106"))===-845000000?"passed":"failed",evidence:{vouchers:vouchers.length,lines:voucherLines.length,debit,credit,balanceSheetMatch,assets,assetsExpected:10379300000,liabilitiesAndEquity,payableBalance,payableExpected:10704300000,inventoryStockValue,inventoryExpected:8664000000,profit:-balanceByCode("4101")-balanceByCode("5103")-balanceByCode("5104")-balanceByCode("5105")-balanceByCode("5106"),profitExpected:-845000000}},
      {key:"inventory",label:"کالا، گردش انبار و بهای موجودی",status:docs.length>=4&&docLines.length>=4&&items.length>=4&&inventoryMatch?"passed":"failed",evidence:{documents:docs.length,lines:docLines.length,items:items.length}},
      {key:"treasury",label:"بانک، صندوق، چک و مغایرت‌گیری",status:banks.length>0&&cash.length>0&&checks.length>=2&&bankTx.length>=3&&cashTx.length>0&&bankMatch&&round(calculatedCash)===15000000&&round(bankBalance)===430000000?"passed":"failed",evidence:{bankAccounts:banks.length,cashAccounts:cash.length,checks:checks.length,bankTransactions:bankTx.length,cashTransactions:cashTx.length,statementLines:statementLines.length,matchedStatementLines,reconciliationItems:reconciliationItems.length}},
      {key:"tax",label:"مالیات و ارزش افزوده",status:taxTransactions.length>=2?"passed":"not_tested",evidence:{taxTransactions:taxTransactions.length,taxPeriods:taxPeriods.length,note:"قبولی تراکنش‌های نمونه به معنی تأیید اظهارنامه قانونی نیست"}},
      {key:"costing",label:"مراکز هزینه و تخصیص سربار",status:costTransactions.length===3&&round(costTransactions.reduce((s,x)=>s+Number(x.amount),0))===730000000&&allocations.length>0&&centers.length>0&&elements.length===3?"passed":"failed",evidence:{costTransactions:costTransactions.length,totalCost:costTransactions.reduce((s,x)=>s+Number(x.amount),0),expectedTotalCost:730000000,allocations:allocations.length,centers:centers.length,elements:elements.length}},
      {key:"production",label:"تولید و کالای در جریان ساخت",status:productionCosts.length===1&&wip.length===1&&round(Number(productionCosts[0]?.totalCost))===730000000&&round(Number(productionCosts[0]?.finishedQty))===50&&round(Number(wip[0]?.transferredToFg))===730000000&&round(Number(wip[0]?.closingWip))===0?"passed":"failed",evidence:{productionCosts:productionCosts.length,totalCost:Number(productionCosts[0]?.totalCost||0),finishedQty:Number(productionCosts[0]?.finishedQty||0),wip:wip.length,transferredToFinishedGoods:Number(wip[0]?.transferredToFg||0),closingWip:Number(wip[0]?.closingWip||0),expectedTotalCost:730000000,expectedFinishedQty:50}},
      {key:"import_export",label:"واردات، پرداخت ارزی و بهای تمام‌شده واردات",status:shipments.some(x=>x.direction==="import"&&round(Number(x.totalLocalCost))===6850000000&&round(Number(x.foreignAmount))===60000&&round(Number(x.exchangeRate))===100000)&&shipments.some(x=>x.direction==="export"&&round(Number(x.foreignAmount))===9000&&round(Number(x.exchangeRate))===105000)&&shipmentLines.length>=2&&fxRates.length>0?"passed":"failed",evidence:{shipments:shipments.length,imports:shipments.filter(x=>x.direction==="import").map(x=>({shipmentNo:x.shipmentNo,totalLocalCost:Number(x.totalLocalCost),foreignAmount:Number(x.foreignAmount),exchangeRate:Number(x.exchangeRate)})),exports:shipments.filter(x=>x.direction==="export").map(x=>({shipmentNo:x.shipmentNo,totalLocalCost:Number(x.totalLocalCost),foreignAmount:Number(x.foreignAmount),exchangeRate:Number(x.exchangeRate)})),shipmentLines:shipmentLines.length,fxRates:fxRates.length,expectedImportLandedCost:6850000000,expectedImportUsd:60000}},
      {key:"budget",label:"بودجه و پیش‌بینی",status:budgets.length>0?"passed":"not_tested",evidence:{budgets:budgets.length}},
      {key:"fixed_assets",label:"دارایی ثابت و استهلاک",status:fixedAssets.length>0&&depreciationDocs.length>0?"passed":"not_tested",evidence:{assets:fixedAssets.length,depreciationDocuments:depreciationDocs.length}},
      {key:"payroll",label:"حقوق، بیمه و کسورات",status:payrollEmployees.length===30&&payrollRuns.length===30&&round(payrollRuns.reduce((s,x)=>s+Number(x.discountAmount)+Number(x.taxAmount)+Number(x.netAmount),0))===1579000000?"passed":"failed",evidence:{employees:payrollEmployees.length,payrollRuns:payrollRuns.length,totalGross:payrollRuns.reduce((s,x)=>s+Number(x.discountAmount)+Number(x.taxAmount)+Number(x.netAmount),0),expectedGross:1579000000,note:"مبالغ نمونه فرضی‌اند و جایگزین محاسبه قانونی حقوق نیستند"}},
      {key:"audit_controls",label:"حسابرسی و کنترل داخلی",status:"not_tested",evidence:{negativeTestsPlanned:["سند نامتوازن","حساب غیرفعال","موجودی منفی","فاکتور تکراری","تطبیق بانکی تکراری","تغییر سند قطعی","دسترسی غیرمجاز"],note:"آزمون‌های منفی هنوز در محیط جداگانه اجرا نشده‌اند"}},
      {key:"holding_consolidation",label:"هلدینگ و تلفیق",status:"not_tested",evidence:{note:"مدل داده مستقل شرکت‌های تابعه و حذف معاملات درون‌گروهی هنوز پیاده‌سازی نشده است"}},
      {key:"period_close",label:"بستن دوره مالی",status:"not_tested",evidence:{note:"پس از عبور همه کنترل‌های زیر باید با دوره آزمایشی اجرا شود"}},
      {key:"harvey_ai",label:"دستیار هوشمند مالی",status:"not_tested",evidence:{note:"نیازمند آزمون رفتاری مستقل و معیارهای پذیرش"}},
      {key:"offline_sync",label:"کار آفلاین و همگام‌سازی",status:"not_tested",evidence:{note:"آزمون آفلاین/تعارض همگام‌سازی هنوز پیاده‌سازی نشده"}},
      {key:"international_comms",label:"ارتباطات بین‌المللی",status:"not_tested",evidence:{note:"در انتظار ساخت ماژول مستقل"}}
    ];
    const allCorePassed=moduleCoverage.filter(x=>["accounting","inventory","treasury"].includes(x.key)).every(x=>x.status==="passed");
    return new Response(JSON.stringify({
      company:company.name,exists:vouchers.length>0,allCorePassed,moduleCoverage,
      checks:{
        vouchers:vouchers.length,voucherLines:voucherLines.length,voucherBalanced:voucherMatch,debit,credit,
        inventoryDocuments:docs.length,inventoryDocumentLines:docLines.length,items:items.length,parties:parties.length,
        bankAccounts:banks.length,cashAccounts:cash.length,checks:checks.length,statementLines:statementLines.length,
        matchedStatementLines,reconciliations:reconciliations.length,reconciliationDifference:reconciliation?Number(reconciliation.difference):null,
        bankMatch,bankBalance,cashBalance:calculatedCash,control
      },stock
    }),{headers:{"Content-Type":"application/json"}});
  } catch(e) {
    return new Response(JSON.stringify({error:e instanceof Error?e.message:"خطا"}),{status:400,headers:{"Content-Type":"application/json"}});
  }
}
