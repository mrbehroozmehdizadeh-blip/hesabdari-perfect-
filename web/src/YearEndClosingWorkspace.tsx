import { useAuth } from "./auth/AuthContext";
import { useEffect, useMemo, useState } from "react";

type Period = { id:string; code:string; startsOn:string; endsOn:string; status:string };
type Account = { id:string; code:string; name:string; accountClass:string; isPostable:boolean; isActive:boolean };
type JournalResult = { id:string; status:string; journalType:string; lineCount?:number; netDebit?:number|string; debitTotal?:number|string; creditTotal?:number|string; reused?:boolean };
type ReconciliationLine = { accountId:string; accountCode:string; accountName:string; expectedDebit:number|string; expectedCredit:number|string; openingDebit:number|string; openingCredit:number|string; differenceDebit:number|string; differenceCredit:number|string; matched:boolean };
type Reconciliation = { journalId:string; sourcePeriodId:string; targetPeriodId:string; journalStatus:string; sourcePeriodStatus:string; targetPeriodStatus:string; currency:string; lineCount:number; matched:boolean; isBalanced:boolean; reconciled:boolean; expectedDebitTotal:number|string; expectedCreditTotal:number|string; openingDebitTotal:number|string; openingCreditTotal:number|string; lines:ReconciliationLine[] };
const statusLabel:Record<string,string> = { OPEN:"باز", CLOSED:"بسته", LOCKED:"قفل نهایی", DRAFT:"پیش‌نویس", PENDING:"در انتظار تأیید", APPROVED:"تأییدشده", POSTED:"ثبت قطعی", REVERSED:"معکوس‌شده" };
const money = (value:number|string|undefined) => {
  if (value === undefined || value === null) return "—";
  const parts=String(value).split(".");
  return parts[0].replace(/\B(?=(\d{3})+(?!\d))/g,"٬")+(parts[1]?"٫"+parts[1].replace(/0+$/,""):"");
};
const newKey = () => globalThis.crypto?.randomUUID?.() ?? (Date.now().toString()+"-"+Math.random().toString(16).slice(2));

