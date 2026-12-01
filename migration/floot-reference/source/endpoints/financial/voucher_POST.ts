import { db } from "../../helpers/db"; import { getServerUserSession } from "../../helpers/getServerUserSession"; import { schema } from "./voucher_POST.schema"; import superjson from "superjson"; import {financialDateToIso} from "../../helpers/financialDate";

function normalizeVoucherDate(value: string): string {
  const raw = value.trim().replace(/[۰-۹]/g, d => String("۰۱۲۳۴۵۶۷۸۹".indexOf(d)));
  const iso = raw.match(/^(\d{4})-(\d{2})-(\d{2})$/);
  if (iso) {
    const d = new Date(Date.UTC(Number(iso[1]), Number(iso[2]) - 1, Number(iso[3])));
    if (d.getUTCFullYear() === Number(iso[1]) && d.getUTCMonth() === Number(iso[2]) - 1 && d.getUTCDate() === Number(iso[3])) return raw;
  }
  const parts = raw.split(/[\/-]/).map(Number);
  if (parts.length === 3 && parts.every(Number.isInteger)) {
    const [y, m, d] = parts;
    if (y >= 1300 && y <= 1600 && m >= 1 && m <= 12 && d >= 1 && d <= 31) {
      const jy = y - 979, jm = m - 1, jd = d - 1;
      let jDayNo = 365 * jy + Math.floor(jy / 33) * 8 + Math.floor((jy % 33 + 3) / 4);
      for (let i = 0; i < jm; i++) jDayNo += i < 6 ? 31 : 30;
      jDayNo += jd;
      let gDayNo = jDayNo + 79;
      let gy = 1600 + 400 * Math.floor(gDayNo / 146097);
      gDayNo %= 146097;
      let leap = true;
      if (gDayNo >= 36525) { gDayNo--; gy += 100 * Math.floor(gDayNo / 36524); gDayNo %= 36524; if (gDayNo >= 365) gDayNo++; else leap = false; }
      gy += 4 * Math.floor(gDayNo / 1461);
      gDayNo %= 1461;
      if (gDayNo >= 366) { leap = false; gDayNo--; gy += Math.floor(gDayNo / 365); gDayNo %= 365; }
      const mdays = [31, leap ? 29 : 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31];
      let gm = 0;
      while (gm < 12 && gDayNo >= mdays[gm]) gDayNo -= mdays[gm++];
      return `${gy}-${String(gm + 1).padStart(2, "0")}-${String(gDayNo + 1).padStart(2, "0")}`;
    }
  }
  throw new Error("تاریخ سند نامعتبر است؛ تاریخ میلادی 2026-09-29 یا شمسی 1405/07/07 وارد کنید");
}

export async function handle(request:Request){try{const {user}=await getServerUserSession(request);const input=schema.parse(superjson.parse(await request.text()));const voucherDate=financialDateToIso(input.voucherDate).slice(0,10);const company=await db.selectFrom("companies").selectAll().where("ownerUserId","=",String(user.id)).orderBy("id","asc").executeTakeFirst();if(!company)return new Response(superjson.stringify({error:"شرکت مالی برای کاربر پیدا نشد"}),{status:400});const accountIds=input.lines.map(l=>l.accountId);const accountRows=await db.selectFrom("accounts").select(["id","accountType","accountLevel"]).where("companyId","=",company.id).where("isActive","=",true).where("id","in",accountIds).execute();const accountMap=new Map(accountRows.map(a=>[String(a.id),{type:String(a.accountType),level:Number(a.accountLevel)}]));const invalidAccount=input.lines.find(l=>{const account=accountMap.get(String(l.accountId));return !account||account.level<2;});if(invalidAccount)return new Response(superjson.stringify({error:"حساب انتخاب‌شده فعال، متعلق به شرکت و قابل ثبت نیست."}),{status:400});const invalidLine=input.lines.find(l=>(l.debit>0&&l.credit>0)||(l.debit===0&&l.credit===0));if(invalidLine)return new Response(superjson.stringify({error:"هر ردیف سند باید فقط بدهکار یا فقط بستانکار باشد و مبلغ آن بزرگ‌تر از صفر باشد"}),{status:400});const debit=input.lines.reduce((s,l)=>s+l.debit,0),credit=input.lines.reduce((s,l)=>s+l.credit,0);if(Math.abs(debit-credit)>0.005||debit<=0)return new Response(superjson.stringify({error:"سند باید دارای جمع بدهکار و بستانکار برابر و بزرگ‌تر از صفر باشد"}),{status:400});const valid=await db.selectFrom("accounts").select("id").where("companyId","=",company.id).where("isActive","=",true).where("id","in",accountIds).execute();if(valid.length!==new Set(accountIds).size)return new Response(superjson.stringify({error:"یکی از سرفصل‌های انتخاب‌شده معتبر نیست"}),{status:400});const result=await db.transaction().execute(async trx=>{const last=await trx.selectFrom("vouchers").select("voucherNo").where("companyId","=",company.id).orderBy("id","desc").executeTakeFirst();const n=last?Number(String(last.voucherNo).split("-").pop()||0)+1:1;const voucherNo=`${company.fiscalYear}-${String(n).padStart(5,"0")}`;const voucher=await trx.insertInto("vouchers").values({companyId:company.id,createdBy:String(user.id),voucherNo,voucherDate,description:input.description,status:"posted"}).returningAll().executeTakeFirstOrThrow();await trx.insertInto("voucherLines").values(input.lines.map(l=>({voucherId:voucher.id,accountId:l.accountId,debit:l.debit,credit:l.credit,description:l.description??null}))).execute();return {id:String(voucher.id),voucherNo};});return new Response(superjson.stringify(result),{headers:{"Content-Type":"application/json"}});}catch(error){const message=error instanceof Error?error.message:"خطای نامشخص در ثبت سند";return new Response(superjson.stringify({error:message}),{status:400,headers:{"Content-Type":"application/json"}});}}