import {useEffect,useMemo,useState} from "react";
import {useNavigate} from "react-router-dom";
import {useQuery} from "@tanstack/react-query";
import {postAgentStop} from "../endpoints/agent/stop_POST.schema";
import {postAgentReactivate} from "../endpoints/agent/reactivate_POST.schema";
import {useRealtimeConnectionStatus,useRealtimeResync,useRealtimeCache} from "../components/FlootRealtimeProvider";
import {Button} from "../components/Button";
import {Textarea} from "../components/Textarea";
import {FileDropzone} from "../components/FileDropzone";
import {getHarvey} from "../endpoints/financial/harvey_GET.schema";
import {postMessagesSend} from "../endpoints/messages/send_POST.schema";
import {postMessagesUpload} from "../endpoints/messages/upload_POST.schema";
import {channels} from "../helpers/realtimeChannels";
import styles from "./harvey.module.css";
export default function Harvey(){
 const nav=useNavigate(),[text,setText]=useState(""),[busy,setBusy]=useState(false),[uploading,setUploading]=useState(false),[attachments,setAttachments]=useState<Array<{storageFilename:string;contentType:string;name:string}>>([]),[actionBusy,setActionBusy]=useState(false),[actionError,setActionError]=useState("");
 const q=useQuery({queryKey:["harvey"],queryFn:getHarvey,staleTime:Infinity,refetchOnMount:"always"});
 const cid=q.data?.conversationId??null,channel=cid?channels.conversation(cid):null;
 useRealtimeCache(channel,["harvey"],(prev:any,msg:any)=>{
   if(!prev)return prev;
   if(msg?.type==="msg"&&msg?.data?.id){const m=msg.data;if(prev.messages.some((x:any)=>String(x.id)===String(m.id)))return prev;if(m.role!=="user"&&m.role!=="model")return prev;return {...prev,messages:[...prev.messages,{id:String(m.id),role:m.role,text:m.text??null,createdAt:new Date(m.created_at||Date.now()).toISOString(),metadata:m.metadata??null}]};}
   return prev;
 });
 useRealtimeResync([["harvey"]]);
 const status=useRealtimeConnectionStatus(),messages=q.data?.messages??[];
 const canSend=useMemo(()=>text.trim().length>0&&!busy&&!uploading,[text,busy,uploading]);
 useEffect(()=>{const el=document.getElementById("harvey-messages");if(el)el.scrollTop=el.scrollHeight},[messages.length]);
 async function addAttachments(files:File[]){if(!files.length||uploading)return;if(attachments.length+files.length>3){setActionError("حداکثر سه پیوست برای هر پیام مجاز است.");return}setUploading(true);setActionError("");try{for(const file of files){const ext=file.name.toLowerCase().split(".").pop()||"";const inferred:Record<string,string>={jpg:"image/jpeg",jpeg:"image/jpeg",png:"image/png",webp:"image/webp",gif:"image/gif",pdf:"application/pdf"};const contentType=file.type||inferred[ext]||"application/octet-stream";const ticket=await postMessagesUpload({filename:file.name,contentType,sizeBytes:file.size});const uploaded=await fetch(ticket.presignedUrl,{method:"PUT",headers:{"Content-Type":contentType},body:file});if(!uploaded.ok)throw new Error("بارگذاری فایل کامل نشد؛ اتصال یا دسترسی ذخیره‌سازی را بررسی کنید.");setAttachments(current=>[...current,{storageFilename:ticket.storageFilename,contentType,name:file.name}]);}}catch(e){setActionError(e instanceof Error?e.message:"بارگذاری پیوست ناموفق بود")}finally{setUploading(false)}}
 async function send(){if(!canSend)return;const value=text.trim();setText("");setBusy(true);try{await postMessagesSend({conversationId:cid??undefined,text:value,attachments:attachments.map(({storageFilename,contentType})=>({storageFilename,contentType}))});setAttachments([]);await q.refetch()}catch(e){setText(value);setActionError(e instanceof Error?e.message:"ارسال پیام ناموفق بود")}finally{setBusy(false)}}
 async function stopAgent(){if(!cid||actionBusy)return;setActionBusy(true);setActionError("");try{await postAgentStop({conversationId:cid});await q.refetch()}catch(e){setActionError(e instanceof Error?e.message:"توقف پردازش ناموفق بود")}finally{setActionBusy(false)}}
 async function reactivateAgent(){if(!cid||actionBusy)return;setActionBusy(true);setActionError("");try{await postAgentReactivate({conversationId:cid});await q.refetch()}catch(e){setActionError(e instanceof Error?e.message:"راه‌اندازی مجدد ناموفق بود")}finally{setActionBusy(false)}}
 return <main className={styles.page}>
  <header className={styles.header}><div><p className={styles.eyebrow}>هوش مصنوعی مالی / Financial Harvey</p><h1 className={styles.title}>Harvey مالی</h1><p className={styles.sub}>حسابداری · حسابرسی · بهای تمام‌شده · CFO — بر پایه داده واقعی شرکت</p></div><div style={{display:"flex",gap:7,flexWrap:"wrap"}}>{cid&&<Button variant="secondary" disabled={actionBusy} onClick={stopAgent}>{actionBusy?"در حال انجام…":"توقف پردازش"}</Button>}{cid&&(q.data?.status==="error"||q.data?.errorMessage)&&<Button disabled={actionBusy} onClick={reactivateAgent}>راه‌اندازی مجدد عامل</Button>}<Button variant="secondary" onClick={()=>nav("/")}>بازگشت به داشبورد</Button></div></header>
  {actionError&&<div role="alert" style={{margin:"10px 0",padding:10,border:"1px solid var(--error)",borderRadius:8,color:"var(--error)",fontSize:12}}>{actionError}</div>}<div className={styles.layout}>
   <aside className={styles.side}><h3>همکار مالی هوشمند</h3><p>سؤال را طبیعی بپرسید. Harvey ابتدا داده مالی را بررسی می‌کند و سپس نتیجه، علت و اقدام پیشنهادی را ارائه می‌دهد.</p><div className={styles.signal}><b>وضعیت اتصال</b><span className={status==="connected"?styles.ok:""}>{status==="connected"?"● آنلاین و آماده":"○ در حال اتصال…"}</span></div><div className={styles.signal}><b>کنترل اقدام</b><span>فقط خواندنی؛ ثبت و اصلاح سند بدون تأیید انسان انجام نمی‌شود.</span></div><div className={styles.signal}><b>نمونه پرسش</b><span>«سه ریسک مالی مهم شرکت را پیدا کن.»</span></div></aside>
   <section className={styles.chat}><div id="harvey-messages" className={styles.messages}>{messages.length===0?<div className={styles.empty}><h2>Harvey آماده است</h2><p>مثلاً بپرسید: «وضعیت نقدینگی، سود و ریسک‌های حسابرسی را بررسی کن.»</p></div>:messages.map((m:any)=><div key={m.id} className={styles.bubble+" "+(m.role==="user"?styles.user:styles.model)}><div>{m.text||"…"}</div><div className={styles.meta}>{m.role==="user"?"شما":"Harvey مالی"} · {new Date(m.createdAt).toLocaleTimeString("fa-IR",{hour:"2-digit",minute:"2-digit"})}</div></div>)}</div><div style={{padding:"10px 14px 0"}}><FileDropzone accept=".jpg,.jpeg,.png,.webp,.gif,.pdf" maxFiles={Math.max(1,3-attachments.length)} maxSize={10*1024*1024} disabled={uploading||attachments.length>=3} title={uploading?"در حال بارگذاری فایل…":"افزودن تصویر یا PDF به پرسش"} subtitle="حداکثر ۳ فایل · هر فایل تا ۱۰ مگابایت" onFilesSelected={addAttachments}/>{attachments.length>0&&<div style={{display:"flex",gap:7,flexWrap:"wrap",marginTop:8}}>{attachments.map((a,i)=><span key={a.storageFilename} style={{display:"inline-flex",alignItems:"center",gap:6,padding:"5px 9px",border:"1px solid var(--border)",borderRadius:8,fontSize:11}}>{a.name}<button type="button" aria-label="حذف پیوست" onClick={()=>setAttachments(current=>current.filter((_,n)=>n!==i))}>×</button></span>)}</div>}</div><div className={styles.composer}><Textarea value={text} onChange={e=>setText(e.target.value)} onKeyDown={e=>{if(e.key==="Enter"&&!e.shiftKey){e.preventDefault();send()}}} placeholder="سؤال مالی خود را بنویسید…"/><Button disabled={!canSend} onClick={send}>{busy?"در حال تحلیل…":"ارسال"}</Button></div></section>
  </div>
 </main>
}