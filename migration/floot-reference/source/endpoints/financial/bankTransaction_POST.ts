import {db} from "../../helpers/db";
import {getServerUserSession} from "../../helpers/getServerUserSession";
import {NotAuthenticatedError} from "../../helpers/getSetServerSession";
import {schema} from "./bankTransaction_POST.schema";
import superjson from "superjson";
import {financialDateToIso} from "../../helpers/financialDate";
function dateToIso(value:string){
 const raw=value.trim().replace(/[۰-۹]/g,d=>String("۰۱۲۳۴۵۶۷۸۹".indexOf(d)));
 const iso=raw.match(/^(\d{4})-(\d{2})-(\d{2})$/);
 if(iso){const d=new Date(Date.UTC(+iso[1],+iso[2]-1,+iso[3]));if(d.getUTCFullYear()===+iso[1]&&d.getUTCMonth()===+iso[2]-1&&d.getUTCDate()===+iso[3])return raw+"T00:00:00Z";}
 const p=raw.split(/[\/-]/).map(Number);
 if(p.length===3&&p.every(Number.isInteger)&&p[0]>=1300&&p[0]<=1600&&p[1]>=1&&p[1]<=12&&p[2]>=1&&p[2]<=31){
  let jy=p[0]-979,jm=p[1]-1,jd=p[2]-1,jdn=365*jy+Math.floor(jy/33)*8+Math.floor((jy%33+3)/4);
  for(let i=0;i<jm;i++)jdn+=i<6?31:30;jdn+=jd;let g=jdn+79,gy=1600+400*Math.floor(g/146097);g%=146097;
  if(g>=36525){g--;gy+=100*Math.floor(g/36524);g%=36524;if(g>=365)g++}gy+=4*Math.floor(g/1461);g%=1461;
  if(g>=366){g--;gy+=Math.floor(g/365);g%=365}const md=[31,28,31,30,31,30,31,31,30,31,30,31];let gm=0;while(g>=md[gm])g-=md[gm++];
  return String(gy)+"-"+String(gm+1).padStart(2,"0")+"-"+String(g+1).padStart(2,"0")+"T00:00:00Z";
 }
 throw new Error("تاریخ گردش بانکی نامعتبر است؛ نمونه: 1405/07/09");
}
export async function handle(request:Request){
 try{
  const {user}=await getServerUserSession(request);const input=schema.parse(superjson.parse(await request.text()));
  const company=await db.selectFrom("companies").selectAll().where("ownerUserId","=",String(user.id)).orderBy("id","asc").executeTakeFirst();if(!company)throw new Error("شرکت مالی برای کاربر پیدا نشد");
  const bank=await db.selectFrom("bankAccounts").innerJoin("accounts as ba","ba.id","bankAccounts.accountId").select(["bankAccounts.id","bankAccounts.accountId","ba.accountType as bankType"]).where("bankAccounts.companyId","=",company.id).where("bankAccounts.id","=",input.bankAccountId).where("bankAccounts.isActive","=",true).executeTakeFirst();
  if(!bank)throw new Error("حساب بانکی معتبر نیست");if(String(bank.bankType)!=="asset")throw new Error("حساب بانکی باید به یک سرفصل دارایی متصل باشد");
  const contra=input.transactionType==="transfer"?await db.selectFrom("bankAccounts").innerJoin("accounts as ca","ca.id","bankAccounts.accountId").select(["bankAccounts.id","bankAccounts.accountId","ca.accountType as bankType"]).where("bankAccounts.companyId","=",company.id).where("bankAccounts.id","=",input.contraBankAccountId||"").where("bankAccounts.isActive","=",true).executeTakeFirst():null;
  if(input.transactionType==="transfer"&&(!contra||(String(contra.id)===String(bank.id)||String(contra.accountId)===String(bank.accountId))||String(contra.bankType)!=="asset"))throw new Error("بانک مقصد معتبر نیست یا به حساب دارایی متصل نشده است");
  const counter=input.transactionType!=="transfer"?await db.selectFrom("accounts").select(["id","accountLevel"]).where("companyId","=",company.id).where("id","=",input.counterAccountId||"").where("isActive","=",true).executeTakeFirst():null;
  if(input.transactionType!=="transfer"&&(!counter||Number(counter.accountLevel)<2||String(counter.id)===String(bank.accountId)))throw new Error("حساب طرف مقابل باید تفصیلی و قابل ثبت باشد");
  const lines:Array<{accountId:string;debit:number;credit:number;description:string|null}>=input.transactionType==="transfer"
   ?[{accountId:String(bank.accountId),debit:0,credit:input.amount,description:input.description},{accountId:String(contra!.accountId),debit:input.amount,credit:0,description:input.description}]
   :input.transactionType==="receipt"
   ?[{accountId:String(bank.accountId),debit:input.amount,credit:0,description:input.description},{accountId:String(counter!.id),debit:0,credit:input.amount,description:input.description}]
   :[{accountId:String(counter!.id),debit:input.amount,credit:0,description:input.description},{accountId:String(bank.accountId),debit:0,credit:input.amount,description:input.description}];
  const result=await db.transaction().execute(async trx=>{
   const last=await trx.selectFrom("vouchers").select("voucherNo").where("companyId","=",company.id).orderBy("id","desc").executeTakeFirst();
   const n=last?Number(String(last.voucherNo).split("-").pop()||0)+1:1;const voucherNo=String(company.fiscalYear)+"-"+String(n).padStart(5,"0");const vd=financialDateToIso(input.transactionDate);
   const voucher=await trx.insertInto("vouchers").values({companyId:company.id,createdBy:String(user.id),voucherNo,voucherDate:vd,description:input.description,status:"posted"}).returningAll().executeTakeFirstOrThrow();
   await trx.insertInto("voucherLines").values(lines.map(line=>({...line,voucherId:voucher.id})) as any).execute();
   const bt=await trx.insertInto("bankTransactions").values({companyId:company.id,bankAccountId:bank.id,transactionType:input.transactionType==="transfer"?"transfer_out":input.transactionType==="receipt"?"receipt":"payment",transactionDate:vd,amount:input.amount,description:input.description,referenceNo:input.referenceNo?.trim()||null,contraBankAccountId:input.transactionType==="transfer"?contra!.id:null,voucherId:voucher.id}).returningAll().executeTakeFirstOrThrow();
   if(input.transactionType==="transfer")await trx.insertInto("bankTransactions").values({companyId:company.id,bankAccountId:contra!.id,transactionType:"transfer_in",transactionDate:vd,amount:input.amount,description:input.description,referenceNo:input.referenceNo?.trim()||null,contraBankAccountId:bank.id,voucherId:voucher.id}).execute();
   return{id:String(bt.id),voucherId:String(voucher.id),voucherNo};
  });
  return new Response(superjson.stringify(result),{headers:{"Content-Type":"application/json"}});
 }catch(e){return new Response(superjson.stringify({error:e instanceof Error?e.message:"خطای نامشخص"}),{status:e instanceof NotAuthenticatedError?401:400,headers:{"Content-Type":"application/json"}});}
}