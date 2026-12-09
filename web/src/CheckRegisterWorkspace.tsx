import { useState } from "react";

type CheckItem = {
  id:string; direction:"RECEIVED"|"ISSUED"; instrumentNumber:string; counterpartyName:string;
  bankName:string; issueDate:string; dueDate:string; amount:string; currencyCode:string;
  status:string; description:string;
};
type HistoryItem = {id:string;fromStatus:string|null;toStatus:string;note:string;changedAt:string;changedBy:string};
type Result = {asOf:string;summary:{overdue:number;dueToday:number;dueNextSevenDays:number;open:number};items:CheckItem[];limit:number};
const statusLabel:Record<string,string>={RECEIVED:"دریافت‌شده",ISSUED:"صادرشده",DEPOSITED:"واگذار به بانک",CLEARED:"وصول‌شده",BOUNCED:"برگشتی",PAID:"پرداخت‌شده",CANCELLED:"لغوشده"};
const money=(v:string)=>{const [a,b=""]=v.split(".");const tail=b.replace(/0+$/,"");return a.replace(/\B(?=(\d{3})+(?!\d))/g,"٬")+(tail?"٫"+tail:"");};
function decimalBody(payload:Record<string,unknown>,amount:string){if(!/^\d{1,20}(\.\d{1,8})?$/.test(amount)||Number(amount)<=0)throw new Error("مبلغ معتبر نیست.");return JSON.stringify({...payload,amount:"__AMOUNT__"}).replace('"__AMOUNT__"',amount);}
export default function CheckRegisterWorkspace(){
 const [company,setCompany]=useState("");const [token,setToken]=useState("");const [data,setData]=useState<Result|null>(null);
 const [direction,setDirection]=useState("RECEIVED");const [status,setStatus]=useState("");const [dueFrom,setDueFrom]=useState("");const [dueTo,setDueTo]=useState("");
 const [number,setNumber]=useState("");const [counterparty,setCounterparty]=useState("");const [bank,setBank]=useState("");const [issueDate,setIssueDate]=useState(new Date().toISOString().slice(0,10));const [dueDate,setDueDate]=useState("");const [amount,setAmount]=useState("");const [currency,setCurrency]=useState("IRR");const [description,setDescription]=useState("");
 const [history,setHistory]=useState<Record<string,HistoryItem[]>>({});const [busy,setBusy]=useState(false);const [error,setError]=useState("");const [notice,setNotice]=useState("");
 const base="/api/companies/"+encodeURIComponent(company.trim())+"/checks/";
 async function request(path:string,init:RequestInit={}){const headers=new Headers(init.headers);headers.set("Accept","application/json");headers.set("Authorization","Bearer "+token.trim());if(init.body)headers.set("Content-Type","application/json");const response=await fetch(path,{...init,headers});if(!response.ok){let message="خطای سرویس (HTTP "+response.status+")";try{const p=await response.json();message=p?.error??p?.title??message;}catch{}throw new Error(message);}return response.status===204?null:response.json();}
 async function run(task:()=>Promise<void>){setBusy(true);setError("");setNotice("");try{await task();}catch(e){setError(e instanceof Error?e.message:"عملیات ناموفق بود.");}finally{setBusy(false);}}
 async function load(){const query=new URLSearchParams();if(direction)query.set("direction",direction);if(status)query.set("status",status);if(dueFrom)query.set("dueFrom",dueFrom);if(dueTo)query.set("dueTo",dueTo);setData(await request(base+"?"+query.toString()));}
 async function create(){if(!number.trim()||!counterparty.trim()||!dueDate)throw new Error("شماره چک، طرف حساب و تاریخ سررسید الزامی است.");if(dueDate<issueDate)throw new Error("سررسید نمی‌تواند قبل از تاریخ صدور باشد.");const payload={direction,instrumentNumber:number.trim(),counterpartyName:counterparty.trim(),bankName:bank.trim(),bankAccountId:null,issueDate,dueDate,amount:"__AMOUNT__",currencyCode:currency,description};const body=decimalBody(payload,amount);await request(base,{method:"POST",body});setNumber("");setCounterparty("");setBank("");setDueDate("");setAmount("");setDescription("");await load();setNotice("چک ثبت شد و در وضعیت اولیه قرار گرفت.");}
 async function changeStatus(item:CheckItem,next:string){await request(base+item.id+"/status",{method:"PATCH",body:JSON.stringify({status:next,note:"تغییر وضعیت از دفتر چک‌ها"})});await load();setNotice("وضعیت چک به‌روزرسانی شد.");}
 async function showHistory(item:CheckItem){if(history[item.id]){setHistory(old=>{const copy={...old};delete copy[item.id];return copy;});return;}const rows=await request(base+item.id+"/history");setHistory(old=>({...old,[item.id]:rows}));}
 function transitions(item:CheckItem){if(item.direction==="RECEIVED"){if(item.status==="RECEIVED")return [["DEPOSITED","واگذاری به بانک"],["BOUNCED","ثبت برگشت"],["CANCELLED","لغو"]];if(item.status==="DEPOSITED")return [["CLEARED","وصول شد"],["BOUNCED","ثبت برگشت"],["CANCELLED","لغو"]];if(item.status==="BOUNCED")return [["DEPOSITED","واگذاری مجدد"],["CANCELLED","لغو"]];return [];}if(item.status==="ISSUED")return [["PAID","پرداخت شد"],["BOUNCED","ثبت برگشت"],["CANCELLED","لغو"]];if(item.status==="BOUNCED")return [["ISSUED","صدور مجدد"],["CANCELLED","لغو"]];return [];}
 return <section className="panel account-panel check-register">
  <div className="panel-head"><div><h3>دفتر چک‌ها و مدیریت سررسید</h3><p>ثبت چک‌های دریافتی و پرداختی، کنترل وضعیت و سوابق تغییرات</p></div><span className="tag">متصل به API</span></div>
  <div className="account-connection"><label>شناسه شرکت<input value={company} onChange={e=>{setCompany(e.target.value);setData(null);setHistory({});}} placeholder="UUID شرکت" dir="ltr"/></label><label>توکن کاربر<input type="password" value={token} onChange={e=>{setToken(e.target.value);setData(null);setHistory({});}} placeholder="Bearer JWT" dir="ltr" autoComplete="off"/></label><button className="primary-button" disabled={busy||!company.trim()||!token.trim()} onClick={()=>run(load)}>دریافت دفتر چک‌ها</button></div>
  <p className="account-security-note">این ماژول دفتر ثبت و پیگیری اسناد است؛ هیچ دستور پرداخت بانکی یا ثبت قطعی سند حسابداری صادر نمی‌کند. مبالغ با دقت اعشاری متنی ارسال می‌شوند.</p>
  {error&&<div className="account-alert error" role="alert">{error}</div>}{notice&&<div className="account-alert success" role="status">{notice}</div>}
  <section className="bank-section"><h4>ثبت چک جدید</h4><div className="account-form-grid">
   <label>نوع چک<select value={direction} onChange={e=>setDirection(e.target.value)}><option value="RECEIVED">دریافتی</option><option value="ISSUED">پرداختی</option></select></label>
   <label>شماره چک<input value={number} onChange={e=>setNumber(e.target.value)} dir="ltr" maxLength={100}/></label>
   <label>طرف حساب<input value={counterparty} onChange={e=>setCounterparty(e.target.value)}/></label>
   <label>بانک<input value={bank} onChange={e=>setBank(e.target.value)}/></label>
   <label>تاریخ صدور<input type="date" value={issueDate} onChange={e=>setIssueDate(e.target.value)}/></label>
   <label>تاریخ سررسید<input type="date" value={dueDate} onChange={e=>setDueDate(e.target.value)}/></label>
   <label>مبلغ<input inputMode="decimal" value={amount} onChange={e=>setAmount(e.target.value)} dir="ltr" placeholder="مثلاً 1250000.50"/></label>
   <label>ارز<input value={currency} onChange={e=>setCurrency(e.target.value.toUpperCase())} dir="ltr" maxLength={3}/></label>
   <label>شرح<input value={description} onChange={e=>setDescription(e.target.value)} maxLength={500}/></label>
  </div><div className="account-form-actions"><button className="primary-button" disabled={busy||!company.trim()||!token.trim()} onClick={()=>run(create)}>ثبت چک</button><button className="secondary-button" disabled={busy||!company.trim()||!token.trim()} onClick={()=>run(load)}>به‌روزرسانی دفتر</button></div></section>
  <section className="bank-section"><h4>فیلتر و کنترل سررسیدها</h4><div className="account-form-grid">
   <label>جهت<select value={direction} onChange={e=>setDirection(e.target.value)}><option value="">همه</option><option value="RECEIVED">دریافتی</option><option value="ISSUED">پرداختی</option></select></label>
   <label>وضعیت<select value={status} onChange={e=>setStatus(e.target.value)}><option value="">همه وضعیت‌ها</option>{Object.entries(statusLabel).map(([v,l])=><option key={v} value={v}>{l}</option>)}</select></label>
   <label>از سررسید<input type="date" value={dueFrom} onChange={e=>setDueFrom(e.target.value)}/></label>
   <label>تا سررسید<input type="date" value={dueTo} onChange={e=>setDueTo(e.target.value)}/></label>
  </div><div className="account-form-actions"><button className="primary-button" disabled={busy||!company.trim()||!token.trim()} onClick={()=>run(load)}>اعمال فیلترها</button></div>
  {data&&<><div className="ledger-summary"><article><small>سررسید گذشته</small><strong>{data.summary.overdue}</strong></article><article><small>سررسید امروز</small><strong>{data.summary.dueToday}</strong></article><article><small>۷ روز آینده</small><strong>{data.summary.dueNextSevenDays}</strong></article><article><small>اسناد باز</small><strong>{data.summary.open}</strong></article></div><div className="table-wrap"><table><thead><tr><th>نوع</th><th>شماره</th><th>طرف حساب</th><th>بانک</th><th>صدور</th><th>سررسید</th><th>مبلغ</th><th>وضعیت</th><th>عملیات</th></tr></thead><tbody>{data.items.map(item=><tr key={item.id}><td>{item.direction==="RECEIVED"?"دریافتی":"پرداختی"}</td><td dir="ltr">{item.instrumentNumber}</td><td>{item.counterpartyName}</td><td>{item.bankName||"—"}</td><td>{item.issueDate}</td><td>{item.dueDate}</td><td>{money(item.amount)} {item.currencyCode}</td><td>{statusLabel[item.status]??item.status}</td><td><div className="check-actions">{transitions(item).map(([next,label])=><button key={next} className="secondary-button" disabled={busy} onClick={()=>run(()=>changeStatus(item,next))}>{label}</button>)}<button className="secondary-button" disabled={busy} onClick={()=>run(()=>showHistory(item))}>سوابق</button></div></td></tr>)}</tbody></table></div>{data.items.map(item=>history[item.id]&&<div className="check-history" key={item.id}><strong>سوابق چک {item.instrumentNumber}</strong>{history[item.id].map(h=><p key={h.id}>{h.fromStatus?statusLabel[h.fromStatus]:"ثبت اولیه"} ← {statusLabel[h.toStatus]??h.toStatus} · {h.note} · {new Date(h.changedAt).toLocaleString("fa-IR")}</p>)}</div>)}<p className="account-footnote">حداکثر ۵۰۰ ردیف در هر درخواست نمایش داده می‌شود. خلاصه سررسید بر مبنای تاریخ جاری UTC محاسبه شده است.</p></>}
  </section>
 </section>;
}
