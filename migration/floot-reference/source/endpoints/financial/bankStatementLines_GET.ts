import {db} from "../../helpers/db"; import {getServerUserSession} from "../../helpers/getServerUserSession"; import {NotAuthenticatedError} from "../../helpers/getSetServerSession"; import superjson from "superjson"; import {financialDateToIso} from "../../helpers/financialDate";
export async function handle(request:Request){
 try{
  const {user}=await getServerUserSession(request); const u=new URL(request.url);
  const bankAccountId=u.searchParams.get("bankAccountId")||""; const from=u.searchParams.get("fromDate")||""; const to=u.searchParams.get("toDate")||"";
  const company=await db.selectFrom("companies").selectAll().where("ownerUserId","=",String(user.id)).orderBy("id","asc").executeTakeFirst();
  if(!company)throw new Error("شرکت مالی پیدا نشد");
  const bank=await db.selectFrom("bankAccounts").selectAll().where("companyId","=",company.id).where("id","=",bankAccountId).where("isActive","=",true).executeTakeFirst();
  if(!bank)throw new Error("حساب بانکی معتبر نیست");
  let q=db.selectFrom("bankStatementLines").selectAll().where("companyId","=",company.id).where("bankAccountId","=",bank.id);
  if(from){const d=new Date(financialDateToIso(from));q=q.where("statementDate",">=",d as any);}
  if(to){const d=new Date(financialDateToIso(to,true));q=q.where("statementDate","<=",d as any);}
  const lines=await q.orderBy("statementDate","desc").orderBy("id","desc").limit(500).execute();
  const tx=await db.selectFrom("bankTransactions").selectAll().where("companyId","=",company.id).where("bankAccountId","=",bank.id).orderBy("transactionDate","desc").limit(1000).execute();
  const used=new Set(lines.map(x=>x.matchedBankTransactionId).filter(Boolean).map(String));
  const suggestedUsed=new Set<string>();
  const result=lines.map(line=>{
   if(line.matchedBankTransactionId)return {...line,id:String(line.id),matchedBankTransactionId:String(line.matchedBankTransactionId),suggestion:null};
   const amount=Number(line.debitAmount||line.creditAmount); const debit=Number(line.debitAmount)>0;
   const suggestion=tx.filter(t=>!used.has(String(t.id))&&!suggestedUsed.has(String(t.id))).map(t=>{
    const ta=Number(t.amount), type=String(t.transactionType);
    const dirOk=debit?["payment","transfer_out"].includes(type):["receipt","transfer_in"].includes(type);
    if(!dirOk||Math.abs(ta-amount)>0.005)return null;
    const days=Math.abs(new Date(t.transactionDate).getTime()-new Date(line.statementDate).getTime())/86400000;
    if(days>5)return null;
    let score=60+Math.max(0,25-days*5);
    if(line.referenceNo&&t.referenceNo&&String(line.referenceNo).trim()===String(t.referenceNo).trim())score+=15;
    if(line.description&&t.description&&String(line.description).trim()===String(t.description).trim())score+=10;
    return {id:String(t.id),transactionDate:t.transactionDate,amount:ta,description:t.description,referenceNo:t.referenceNo,transactionType:t.transactionType,score:Math.min(100,score)};
   }).filter(Boolean).sort((a:any,b:any)=>b.score-a.score)[0]||null;
   if(suggestion)suggestedUsed.add(String(suggestion.id));
   return {...line,id:String(line.id),matchedBankTransactionId:null,suggestion};
  });
  return new Response(superjson.stringify({bank:{id:String(bank.id),bankName:bank.bankName,accountNumber:bank.accountNumber},lines:result}),{headers:{"Content-Type":"application/json"}});
 }catch(e){return new Response(superjson.stringify({error:e instanceof Error?e.message:"خطای نامشخص"}),{status:e instanceof NotAuthenticatedError?401:400,headers:{"Content-Type":"application/json"}})}
}