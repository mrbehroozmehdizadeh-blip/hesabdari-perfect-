import {sql} from "../../helpers/agentSql";
import {getServerUserSession} from "../../helpers/getServerUserSession";
import superjson from "superjson";
import { NotAuthenticatedError } from "../../helpers/getSetServerSession";
export async function handle(request:Request){
  try{
    await getServerUserSession(request);
    let c=await sql`SELECT id,title,status,error_message FROM agent_conversations WHERE is_main_thread=true ORDER BY id LIMIT 1`;
    if(!c[0]) c=await sql`INSERT INTO agent_conversations(title,is_main_thread,status) VALUES ('Harvey مالی',true,'idle') RETURNING id,title,status,error_message`;
    const id=Number(c[0].id);
    const messages=await sql`SELECT id,role,text,created_at,metadata FROM agent_messages WHERE conversation_id=${id} AND role IN ('user','model') ORDER BY id ASC LIMIT 200`;
    return new Response(superjson.stringify({conversationId:id,title:c[0].title??"Harvey مالی",status:c[0].status,errorMessage:c[0].error_message??null,messages:messages.map((m:any)=>({id:String(m.id),role:m.role,text:m.text??null,createdAt:new Date(m.created_at).toISOString(),metadata:m.metadata??null}))}));
  }catch(e){return new Response(superjson.stringify({error:e instanceof Error?e.message:"خطای دریافت Harvey"}),{status:e instanceof NotAuthenticatedError?401:400});}
}