export default function YearEndClosingWorkspace() {
  const [companyId,setCompanyId]=useState("");
  const { accessToken } = useAuth();
  const [token, setToken] = useState(accessToken);
  useEffect(() => setToken(accessToken), [accessToken]);
  const [periods,setPeriods]=useState<Period[]>([]);
  const [accounts,setAccounts]=useState<Account[]>([]);
  const [sourcePeriodId,setSourcePeriodId]=useState("");
  const [targetPeriodId,setTargetPeriodId]=useState("");
  const [retainedEarningsAccountId,setRetainedEarningsAccountId]=useState("");
  const [closingNumber,setClosingNumber]=useState("");
  const [openingNumber,setOpeningNumber]=useState("");
  const [closingDescription,setClosingDescription]=useState("سند بستن حساب‌های موقت پایان سال");
  const [openingDescription,setOpeningDescription]=useState("انتقال مانده حساب‌های دائمی از دوره قبل");
  const [closing,setClosing]=useState<JournalResult|null>(null);
  const [opening,setOpening]=useState<JournalResult|null>(null);
  const [reconciliation,setReconciliation]=useState<Reconciliation|null>(null);
  const [busy,setBusy]=useState(false);
  const [error,setError]=useState("");
  const [notice,setNotice]=useState("");
  const configured=Boolean(companyId.trim()&&token.trim());
  const source=periods.find(p=>p.id===sourcePeriodId);
  const target=periods.find(p=>p.id===targetPeriodId);
  const equityAccounts=useMemo(()=>accounts.filter(a=>a.isActive&&a.isPostable&&a.accountClass==="EQUITY"),[accounts]);

  async function request(path:string,init:RequestInit={}) {
    const headers=new Headers(init.headers);
    headers.set("Accept","application/json");
    headers.set("Authorization","Bearer "+token.trim());
    if(init.body)headers.set("Content-Type","application/json");
    const response=await fetch(path,{...init,headers});
    if(!response.ok){
      let message="خطای سرویس (HTTP "+response.status+")";
      try{const body=await response.json();message=body?.error??body?.title??Object.values(body?.errors??{}).flat().join(" ")??message;}catch{}
      throw new Error(message);
    }
    return response.status===204?null:response.json();
  }
  async function loadData(){
    if(!configured)return;
    setBusy(true);setError("");setNotice("");
    try{
      const base="/api/companies/"+encodeURIComponent(companyId.trim());
      const [p,a]=await Promise.all([request(base+"/fiscal-periods/"),request(base+"/accounts/")]);
      const loadedPeriods=Array.isArray(p)?p as Period[]:[];
      setPeriods(loadedPeriods);
      setAccounts(Array.isArray(a)?a as Account[]:[]);
      const open=loadedPeriods.find(x=>x.status==="OPEN");
      if(open){
        setSourcePeriodId(open.id);
        const nextDay=new Date(open.endsOn+"T00:00:00Z");
        nextDay.setUTCDate(nextDay.getUTCDate()+1);
        const nextStart=nextDay.toISOString().slice(0,10);
        const nextOpen=loadedPeriods.find(x=>x.status==="OPEN"&&x.startsOn===nextStart);
        setTargetPeriodId(nextOpen?.id??"");
      }
      setNotice("اطلاعات "+loadedPeriods.length.toLocaleString("fa-IR")+" دوره مالی و کدینگ حساب‌ها از API دریافت شد.");
      setClosing(null);setOpening(null);setReconciliation(null);
    }catch(e){setError(e instanceof Error?e.message:"دریافت اطلاعات دوره مالی ناموفق بود.");setPeriods([]);setAccounts([]);}
    finally{setBusy(false);}
  }
  useEffect(()=>{setPeriods([]);setAccounts([]);setClosing(null);setOpening(null);setReconciliation(null);},[companyId]);
  async function createClosing(){
    if(!sourcePeriodId||!retainedEarningsAccountId)throw new Error("دوره مبدأ و حساب سود و زیان انباشته را انتخاب کنید.");
    const result=await request("/api/companies/"+encodeURIComponent(companyId.trim())+"/year-end-closings/",{method:"POST",body:JSON.stringify({
      entryNumber:closingNumber.trim(),fiscalPeriodId:sourcePeriodId,retainedEarningsAccountId:retainedEarningsAccountId,
      description:closingDescription,idempotencyKey:newKey()
    })});
    setClosing(result as JournalResult);setOpening(null);setReconciliation(null);
    setNotice("پیش‌نویس سند بستن حساب‌های موقت در API ایجاد شد. برای ادامه، گردش تأیید سند را تکمیل کنید.");
  }
  async function transition(journal:JournalResult,action:"submit"|"approve"|"post"){
    const result=await request("/api/companies/"+encodeURIComponent(companyId.trim())+"/journal-entries/"+journal.id+"/"+action,{method:"POST"});
    const updated={...journal,...result} as JournalResult;
    if(journal.journalType==="CLOSING")setClosing(updated);else setOpening(updated);
    setNotice("عملیات "+(action==="submit"?"ارسال برای تأیید":action==="approve"?"تأیید":"ثبت قطعی")+" انجام شد. وضعیت سند: "+(statusLabel[updated.status]??updated.status));
  }
  async function changePeriodStatus(action:"close"|"lock"){
    if(!sourcePeriodId)throw new Error("دوره مبدأ را انتخاب کنید.");
    const result=await request("/api/companies/"+encodeURIComponent(companyId.trim())+"/fiscal-periods/"+sourcePeriodId+"/"+action,{method:"POST"});
    setPeriods(old=>old.map(p=>p.id===sourcePeriodId?{...p,status:result.status}:p));
    setNotice("وضعیت دوره "+result.code+" به «"+(statusLabel[result.status]??result.status)+"» تغییر کرد.");
  }
  async function createOpening(){
    if(!sourcePeriodId||!targetPeriodId||sourcePeriodId===targetPeriodId)throw new Error("دوره مبدأ و مقصد معتبر و متفاوت انتخاب کنید.");
    const result=await request("/api/companies/"+encodeURIComponent(companyId.trim())+"/carry-forwards/",{method:"POST",body:JSON.stringify({
      sourceFiscalPeriodId:sourcePeriodId,targetFiscalPeriodId:targetPeriodId,
      entryNumber:openingNumber.trim(),description:openingDescription,idempotencyKey:newKey()
    })});
    setOpening(result as JournalResult);setReconciliation(null);
    setNotice("پیش‌نویس سند افتتاحیه و انتقال مانده ایجاد شد. برای ثبت نهایی، گردش تأیید سند را انجام دهید.");
  }
  async function reconcile(){
    if(!opening)throw new Error("ابتدا سند افتتاحیه را ایجاد کنید.");
    const result=await request("/api/companies/"+encodeURIComponent(companyId.trim())+"/carry-forwards/"+opening.id+"/reconciliation");
    setReconciliation(result as Reconciliation);
    setNotice("گزارش تطبیق از API دریافت شد.");
  }
  async function run(task:()=>Promise<void>){
    setBusy(true);setError("");setNotice("");
    try{await task();}catch(e){setError(e instanceof Error?e.message:"عملیات ناموفق بود.");}
    finally{setBusy(false);}
  }
  const actionButton=(label:string,disabled:boolean,onClick:()=>void)=><button type="button" className="secondary-button" disabled={disabled||busy} onClick={onClick}>{label}</button>;
  const canCreateClosing=Boolean(source?.status==="OPEN"&&closingNumber.trim()&&retainedEarningsAccountId&&!closing);
  const canClose=Boolean(source?.status==="OPEN"&&closing?.status==="POSTED");
  const canLock=source?.status==="CLOSED";
  const canCreateOpening=Boolean(source?.status==="LOCKED"&&target?.status==="OPEN"&&openingNumber.trim()&&!opening);
  return <section className="panel account-panel year-end-workspace">
    <div className="panel-head"><div><h3>بستن سال مالی و انتقال مانده</h3><p>گردش واقعی سند بستن، قفل دوره، افتتاحیه و تطبیق مانده‌ها از طریق API</p></div><span className="tag">متصل به API</span></div>
    <div className="account-connection">
      <label>شناسه شرکت<input value={companyId} onChange={e=>setCompanyId(e.target.value)} placeholder="UUID شرکت" dir="ltr"/></label>
      <label>وضعیت ورود سازمانی<input type="password" value={token ? "فعال" : ""} onChange={e= readOnly>setToken(e.target.value)} placeholder="از دکمه ورود سازمانی استفاده کنید" dir="ltr" autoComplete="off"/></label>
      <button className="primary-button" disabled={!configured||busy} onClick={()=>run(loadData)}>دریافت دوره‌ها و حساب‌ها</button>
    </div>
    <div className="account-security-note">توکن فقط در حافظه همین صفحه نگهداری می‌شود. برای رعایت Maker-Checker ممکن است لازم باشد پیش از تأیید یا ثبت قطعی، وضعیت ورود سازمانی مجاز دیگری را وارد کنید. کنترل‌های دسترسی API در همه مراحل برقرار است.</div>
    {error&&<div className="account-alert error" role="alert">{error}</div>}
    {notice&&<div className="account-alert success" role="status">{notice}</div>}
    <div className="year-end-grid">
      <label>دوره مبدأ<select value={sourcePeriodId} onChange={e=>{const id=e.target.value;setSourcePeriodId(id);const selected=periods.find(p=>p.id===id);const nextDay=selected?new Date(selected.endsOn+"T00:00:00Z"):null;if(nextDay){nextDay.setUTCDate(nextDay.getUTCDate()+1);const nextStart=nextDay.toISOString().slice(0,10);const nextOpen=periods.find(p=>p.status==="OPEN"&&p.startsOn===nextStart);setTargetPeriodId(nextOpen?.id??"");}else setTargetPeriodId("");setClosing(null);setOpening(null);setReconciliation(null);}} disabled={busy}><option value="">انتخاب دوره...</option>{periods.map(p=><option key={p.id} value={p.id}>{p.code} · {p.startsOn} تا {p.endsOn} · {statusLabel[p.status]??p.status}</option>)}</select></label>
      <label>حساب مقصد سود و زیان انباشته<select value={retainedEarningsAccountId} onChange={e=>setRetainedEarningsAccountId(e.target.value)} disabled={busy}><option value="">انتخاب حساب حقوق مالکانه...</option>{equityAccounts.map(a=><option key={a.id} value={a.id}>{a.code} · {a.name}</option>)}</select></label>
      <label>شماره سند بستن<input value={closingNumber} onChange={e=>setClosingNumber(e.target.value)} maxLength={50} placeholder="مثلاً CL-1405-001"/></label>
      <label>شرح سند بستن<input value={closingDescription} onChange={e=>setClosingDescription(e.target.value)} maxLength={1000}/></label>
    </div>
    <div className="year-end-step">
      <div className="year-end-step-head"><span className="step-number">۱</span><div><h4>تهیه سند بستن حساب‌های موقت</h4><p>مانده حساب‌های درآمد و هزینه به حساب سود و زیان انباشته منتقل می‌شود.</p></div></div>
      <div className="year-end-actions">
        <button type="button" className="primary-button" disabled={!configured||!canCreateClosing||busy} onClick={()=>run(createClosing)}>ایجاد پیش‌نویس بستن سال</button>
        {closing&&<><span className="journal-id">شناسه: {closing.id}</span><span className="tag">{statusLabel[closing.status]??closing.status}</span><span className="tag">{closing.lineCount??"—"} سطر</span><span className="tag">خالص: {money(closing.netDebit)} ریال</span></>}
      </div>
      {closing&&<div className="year-end-actions">
        {actionButton("ارسال برای تأیید",closing.status!=="DRAFT",()=>run(()=>transition(closing,"submit")))}
        {actionButton("تأیید سند",closing.status!=="PENDING",()=>run(()=>transition(closing,"approve")))}
        {actionButton("ثبت قطعی در دفتر کل",closing.status!=="APPROVED",()=>run(()=>transition(closing,"post")))}
      </div>}
    </div>
    <div className="year-end-step">
      <div className="year-end-step-head"><span className="step-number">۲</span><div><h4>بستن و قفل نهایی دوره</h4><p>ابتدا سند بستن باید قطعی شده باشد؛ سپس دوره بسته و قفل می‌شود.</p></div></div>
      <div className="year-end-actions">
        {actionButton("بستن دوره مالی",!canClose,()=>run(()=>changePeriodStatus("close")))}
        {actionButton("قفل نهایی دوره",!canLock,()=>run(()=>changePeriodStatus("lock")))}
        {source&&<span className="tag">وضعیت دوره: {statusLabel[source.status]??source.status}</span>}
      </div>
    </div>
    <div className="year-end-grid">
      <label>دوره مقصد افتتاحیه<select value={targetPeriodId} onChange={e=>{setTargetPeriodId(e.target.value);setOpening(null);setReconciliation(null);}} disabled={busy}><option value="">انتخاب دوره باز بعدی...</option>{periods.filter(p=>p.id!==sourcePeriodId&&p.status==="OPEN").map(p=><option key={p.id} value={p.id}>{p.code} · {p.startsOn} · {statusLabel[p.status]??p.status}</option>)}</select></label>
      <label>شماره سند افتتاحیه<input value={openingNumber} onChange={e=>setOpeningNumber(e.target.value)} maxLength={50} placeholder="مثلاً OP-1406-001"/></label>
      <label className="wide-field">شرح سند افتتاحیه<input value={openingDescription} onChange={e=>setOpeningDescription(e.target.value)} maxLength={1000}/></label>
    </div>
    <div className="year-end-step">
      <div className="year-end-step-head"><span className="step-number">۳</span><div><h4>انتقال مانده حساب‌های دائمی</h4><p>مانده دارایی، بدهی و حقوق مالکانه از دفتر کل دوره قفل‌شده به دوره بعد منتقل می‌شود.</p></div></div>
      <div className="year-end-actions">
        <button type="button" className="primary-button" disabled={!configured||!canCreateOpening||busy} onClick={()=>run(createOpening)}>ایجاد پیش‌نویس افتتاحیه</button>
        {opening&&<><span className="journal-id">شناسه: {opening.id}</span><span className="tag">{statusLabel[opening.status]??opening.status}</span><span className="tag">{opening.lineCount??"—"} سطر</span><span className="tag">بدهکار: {money(opening.debitTotal)} ریال</span><span className="tag">بستانکار: {money(opening.creditTotal)} ریال</span></>}
      </div>
      {opening&&<div className="year-end-actions">
        {actionButton("ارسال برای تأیید",opening.status!=="DRAFT",()=>run(()=>transition(opening,"submit")))}
        {actionButton("تأیید سند",opening.status!=="PENDING",()=>run(()=>transition(opening,"approve")))}
        {actionButton("ثبت قطعی در دفتر کل",opening.status!=="APPROVED",()=>run(()=>transition(opening,"post")))}
        {actionButton("دریافت گزارش تطبیق",false,()=>run(reconcile))}
      </div>}
    </div>
    {reconciliation&&<div className="year-end-reconciliation">
      <div className="panel-head"><div><h4>گزارش تطبیق افتتاحیه</h4><p>مقایسه مانده مورد انتظار مبدأ با سطرهای سند افتتاحیه مقصد</p></div><span className={"tag "+(reconciliation.reconciled?"matched-tag":"mismatch-tag")}>{reconciliation.reconciled?"تطبیق کامل":"نیازمند بررسی"}</span></div>
      <div className="reconciliation-metrics">
        <div><small>بدهکار مورد انتظار</small><strong>{money(reconciliation.expectedDebitTotal)}</strong></div>
        <div><small>بدهکار افتتاحیه</small><strong>{money(reconciliation.openingDebitTotal)}</strong></div>
        <div><small>بستانکار مورد انتظار</small><strong>{money(reconciliation.expectedCreditTotal)}</strong></div>
        <div><small>بستانکار افتتاحیه</small><strong>{money(reconciliation.openingCreditTotal)}</strong></div>
      </div>
      <div className="account-footnote">وضعیت سند: {statusLabel[reconciliation.journalStatus]??reconciliation.journalStatus} · دوره مبدأ: {statusLabel[reconciliation.sourcePeriodStatus]??reconciliation.sourcePeriodStatus} · دوره مقصد: {statusLabel[reconciliation.targetPeriodStatus]??reconciliation.targetPeriodStatus} · ارز: {reconciliation.currency}</div>
      <div className="table-wrap"><table><thead><tr><th>کد حساب</th><th>نام حساب</th><th>مانده بدهکار مبدأ</th><th>مانده بستانکار مبدأ</th><th>بدهکار افتتاحیه</th><th>بستانکار افتتاحیه</th><th>اختلاف</th><th>نتیجه</th></tr></thead><tbody>
        {reconciliation.lines.map(line=><tr key={line.accountId}><td className="code">{line.accountCode}</td><td>{line.accountName}</td><td>{money(line.expectedDebit)}</td><td>{money(line.expectedCredit)}</td><td>{money(line.openingDebit)}</td><td>{money(line.openingCredit)}</td><td>{money(line.differenceDebit)} / {money(line.differenceCredit)}</td><td>{line.matched?"مطابق":"مغایرت"}</td></tr>)}
      </tbody></table></div>
      <div className="reconciliation-flags"><span>{reconciliation.matched?"✓ همه حساب‌ها تطبیق دارند":"! مغایرت حسابی وجود دارد"}</span><span>{reconciliation.isBalanced?"✓ سند متوازن است":"! سند نامتوازن است"}</span><span>{reconciliation.reconciled?"✓ چرخه افتتاحیه تأیید شده":"! تطبیق نهایی تأیید نشده"}</span></div>
    </div>}
  </section>;
}
