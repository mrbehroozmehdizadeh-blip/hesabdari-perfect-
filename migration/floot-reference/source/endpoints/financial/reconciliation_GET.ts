import {db} from "../../helpers/db";
import {getServerUserSession} from "../../helpers/getServerUserSession";
import superjson from "superjson";
import { NotAuthenticatedError } from "../../helpers/getSetServerSession";

export async function handle(request:Request){
 try{
  const {user}=await getServerUserSession(request);
  const company=await db.selectFrom("companies").selectAll().where("ownerUserId","=",String(user.id)).orderBy("id","asc").executeTakeFirst();
  if(!company) throw new Error("شرکت مالی پیدا نشد");
  const [accounts,lines,recs,stock,docs,parties,checks,taxTx]=await Promise.all([
   db.selectFrom("accounts").selectAll().where("companyId","=",company.id).execute(),
   db.selectFrom("voucherLines").innerJoin("vouchers","vouchers.id","voucherLines.voucherId").select(["voucherLines.accountId","voucherLines.debit","voucherLines.credit","vouchers.status"]).where("vouchers.companyId","=",company.id).execute(),
   db.selectFrom("bankReconciliations").selectAll().where("companyId","=",company.id).execute(),
   db.selectFrom("inventoryStock").selectAll().where("companyId","=",company.id).execute(),
   db.selectFrom("inventoryDocuments").selectAll().where("companyId","=",company.id).execute(),
   db.selectFrom("parties").selectAll().where("companyId","=",company.id).where("isActive","=",true).execute(),
   db.selectFrom("treasuryChecks").selectAll().where("companyId","=",company.id).execute(),
   db.selectFrom("taxTransactions").selectAll().where("companyId","=",company.id).where("status","!=","cancelled").execute()
  ]);
  type S="pass"|"warning"|"fail"; type Sev="low"|"medium"|"high"|"critical";
  const items:any[]=[];
  const add=(id:string,category:string,title:string,status:S,severity:Sev,message:string,current=0,expected=0,refs:any[]=[],configured=true)=>{
   const difference=Math.round(current-expected);
   items.push({id,category,title,status,severity,message,current,expected,difference,refs:refs.slice(0,20),configured});
  };
  const bal=(accountId:any)=>lines.filter(x=>String(x.accountId)===String(accountId)&&String(x.status)==="posted").reduce((s,x)=>s+Number(x.debit)-Number(x.credit),0);
  const invValue=stock.reduce((s,x)=>s+Number(x.quantity)*Number(x.averageCost),0);
  const invAccounts=accounts.filter(a=>String(a.code).startsWith("1104"));
  const invLedger=invAccounts.reduce((s,a)=>s+bal(a.id),0);
  const invDiff=Math.round(invValue-invLedger);
  const bankDiffs=recs.filter(x=>Math.abs(Number(x.difference))>=0.005||String(x.status)!=="reconciled");
  add("bank","بانک","بانک ↔ دفتر کل",recs.length===0?"warning":bankDiffs.length?"fail":"pass",bankDiffs.length?"high":"low",recs.length===0?"هنوز صورت‌حساب/مغایرت‌گیری بانکی ثبت نشده؛ وضعیت قابل تأیید نیست":bankDiffs.length?"مغایرت بانکی باز وجود دارد":"مغایرت ثبت‌شده در صورت‌حساب‌های تطبیق‌شده مشاهده نشد",recs.reduce((s,x)=>s+Number(x.bookBalance),0),recs.reduce((s,x)=>s+Number(x.statementBalance),0),bankDiffs.map(x=>x.id),recs.length>0);
  const inventoryConfigured=stock.length>0||invAccounts.some(a=>Math.abs(bal(a.id))>0);
  add("inventory","انبار","انبار ↔ حسابداری",!inventoryConfigured?"warning":invDiff?"fail":"pass",invDiff?"high":"low",!inventoryConfigured?"داده موجودی یا مانده حساب موجودی ثبت نشده؛ انطباق قابل تأیید نیست":invDiff?"ارزش موجودی با حساب‌های انبار اختلاف دارد":"ارزش موجودی با حسابداری منطبق است",invValue,invLedger,[],inventoryConfigured);
  const sales=docs.filter(x=>["sale","فروش"].includes(String(x.documentType).toLowerCase()));
  const purchases=docs.filter(x=>["purchase","خرید"].includes(String(x.documentType).toLowerCase()));
  const receivableIds=parties.map(x=>x.receivableAccountId).filter(Boolean);
  const payableIds=parties.map(x=>x.payableAccountId).filter(Boolean);
  const salesTotal=sales.reduce((s,x)=>s+Number(x.totalAmount),0);
  const purchaseTotal=purchases.reduce((s,x)=>s+Number(x.totalAmount),0);
  const receivableLedger=receivableIds.reduce((s,id)=>s+bal(id),0);
  const payableLedger=payableIds.reduce((s,id)=>s-bal(id),0);
  add("sales-receivables","فروش/دریافتنی","فروش ↔ مطالبات","warning","medium",sales.length?"کنترل فاکتوربه‌فاکتور هنوز پیاده‌سازی نشده؛ جمع فروش به‌تنهایی با مانده مطالبات (پس از دریافت‌ها و مالیات) قابل مقایسه نیست":"سند فروش ثبت‌شده‌ای برای آزمون این کنترل وجود ندارد",salesTotal,receivableLedger,sales.filter(x=>!x.partyId).map(x=>x.id),false);
  add("purchases-payables","خرید/پرداختنی","خرید ↔ بدهی تأمین‌کنندگان","warning","medium",purchases.length?"کنترل فاکتوربه‌فاکتور هنوز پیاده‌سازی نشده؛ جمع خرید به‌تنهایی با مانده بدهی (پس از پرداخت‌ها و مالیات) قابل مقایسه نیست":"سند خرید ثبت‌شده‌ای برای آزمون این کنترل وجود ندارد",purchaseTotal,payableLedger,purchases.filter(x=>!x.partyId).map(x=>x.id),false);
  const openChecks=checks.filter(x=>!["cleared","cancelled","paid","received"].includes(String(x.status)));
  add("checks","خزانه","چک‌ها ↔ عملیات مالی",checks.length===0?"warning":openChecks.length?"warning":"pass","medium",checks.length===0?"چکی برای آزمون چرخه عمر ثبت نشده است":openChecks.length?openChecks.length+" چک باز نیازمند تعیین تکلیف است":"چک باز با وضعیت نیازمند تعیین تکلیف شناسایی نشد",openChecks.length,0,openChecks.map(x=>x.id),checks.length>0);
  add("payroll","حقوق","حقوق ↔ حسابداری","warning","medium","ماژول حقوق و دستمزد هنوز به موتور مغایرت‌گیری متصل نشده است",0,0,[],false);
  const inputTax=taxTx.filter(x=>["purchase","import","sale_return"].includes(x.transactionType)).reduce((s,x)=>s+Number(x.taxAmount),0),outputTax=taxTx.filter(x=>["sale","export","purchase_return"].includes(x.transactionType)).reduce((s,x)=>s+Number(x.taxAmount),0);const inputVatAccount=accounts.find(a=>String(a.code)==="110501"),outputVatAccount=accounts.find(a=>String(a.code)==="210201");const inputVatLedger=inputVatAccount?bal(inputVatAccount.id):0,outputVatLedger=outputVatAccount?Math.abs(bal(outputVatAccount.id)):0;const taxConfigured=taxTx.length>0||Math.abs(inputVatLedger)+Math.abs(outputVatLedger)>0;const taxDiff=Math.abs(Math.round(inputTax-inputVatLedger))+Math.abs(Math.round(outputTax-outputVatLedger));add("tax","مالیات","مالیات ↔ دفاتر",!taxConfigured?"warning":taxDiff?"warning":"pass",taxDiff?"medium":"low",!taxConfigured?"داده مالیاتی یا مانده ارزش افزوده ثبت نشده؛ انطباق قابل تأیید نیست":taxDiff?"ثبت مالیاتی و مانده حساب‌های ارزش افزوده نیازمند تطبیق تفصیلی است":"کنترل اولیه مالیات و مانده ارزش افزوده اختلاف عددی نشان نداد",inputTax+outputTax,inputVatLedger+outputVatLedger,[],taxConfigured);
  add("fx","ارزی","ارز ↔ اسناد","warning","medium",company.currency==="IRR"?"ارز پایه ریالی است؛ در صورت وجود عملیات ارزی باید اسناد ارزی کنترل شوند":"تسعیر پایان دوره باید کنترل شود",0,0,[],false);
  add("intercompany","گروه","بین‌شرکتی ↔ تلفیق","warning","medium","ماژول تلفیق و عملیات بین‌شرکتی هنوز داده عملیاتی ندارد",0,0,[],false);
  const fail=items.filter(x=>x.status==="fail").length,warn=items.filter(x=>x.status==="warning").length;
  const score=Math.max(0,Math.round(100-fail*20-warn*7));
  return new Response(superjson.stringify({company:company.name,score,status:fail?"critical":warn?"warning":"healthy",summary:{total:items.length,pass:items.filter(x=>x.status==="pass").length,warning:warn,fail},items}),{headers:{"Content-Type":"application/json"}});
 }catch(e){return new Response(superjson.stringify({error:e instanceof Error?e.message:"خطا"}),{status:e instanceof NotAuthenticatedError?401:400,headers:{"Content-Type":"application/json"}})}
}