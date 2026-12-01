import {db} from "../../helpers/db";
import {getServerUserSession} from "../../helpers/getServerUserSession";
import superjson from "superjson";
import { NotAuthenticatedError } from "../../helpers/getSetServerSession";

export async function handle(request:Request){
 try{
  const {user}=await getServerUserSession(request);
  const company=await db.selectFrom("companies").selectAll().where("ownerUserId","=",String(user.id)).orderBy("id","asc").executeTakeFirst();
  if(!company) throw new Error("شرکت مالی پیدا نشد");
  const [vouchers,lines,accounts,recs,stock,checks,banks,bankTx,statementLines,cashAccounts,cashTx]=await Promise.all([
   db.selectFrom("vouchers").selectAll().where("companyId","=",company.id).execute(),
   db.selectFrom("voucherLines").innerJoin("vouchers","vouchers.id","voucherLines.voucherId").select(["voucherLines.id as lineId","voucherLines.voucherId","voucherLines.debit","voucherLines.credit","voucherLines.accountId","vouchers.status"]).where("vouchers.companyId","=",company.id).execute(),
   db.selectFrom("accounts").selectAll().where("companyId","=",company.id).execute(),
   db.selectFrom("bankReconciliations").selectAll().where("companyId","=",company.id).execute(),
   db.selectFrom("inventoryStock").selectAll().where("companyId","=",company.id).execute(),
   db.selectFrom("treasuryChecks").selectAll().where("companyId","=",company.id).execute(),
   db.selectFrom("bankAccounts").selectAll().where("companyId","=",company.id).where("isActive","=",true).execute(),
   db.selectFrom("bankTransactions").selectAll().where("companyId","=",company.id).execute(),
   db.selectFrom("bankStatementLines").selectAll().where("companyId","=",company.id).execute(),
   db.selectFrom("treasuryCashAccounts").selectAll().where("companyId","=",company.id).where("isActive","=",true).execute(),
   db.selectFrom("treasuryCashTransactions").selectAll().where("companyId","=",company.id).execute()
  ]);
  const controls:any[]=[];
  const add=(id:string,category:string,title:string,status:"pass"|"warning"|"fail",severity:"low"|"medium"|"high"|"critical",message:string,extra:any={})=>controls.push({id,category,title,status,severity,message,...extra});
  const postedVoucherIds=new Set(vouchers.filter(v=>String(v.status)==="posted").map(v=>String(v.id)));
  const byVoucher=new Map<string,{d:number,c:number,lines:number}>();
  const invalidLines=lines.filter(x=>!Number.isFinite(Number(x.debit))||!Number.isFinite(Number(x.credit))||Number(x.debit)<0||Number(x.credit)<0||(Number(x.debit)>0&&Number(x.credit)>0)||(Number(x.debit)===0&&Number(x.credit)===0)||!accounts.some(a=>String(a.id)===String(x.accountId)));
  for(const x of lines){const k=String(x.voucherId);const old=byVoucher.get(k)||{d:0,c:0,lines:0};old.d+=Number(x.debit||0);old.c+=Number(x.credit||0);old.lines++;byVoucher.set(k,old);}
  const unbalanced=[...byVoucher.entries()].filter(([id,x])=>postedVoucherIds.has(id)&&Math.abs(x.d-x.c)>0.005);
  add("vouchers-balance","حسابداری","تراز اسناد نهایی",unbalanced.length?"fail":"pass",unbalanced.length?"critical":"low",unbalanced.length?unbalanced.length+" سند نهایی نامتوازن شناسایی شد":"تمام اسناد نهایی متوازن هستند",{count:unbalanced.length,refs:unbalanced.slice(0,20).map(([id])=>id)});
  const noLines=vouchers.filter(v=>String(v.status)==="posted"&&!byVoucher.has(String(v.id)));
  add("vouchers-no-lines","حسابداری","اسناد بدون ردیف",noLines.length?"fail":"pass",noLines.length?"high":"low",noLines.length?noLines.length+" سند نهایی بدون ردیف حسابداری است":"سند نهایی بدون ردیف وجود ندارد",{count:noLines.length,refs:noLines.slice(0,20).map(v=>String(v.id))});
  add("voucher-lines-valid","کنترل داخلی","اعتبار ردیف‌های سند",invalidLines.length?"fail":"pass",invalidLines.length?"critical":"low",invalidLines.length?invalidLines.length+" ردیف دارای مبلغ نامعتبر یا حساب ناموجود است":"مبالغ و حساب‌های ردیف‌های سند معتبرند",{count:invalidLines.length,refs:invalidLines.slice(0,20).map(x=>String(x.lineId))});
  const unposted=vouchers.filter(x=>String(x.status)!=="posted");
  add("vouchers-status","بستن دوره","اسناد ثبت‌نهایی‌نشده",unposted.length?"warning":"pass","medium",unposted.length?unposted.length+" سند هنوز نهایی نشده است":"همه اسناد نهایی شده‌اند",{count:unposted.length});
  const inactivePostedLines=lines.filter(x=>postedVoucherIds.has(String(x.voucherId))&&accounts.some(a=>String(a.id)===String(x.accountId)&&!a.isActive));
  add("inactive-account-postings","کنترل داخلی","ثبت روی حساب غیرفعال",inactivePostedLines.length?"fail":"pass",inactivePostedLines.length?"high":"low",inactivePostedLines.length?inactivePostedLines.length+" ردیف نهایی روی حساب غیرفعال ثبت شده":"ثبت نهایی روی حساب غیرفعال مشاهده نشد",{count:inactivePostedLines.length});
  const negative=stock.filter(x=>Number(x.quantity)<0);
  add("inventory-negative","انبار","موجودی منفی",negative.length?"fail":"pass",negative.length?"high":"low",negative.length?negative.length+" موجودی منفی وجود دارد":"موجودی منفی شناسایی نشد",{count:negative.length});
  const inventoryAccounts=accounts.filter(a=>String(a.code).startsWith("1104"));
  const inventoryLedger=inventoryAccounts.reduce((s,a)=>s+lines.filter(x=>String(x.accountId)===String(a.id)&&String(x.status)==="posted").reduce((n,x)=>n+Number(x.debit)-Number(x.credit),0),0);
  const stockValue=stock.reduce((s,x)=>s+Number(x.quantity)*Number(x.averageCost),0);
  const invDiff=stockValue-inventoryLedger;
  add("inventory-ledger","مغایرت","انبار ↔ حسابداری",Math.abs(invDiff)>0.005?"fail":"pass",Math.abs(invDiff)>0.005?"high":"low",Math.abs(invDiff)>0.005?"اختلاف ارزش موجودی "+Math.abs(invDiff).toLocaleString("fa-IR")+" تومان است":"ارزش موجودی با حسابداری منطبق است",{value:stockValue,expected:inventoryLedger,difference:invDiff});
  const unreconciled=recs.filter(x=>Math.abs(Number(x.difference))>0.005||!["completed","closed","reconciled"].includes(String(x.status).toLowerCase()));
  add("bank-reconciliation","خزانه","وضعیت مغایرت‌های بانکی",unreconciled.length?"warning":"pass",unreconciled.length?"high":"low",unreconciled.length?unreconciled.length+" مغایرت یا تطبیق بانکی باز/حل‌نشده وجود دارد":"مغایرت بانکی باز ثبت‌شده وجود ندارد",{count:unreconciled.length});
  const bankMovementDiffs:any[]=[];
  for(const bank of banks){
   const ledger=lines.filter(x=>String(x.accountId)===String(bank.accountId)&&String(x.status)==="posted").reduce((s,x)=>s+Number(x.debit)-Number(x.credit),0);
   const subledger=bankTx.filter(t=>String(t.bankAccountId)===String(bank.id)).reduce((s,t)=>s+([ "receipt","transfer_in" ].includes(String(t.transactionType))?1:-1)*Number(t.amount),0);
   if(Math.abs(ledger-subledger)>0.005)bankMovementDiffs.push({bankAccountId:String(bank.id),bankName:bank.bankName,ledgerMovement:ledger,bankMovement:subledger,difference:ledger-subledger});
  }
  add("bank-subledger-ledger","مغایرت","گردش بانک ↔ دفتر کل",bankMovementDiffs.length?"fail":banks.length?"pass":"warning",bankMovementDiffs.length?"critical":banks.length?"low":"medium",bankMovementDiffs.length?bankMovementDiffs.length+" حساب بانکی دارای اختلاف گردش دفتر کل و زیرسیستم بانک است":banks.length?"گردش زیرسیستم بانک با گردش حساب‌های دفتر کل منطبق است":"برای کنترل تطبیقی، هنوز حساب بانکی فعالی تعریف نشده است",{count:bankMovementDiffs.length,details:bankMovementDiffs.slice(0,20)});
  const cashMovementDiffs:any[]=[];
  for(const cash of cashAccounts){
   const ledger=lines.filter(x=>String(x.accountId)===String(cash.accountId)&&String(x.status)==="posted").reduce((s,x)=>s+Number(x.debit)-Number(x.credit),0);
   const subledger=cashTx.filter(t=>String(t.cashAccountId)===String(cash.id)).reduce((s,t)=>s+(String(t.transactionType)==="receipt"?1:-1)*Number(t.amount),0);
   if(Math.abs(ledger-subledger)>0.005)cashMovementDiffs.push({cashAccountId:String(cash.id),cashName:cash.name,ledgerMovement:ledger,cashMovement:subledger,difference:ledger-subledger});
  }
  add("cash-subledger-ledger","مغایرت","گردش صندوق ↔ دفتر کل",cashMovementDiffs.length?"fail":cashAccounts.length?"pass":"warning",cashMovementDiffs.length?"critical":cashAccounts.length?"low":"medium",cashMovementDiffs.length?cashMovementDiffs.length+" صندوق دارای اختلاف گردش دفتر کل و زیرسیستم صندوق است":cashAccounts.length?"گردش زیرسیستم صندوق با گردش حساب‌های دفتر کل منطبق است":"برای کنترل تطبیقی، هنوز صندوق فعالی تعریف نشده است",{count:cashMovementDiffs.length,details:cashMovementDiffs.slice(0,20)});
  const unmatchedStatements=statementLines.filter(x=>!["matched","ignored"].includes(String(x.matchStatus)));
  add("bank-statement-matching","خزانه","ردیف‌های صورت‌حساب تطبیق‌نشده",unmatchedStatements.length?"warning":statementLines.length?"pass":"warning","medium",unmatchedStatements.length?unmatchedStatements.length+" ردیف صورت‌حساب هنوز تطبیق یا نادیده گرفته نشده":statementLines.length?"همه ردیف‌های صورت‌حساب تعیین‌تکلیف شده‌اند":"هنوز ردیف صورت‌حساب بانکی برای آزمون تطبیق وارد نشده است",{count:unmatchedStatements.length});
  const openChecks=checks.filter(x=>!["cleared","cancelled","paid","received"].includes(String(x.status)));
  add("checks-open","خزانه","چک‌های باز",openChecks.length?"warning":"pass","medium",openChecks.length?openChecks.length+" چک هنوز تعیین‌تکلیف نشده است":"چک باز تعیین‌تکلیف‌نشده وجود ندارد",{count:openChecks.length});
  const duplicateDescriptions=new Map<string,number>();for(const v of vouchers){const k=String(v.description||"").trim();if(k)duplicateDescriptions.set(k,(duplicateDescriptions.get(k)||0)+1);}
  const duplicates=[...duplicateDescriptions.values()].filter(n=>n>1).length;
  add("duplicate-vouchers","کنترل داخلی","احتمال سند تکراری بر اساس شرح",duplicates?"warning":"pass","low",duplicates?duplicates+" شرح تکراری نیازمند بازبینی دارد":"شرح تکراری شناسایی نشد",{count:duplicates});
  const failed=controls.filter(x=>x.status==="fail").length,warnings=controls.filter(x=>x.status==="warning").length;
  const score=Math.max(0,Math.round(100-failed*20-warnings*7));
  return new Response(superjson.stringify({company:company.name,score,status:failed?"critical":warnings?"warning":"healthy",controls,summary:{total:controls.length,passed:controls.filter(x=>x.status==="pass").length,warnings,failed}}),{headers:{"Content-Type":"application/json"}});
 }catch(e){return new Response(superjson.stringify({error:e instanceof Error?e.message:"خطا"}),{status:e instanceof NotAuthenticatedError?401:400,headers:{"Content-Type":"application/json"}})}
}