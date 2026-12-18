import { useAuth } from "./auth/AuthContext";
import { useState, useEffect } from "react";

type JournalSummary = {
  id:string; entryNumber:string; entryDate:string; currency:string; status:string;
  description:string; fiscalPeriodId:string; periodCode:string;
  debitTotal:string; creditTotal:string; createdAt:string; createdBy:string;
  submittedBy:string|null; submittedAt:string|null; approvedBy:string|null;
  approvedAt:string|null; postedBy:string|null; postedAt:string|null;
  sourceType:string; sourceId:string|null;
};
type JournalDetail = {
  journal:{
    id:string; entryNumber:string; entryDate:string; currency:string; status:string;
    description:string; createdBy:string; createdAt:string; submittedBy:string|null; submittedAt:string|null;
    approvedBy:string|null; approvedAt:string|null; postedBy:string|null; postedAt:string|null;
  };
  lines:{lineNumber:number;accountCode:string;accountName:string;debit:string;credit:string;description:string}[];
};
const sourceLabels:Record<string,string>={INVOICE:"فاکتور",INVOICE_SETTLEMENT:"تسویه فاکتور",TREASURY_INSTRUMENT:"چک / سند خزانه",BANK_STATEMENT_LINE:"سطر صورت‌حساب بانکی",MANUAL:"سند دستی"};
const labels:Record<string,string>={DRAFT:"پیش‌نویس",PENDING:"در انتظار تأیید",APPROVED:"تأییدشده",POSTED:"ثبت قطعی",REVERSED:"معکوس‌شده"};
const amount=(raw:string)=>{const [whole,fraction=""]=String(raw??"0").split(".");const tail=fraction.replace(/0+$/,"");return whole.replace(/\B(?=(\d{3})+(?!\d))/g,"٬")+(tail?"٫"+tail:"");};
const actor=(id:string|null|undefined)=>id??"—";
const time=(value:string|null|undefined)=>value?new Date(value).toLocaleString("fa-IR"):"—";

