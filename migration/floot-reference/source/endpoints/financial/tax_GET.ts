import {db} from "../../helpers/db";import {getServerUserSession} from "../../helpers/getServerUserSession";import superjson from "superjson";
export async function handle(request:Request){try{const{user}=await getServerUserSession(request);const company=await db.selectFrom("companies").selectAll().where("ownerUserId","=",String(user.id)).orderBy("id","asc").executeTakeFirst();if(!company)throw new Error("شرکت مالی پیدا نشد");
const [rates,tx,periods,payments,accounts]=await Promise.all([
db.selectFrom("taxRates").selectAll().where("companyId","=",company.id).where("isActive","=",true).orderBy("id","desc").execute(),
db.selectFrom("taxTransactions").selectAll().where("companyId","=",company.id).where("status","!=","cancelled").orderBy("transactionDate","desc").limit(300).execute(),
db.selectFrom("taxPeriods").selectAll().where("companyId","=",company.id).orderBy("periodYear","desc").orderBy("periodMonth","desc").limit(24).execute(),
db.selectFrom("taxPayments").selectAll().where("companyId","=",company.id).orderBy("paymentDate","desc").limit(100).execute(),
db.selectFrom("accounts").select(["id","code","name","accountType"]).where("companyId","=",company.id).where("isActive","=",true).orderBy("code").execute()
]);return new Response(superjson.stringify({company,rates,transactions:tx,periods,payments,accounts}),{headers:{"Content-Type":"application/json"}})}catch(e){return new Response(superjson.stringify({error:e instanceof Error?e.message:"خطا"}),{status:400,headers:{"Content-Type":"application/json"}})}}