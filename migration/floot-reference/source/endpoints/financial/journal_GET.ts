import {db} from "../../helpers/db";
import {getServerUserSession} from "../../helpers/getServerUserSession";
import {NotAuthenticatedError} from "../../helpers/getSetServerSession";
import superjson from "superjson";

export async function handle(request:Request){
 try{
  const {user}=await getServerUserSession(request);
  const company=await db.selectFrom("companies").select("id").where("ownerUserId","=",String(user.id)).orderBy("id","asc").executeTakeFirst();
  if(!company)return new Response(superjson.stringify({vouchers:[]}),{headers:{"Content-Type":"application/json"}});
  const vouchers=await db.selectFrom("vouchers").select(["id","voucherNo","voucherDate","description","status"]).where("companyId","=",company.id).orderBy("voucherDate","desc").orderBy("id","desc").execute();
  const lines=await db.selectFrom("voucherLines").innerJoin("vouchers","vouchers.id","voucherLines.voucherId").select(["voucherLines.voucherId","voucherLines.debit","voucherLines.credit"]).where("vouchers.companyId","=",company.id).execute();
  const sums=new Map<string,{debit:number;credit:number}>();
  for(const line of lines){const id=String(line.voucherId);const sum=sums.get(id)??{debit:0,credit:0};sum.debit+=Number(line.debit||0);sum.credit+=Number(line.credit||0);sums.set(id,sum)}
  const result=vouchers.map(v=>({id:String(v.id),no:v.voucherNo,date:new Date(v.voucherDate).toLocaleDateString("fa-IR"),desc:v.description,status:v.status,debit:(sums.get(String(v.id))?.debit??0).toLocaleString("fa-IR"),credit:(sums.get(String(v.id))?.credit??0).toLocaleString("fa-IR")}));
  return new Response(superjson.stringify({vouchers:result}),{headers:{"Content-Type":"application/json"}});
 }catch(error){return new Response(superjson.stringify({error:error instanceof Error?error.message:"خطای دفتر روزنامه"}),{status:error instanceof NotAuthenticatedError?401:500,headers:{"Content-Type":"application/json"}})}
}
   19