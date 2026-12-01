import superjson from "superjson";

export const getBankStatementLines=async(bankAccountId:string,fromDate?:string,toDate?:string,init?:RequestInit)=>{
 const q=new URLSearchParams({bankAccountId});
 if(fromDate)q.set("fromDate",fromDate); if(toDate)q.set("toDate",toDate);
 const r=await fetch("/_api/financial/bankStatementLines?"+q.toString(),{...init,headers:{"Content-Type":"application/json",...(init?.headers??{})}});
 const raw=await r.text(); let parsed:any; try{parsed=superjson.parse<any>(raw)}catch{throw new Error("پاسخ نامعتبر")};
 if(!r.ok)throw new Error(parsed?.error||"دریافت گردش صورت‌حساب ناموفق بود"); return parsed;
};