import {db} from "../../helpers/db";
import {getServerUserSession} from "../../helpers/getServerUserSession";
import {NotAuthenticatedError} from "../../helpers/getSetServerSession";
import superjson from "superjson";

export async function handle(request:Request){
 try{
  const {user}=await getServerUserSession(request);
  const company=await db.selectFrom("companies").selectAll().where("ownerUserId","=",String(user.id)).orderBy("id","asc").executeTakeFirst();
  if(!company)throw new Error("شرکت مالی پیدا نشد");
  const accounts=await db.selectFrom("treasuryCashAccounts as c").innerJoin("accounts as a","a.id","c.accountId")
   .select(["c.id","c.name","c.custodianName","c.openingBalance","a.id as accountId","a.code","a.name as accountName"])
   .where("c.companyId","=",company.id).where("c.isActive","=",true).orderBy("c.id","asc").execute();
  // Use every transaction for balances; the recent-activity limit must not truncate balances.
  const [allTx,recentTx]=await Promise.all([
   db.selectFrom("treasuryCashTransactions").select(["cashAccountId","transactionType","amount"]).where("companyId","=",company.id).execute(),
   db.selectFrom("treasuryCashTransactions as t").innerJoin("treasuryCashAccounts as c","c.id","t.cashAccountId")
    .select(["t.id","t.cashAccountId","t.transactionType","t.transactionDate","t.amount","t.description","t.referenceNo","c.name"])
    .where("t.companyId","=",company.id).orderBy("t.transactionDate","desc").orderBy("t.id","desc").limit(300).execute()
  ]);
  const postedLines=await db.selectFrom("voucherLines as l").innerJoin("vouchers as v","v.id","l.voucherId").select(["l.accountId","l.debit","l.credit"]).where("v.companyId","=",company.id).where("v.status","=","posted").execute();
  const sums=new Map<string,number>();
  for(const l of postedLines){const id=String(l.accountId);sums.set(id,(sums.get(id)||0)+Number(l.debit)-Number(l.credit));}
  return new Response(superjson.stringify({
   accounts:accounts.map(a=>({...a,id:String(a.id),accountId:String(a.accountId),openingBalance:Number(a.openingBalance),currentBalance:Number(a.openingBalance)+(sums.get(String(a.accountId))||0)})),
   transactions:recentTx.map(t=>({...t,id:String(t.id),cashAccountId:String(t.cashAccountId),amount:Number(t.amount)}))
  }),{headers:{"Content-Type":"application/json"}});
 }catch(e){return new Response(superjson.stringify({error:e instanceof Error?e.message:"خطای نامشخص"}),{status:e instanceof NotAuthenticatedError?401:400,headers:{"Content-Type":"application/json"}});}
}