export default function JournalApprovalInbox(){
  const [companyId,setCompanyId]=useState("");
  const { accessToken } = useAuth();
  const [token, setToken] = useState(accessToken);
  useEffect(() => setToken(accessToken), [accessToken]);
  const [filter,setFilter]=useState("PENDING");
  const [rows,setRows]=useState<JournalSummary[]>([]);
  const [selected,setSelected]=useState<JournalDetail|null>(null);
  const [source,setSource]=useState<Record<string,unknown>|null>(null);
  const [busy,setBusy]=useState(false);
  const [error,setError]=useState("");
  const [notice,setNotice]=useState("");
  const configured=Boolean(companyId.trim()&&token.trim());
  async function request(path:string,init:RequestInit={}){
    const headers=new Headers(init.headers);
    headers.set("Accept","application/json");
    headers.set("Authorization","Bearer "+token.trim());
    if(init.body)headers.set("Content-Type","application/json");
    const response=await fetch(path,{...init,headers});
    if(!response.ok){
      let message=response.status===403?"این کاربر مجوز این مرحله را ندارد یا تفکیک وظایف اجازه انجام آن را نمی‌دهد.":"خطای سرویس (HTTP "+response.status+")";
      try{const body=await response.json();message=body?.error??body?.title??Object.values(body?.errors??{}).flat().join(" ")??message;}catch{}
      throw new Error(message);
    }
    return response.status===204?null:response.json();
  }
  async function refresh(){
    if(!configured)return;
    const suffix=filter?"&status="+encodeURIComponent(filter):"";
    const result=await request("/api/companies/"+encodeURIComponent(companyId.trim())+"/journal-entries/?take=100"+suffix);
    setRows(Array.isArray(result)?result:[]);
  }
  async function loadDetail(id:string){
    const result=await request("/api/companies/"+encodeURIComponent(companyId.trim())+"/journal-entries/"+id);
    setSelected(result as JournalDetail);
    const origin=await request("/api/companies/"+encodeURIComponent(companyId.trim())+"/journal-entries/"+id+"/source-document");
    setSource(origin as Record<string,unknown>);
  }
  async function run(task:()=>Promise<void>){
    setBusy(true);setError("");setNotice("");
    try{await task();}catch(e){setError(e instanceof Error?e.message:"عملیات ناموفق بود.");}
    finally{setBusy(false);}
  }
  async function transition(action:"submit"|"approve"|"post"){
    if(!selected)return;
    const id=selected.journal.id;
    await request("/api/companies/"+encodeURIComponent(companyId.trim())+"/journal-entries/"+id+"/"+action,{method:"POST"});
    await loadDetail(id);
    await refresh();
    setNotice(action==="submit"?"سند برای تأیید ارسال شد.":action==="approve"?"سند توسط تأییدکننده مجاز تأیید شد.":"سند در دفتر کل ثبت قطعی شد.");
  }
  return <section className="panel account-panel approval-inbox">
    <div className="panel-head"><div><h3>کارتابل گردش و تأیید اسناد</h3><p>صف اسناد در انتظار، بررسی سوابق ایجادکننده و تأییدکننده و ثبت قطعی</p></div><span className="tag">متصل به API</span></div>
    <div className="account-connection">
      <label>شناسه شرکت<input value={companyId} onChange={e=>{setCompanyId(e.target.value);setRows([]);setSelected(null);}} placeholder="UUID شرکت" dir="ltr"/></label>
      <label>وضعیت ورود سازمانی مجاز<input type="password" value={token ? "فعال" : ""} onChange={e=>{setToken(e.target.value);setRows([]);setSelected(null);}} placeholder="از دکمه ورود سازمانی استفاده کنید" dir="ltr" autoComplete="off" readOnly/></label>
      <button className="primary-button" disabled={!configured||busy} onClick={()=>run(refresh)}>دریافت کارتابل</button>
    </div>
    <div className="account-security-note">این کارتابل با هویت کاربر واردشده عمل می‌کند. API علاوه بر مجوز نقش، ایجادکننده را از تأیید سند خودش منع می‌کند و ثبت‌کننده دفترکل باید از ایجادکننده و تأییدکننده مستقل باشد. برای هر نقش، توکن همان کاربر باید استفاده شود؛ تعویض توکن به‌تنهایی مجوز جدید ایجاد نمی‌کند.</div>
    {error&&<div className="account-alert error" role="alert">{error}</div>}
    {notice&&<div className="account-alert success" role="status">{notice}</div>}
    <div className="approval-toolbar">
      <label>صف اسناد<select value={filter} onChange={e=>setFilter(e.target.value)} disabled={busy}>
        <option value="PENDING">در انتظار تأیید</option><option value="DRAFT">پیش‌نویس</option><option value="APPROVED">تأییدشده، در انتظار ثبت</option><option value="POSTED">ثبت‌شده در دفتر کل</option><option value="">همه اسناد</option>
      </select></label>
      <button type="button" className="secondary-button" disabled={!configured||busy} onClick={()=>run(refresh)}>به‌روزرسانی فهرست</button>
      <span className="tag">{rows.length.toLocaleString("fa-IR")} سند</span>
    </div>
    {rows.length===0?<p className="account-footnote">سندی در این صف وجود ندارد یا اطلاعات هنوز دریافت نشده است.</p>:
      <div className="table-wrap"><table><thead><tr><th>شماره سند</th><th>تاریخ</th><th>دوره</th><th>وضعیت</th><th>ایجادکننده</th><th>تأییدکننده</th><th>مبدأ سند</th><th>بدهکار</th><th>بستانکار</th><th>جزئیات</th></tr></thead>
        <tbody>{rows.map(row=><tr key={row.id}><td>{row.entryNumber}</td><td>{row.entryDate}</td><td>{row.periodCode}</td><td><span className="tag">{labels[row.status]??row.status}</span></td><td className="actor-cell">{row.createdBy}</td><td className="actor-cell">{actor(row.approvedBy)}</td><td>{sourceLabels[row.sourceType]??row.sourceType}</td><td>{amount(row.debitTotal)}</td><td>{amount(row.creditTotal)}</td><td><button className="secondary-button" type="button" disabled={busy} onClick={()=>run(()=>loadDetail(row.id))}>بررسی سند</button></td></tr>)}</tbody>
      </table></div>}
    {selected&&<section className="approval-detail">
      <div className="journal-list-heading"><div><h4>بررسی سند {selected.journal.entryNumber}</h4><p>شناسه: <code dir="ltr">{selected.journal.id}</code></p></div><button className="secondary-button" type="button" onClick={()=>setSelected(null)}>بستن</button></div>
      <div className="approval-timeline">
        <div><small>ایجادکننده</small><strong dir="ltr">{actor(selected.journal.createdBy)}</strong><span>{time(selected.journal.createdAt)}</span></div>
        <div><small>ارسال‌کننده</small><strong dir="ltr">{actor(selected.journal.submittedBy)}</strong><span>{time(selected.journal.submittedAt)}</span></div>
        <div><small>تأییدکننده</small><strong dir="ltr">{actor(selected.journal.approvedBy)}</strong><span>{time(selected.journal.approvedAt)}</span></div>
        <div><small>ثبت‌کننده دفتر کل</small><strong dir="ltr">{actor(selected.journal.postedBy)}</strong><span>{time(selected.journal.postedAt)}</span></div>
      </div>
      <p className="approval-description">{selected.journal.description||"بدون شرح"} · وضعیت فعلی: <strong>{labels[selected.journal.status]??selected.journal.status}</strong></p>
      {source&&<section className="approval-source">
        <h4>ردیابی سند مبدأ</h4>
        <div className="approval-timeline">
          <div><small>نوع مبدأ</small><strong>{sourceLabels[String(source.sourceType)]??String(source.sourceType??"—")}</strong></div>
          <div><small>شماره مرجع</small><strong>{String(source.documentNumber??"—")}</strong></div>
          <div><small>طرف حساب</small><strong>{String(source.counterparty??"—")}</strong></div>
          <div><small>مبلغ / ارز</small><strong dir="ltr">{String(source.amount??"—")} {String(source.currency??"")}</strong></div>
          <div><small>تاریخ سند</small><strong>{String(source.documentDate??"—")}</strong></div>
          <div><small>سررسید</small><strong>{String(source.dueDate??"—")}</strong></div>
          <div><small>وضعیت مبدأ</small><strong>{String(source.status??"—")}</strong></div>
          <div><small>شناسه مبدأ</small><strong dir="ltr">{String(source.sourceId??"—")}</strong></div>
        </div>
        {Boolean(source.description)&&<p>{String(source.description)}</p>}
      </section>}
      <div className="table-wrap"><table><thead><tr><th>ردیف</th><th>کد حساب</th><th>عنوان حساب</th><th>بدهکار</th><th>بستانکار</th><th>شرح</th></tr></thead><tbody>
        {selected.lines.map(line=><tr key={line.lineNumber}><td>{line.lineNumber}</td><td dir="ltr">{line.accountCode}</td><td>{line.accountName}</td><td>{amount(line.debit)}</td><td>{amount(line.credit)}</td><td>{line.description||"—"}</td></tr>)}
      </tbody></table></div>
      <div className="account-form-actions">
        {selected.journal.status==="DRAFT"&&<button className="primary-button" disabled={busy} onClick={()=>run(()=>transition("submit"))}>ارسال برای تأیید</button>}
        {selected.journal.status==="PENDING"&&<button className="primary-button" disabled={busy} onClick={()=>run(()=>transition("approve"))}>تأیید سند</button>}
        {selected.journal.status==="APPROVED"&&<button className="primary-button" disabled={busy} onClick={()=>run(()=>transition("post"))}>ثبت قطعی در دفتر کل</button>}
      </div>
    </section>}
  </section>;
}
