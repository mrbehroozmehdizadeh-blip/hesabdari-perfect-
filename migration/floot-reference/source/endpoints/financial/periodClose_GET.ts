import {db} from "../../helpers/db";
import {getServerUserSession} from "../../helpers/getServerUserSession";
import {NotAuthenticatedError} from "../../helpers/getSetServerSession";
import superjson from "superjson";
export async function handle(request:Request){
 try{
  const {user}=await getServerUserSession(request);
  const company=await db.selectFrom("companies").selectAll().where("ownerUserId","=",String(user.id)).orderBy("id","asc").executeTakeFirst();
  if(!company) throw new Error("شرکت مالی پیدا نشد");
  const [vouchers,lines,recs,stock,checks,accounts,inventoryDocs,taxPeriods]=await Promise.all([
   db.selectFrom("vouchers").selectAll().where("companyId","=",company.id).execute(),
   db.selectFrom("voucherLines").innerJoin("vouchers","vouchers.id","voucherLines.voucherId").select(["voucherLines.voucherId","voucherLines.debit","voucherLines.credit","voucherLines.accountId","vouchers.status"]).where("vouchers.companyId","=",company.id).execute(),
   db.selectFrom("bankReconciliations").selectAll().where("companyId","=",company.id).execute(),
   db.selectFrom("inventoryStock").selectAll().where("companyId","=",company.id).execute(),
   db.selectFrom("treasuryChecks").selectAll().where("companyId","=",company.id).execute(),
   db.selectFrom("accounts").selectAll().where("companyId","=",company.id).execute(),
   db.selectFrom("inventoryDocuments").selectAll().where("companyId","=",company.id).execute(),
   db.selectFrom("taxPeriods").selectAll().where("companyId","=",company.id).orderBy("periodYear","desc").orderBy("periodMonth","desc").limit(1).execute()
  ]);
  type Status="pass"|"warning"|"fail"; type Severity="low"|"medium"|"high"|"critical";
  const checksOut:any[]=[];
  const add=(id:string,category:string,title:string,status:Status,severity:Severity,message:string,extra:any={})=>checksOut.push({id,category,title,status,severity,message,...extra});
  const byVoucher=new Map<string,{debit:number;credit:number}>();
  for(const x of lines){const k=String(x.voucherId),old=byVoucher.get(k)||{debit:0,credit:0};old.debit+=Number(x.debit);old.credit+=Number(x.credit);byVoucher.set(k,old);}
  const unbalanced=[...byVoucher.entries()].filter(([,x])=>Math.round(x.debit)!==Math.round(x.credit));
  add("close-vouchers-balance","حسابداری","تراز تمام اسناد",unbalanced.length?"fail":"pass",unbalanced.length?"critical":"low",unbalanced.length?unbalanced.length+" سند نامتوازن است و بستن دوره مجاز نیست":"تمام اسناد دارای تراز بدهکار/بستانکار هستند",{count:unbalanced.length,refs:unbalanced.slice(0,20).map(([id])=>id)});
  const unposted=vouchers.filter(v=>String(v.status)!=="posted");
  add("close-vouchers-posted","حسابداری","نهایی‌شدن اسناد",unposted.length?"fail":"pass",unposted.length?"high":"low",unposted.length?unposted.length+" سند هنوز نهایی نشده است":"همه اسناد دوره نهایی شده‌اند",{count:unposted.length,refs:unposted.slice(0,20).map(v=>v.id)});
  const negative=stock.filter(x=>Number(x.quantity)<0);
  add("close-negative-stock","انبار","موجودی منفی",negative.length?"fail":"pass",negative.length?"high":"low",negative.length?negative.length+" قلم/انبار دارای موجودی منفی است":"موجودی منفی وجود ندارد",{count:negative.length,refs:negative.slice(0,20).map(x=>x.id)});
  const inventoryAccounts=accounts.filter(a=>String(a.code).startsWith("1104"));
  // Inventory-to-ledger reconciliation must compare stock with posted accounting only.
  const inventoryLedger=inventoryAccounts.reduce((s,a)=>s+lines.filter(x=>String(x.accountId)===String(a.id)&&String(x.status)==="posted").reduce((n,x)=>n+Number(x.debit)-Number(x.credit),0),0);
  const stockValue=stock.reduce((s,x)=>s+Number(x.quantity)*Number(x.averageCost),0);
  const invDiff=Math.round(stockValue)-Math.round(inventoryLedger);
  add("close-inventory-ledger","مغایرت","انبار ↔ حسابداری",invDiff?"fail":"pass",invDiff?"high":"low",invDiff?"اختلاف ارزش موجودی "+Math.abs(invDiff).toLocaleString("fa-IR")+" تومان است":"ارزش موجودی با حسابداری منطبق است",{value:stockValue,expected:inventoryLedger});
  const unresolvedRecs=recs.filter(x=>Math.round(Number(x.difference))!==0 || !["completed","closed","reconciled"].includes(String(x.status).toLowerCase()));
  add("close-bank-reconciliation","خزانه","مغایرت بانکی",unresolvedRecs.length?"fail":"pass",unresolvedRecs.length?"high":"low",unresolvedRecs.length?unresolvedRecs.length+" مغایرت/مورد تطبیق بانکی حل‌نشده وجود دارد":"تمام مغایرت‌های بانکی قابل بستن هستند",{count:unresolvedRecs.length,refs:unresolvedRecs.slice(0,20).map(x=>x.id)});
  const openChecks=checks.filter(x=>!["cleared","cancelled","paid","received"].includes(String(x.status)));
  add("close-open-checks","خزانه","چک‌های باز",openChecks.length?"warning":"pass","medium",openChecks.length?openChecks.length+" چک هنوز تعیین‌تکلیف نشده است":"چک باز تعیین‌تکلیف‌نشده وجود ندارد",{count:openChecks.length,refs:openChecks.slice(0,20).map(x=>x.id)});
  const postedLines=lines.filter(x=>String(x.status)==="posted");
  const postedDebit=postedLines.reduce((s,x)=>s+Number(x.debit),0),postedCredit=postedLines.reduce((s,x)=>s+Number(x.credit),0),ledgerDiff=Math.round(postedDebit)-Math.round(postedCredit);
  add("close-ledger-control","حسابداری","کنترل نهایی دفتر",ledgerDiff?"fail":"pass",ledgerDiff?"critical":"low",ledgerDiff?"جمع دفتر "+Math.abs(ledgerDiff).toLocaleString("fa-IR")+" تومان اختلاف دارد":"جمع دفتر کل از نظر بدهکار/بستانکار متوازن است",{value:postedDebit,expected:postedCredit});
  const missingPartyDocs=inventoryDocs.filter(x=>["purchase","sale","خرید","فروش"].some(k=>String(x.documentType).toLowerCase().includes(k))&&!x.partyId);
  add("close-party-documents","تطبیق","اسناد خرید/فروش بدون طرف حساب",missingPartyDocs.length?"warning":"pass","medium",missingPartyDocs.length?missingPartyDocs.length+" سند خرید/فروش بدون طرف حساب ثبت شده است":"اسناد خرید/فروش دارای طرف حساب هستند",{count:missingPartyDocs.length,refs:missingPartyDocs.slice(0,20).map(x=>x.id)});
  const fixedAssets=inventoryDocs.filter(x=>String(x.documentType)==="fixed_asset");const disposedAssetIds=new Set(inventoryDocs.filter(x=>String(x.documentType)==="fixed_asset_disposal").map(x=>String(x.sourceDocumentId)));const activeAssets=fixedAssets.filter(x=>!disposedAssetIds.has(String(x.id)));const fixedDep=inventoryDocs.filter(x=>String(x.documentType)==="fixed_asset_depreciation");const activeAssetCost=activeAssets.reduce((s,x)=>s+Number(x.totalAmount||0),0);const depRecorded=fixedDep.reduce((s,x)=>s+Number(x.totalAmount||0),0);const depreciationMissing=activeAssets.length>0&&fixedDep.length===0;add("close-depreciation","دارایی ثابت","کنترل ثبت استهلاک",depreciationMissing?"warning":"pass",depreciationMissing?"medium":"low",depreciationMissing?"دارایی فعال وجود دارد اما هیچ سند استهلاکی ثبت نشده؛ نیاز به بررسی دارد":activeAssets.length===0?"دارایی فعال برای کنترل استهلاک وجود ندارد":"سند(های) استهلاک ثبت شده‌اند؛ مبلغ و دوره همچنان باید بررسی شوند",{configured:true,assetCount:activeAssets.length,recordedDepreciation:depRecorded,assetCost:activeAssetCost,refs:fixedAssets.filter(x=>!disposedAssetIds.has(String(x.id))).slice(0,20).map(x=>x.id)});
  const payrollEmployees=inventoryDocs.filter(x=>String(x.documentType)==="payroll_employee");const payrollRuns=inventoryDocs.filter(x=>String(x.documentType)==="payroll_run");const payrollMissing=payrollEmployees.length>0&&payrollRuns.length===0;add("close-payroll","حقوق و دستمزد","کنترل ثبت حقوق دوره",payrollMissing?"warning":"pass",payrollMissing?"medium":"low",payrollMissing?"کارمند ثبت شده ولی سابقه‌ای از محاسبه حقوق پیدا نشد؛ دوره حقوق را بررسی کنید":payrollRuns.length>0?"سوابق محاسبه حقوق وجود دارد؛ پرداخت و کسورات قانونی باید جداگانه تطبیق شوند":"کارمند/محاسبه حقوقی در این شرکت ثبت نشده است؛ تأیید کنید این ماژول در دوره لازم نبوده",{configured:payrollRuns.length>0,employeeCount:payrollEmployees.length,payrollRunCount:payrollRuns.length,refs:payrollEmployees.slice(0,20).map(x=>x.id)});
  const latestTax=taxPeriods[0];add("close-tax","مالیات","مالیات و ارزش افزوده",!latestTax?"warning":String(latestTax.status)==="filed"||String(latestTax.status)==="closed"?"pass":"warning",!latestTax?"medium":"low",!latestTax?"برای دوره جاری هنوز دوره مالیاتی محاسبه نشده است":String(latestTax.status)==="filed"||String(latestTax.status)==="closed"?"دوره مالیاتی اخیر محاسبه و اظهار شده است":"دوره مالیاتی اخیر محاسبه شده ولی هنوز اظهار نهایی نشده است",{configured:true,periodId:latestTax?.id,payableTax:latestTax?.payableTax,status:latestTax?.status});
  add("close-fx","ارزی","تسعیر ارز","warning","medium",company.currency==="IRR"?"شرکت روی ارز پایه ریالی است؛ در صورت وجود عملیات ارزی باید تسعیر کنترل شود":"عملیات چندارزی فعال است؛ تسعیر پایان دوره نیازمند کنترل است",{configured:company.currency!=="IRR",currency:company.currency});
  const warnings=checksOut.filter(x=>x.status==="warning").length,blockers=checksOut.filter(x=>x.status==="fail").length,status=blockers===0?"ready":"blocked";
  return new Response(superjson.stringify({company:company.name,fiscalYear:company.fiscalYear,currency:company.currency,status,readyToClose:status==="ready",blockers,warnings,totalChecks:checksOut.length,message:status==="ready"?"دوره از نظر کنترل‌های فعال، آماده بستن است":"بستن دوره تا رفع خطاهای بحرانی مجاز نیست",checks:checksOut}),{headers:{"Content-Type":"application/json"}});
 }catch(e){return new Response(superjson.stringify({error:e instanceof Error?e.message:"خطا"}),{status:e instanceof NotAuthenticatedError?401:400,headers:{"Content-Type":"application/json"}})}
}