import { useAuth } from "./auth/AuthContext";
import { useState, useEffect } from "react";

type FiscalPeriod = { id:string; code:string; startsOn:string; endsOn:string; status:string };
type TrialRow = { accountId:string; code:string; name:string; normalBalance:string; debit:string; credit:string; debitBalance:string; creditBalance:string };
type TrialBalance = { fiscalPeriodId:string; periodCode:string; periodStatus:string; rows:TrialRow[]; debitTotal:string; creditTotal:string; isBalanced:boolean };
type ActivityRow = { entryDate:string; entryNumber:string; journalId:string; journalLineId:string; debit:string; credit:string; description:string; postedAt:string; runningDebitNet:string };
type Activity = { accountId:string; fiscalPeriodId:string|null; fromDate:string|null; toDate:string|null; page:number; pageSize:number; totalRows:number; hasMore:boolean; rows:ActivityRow[] };
const money=(value:string)=>{
 const negative=value.startsWith("-");
 const unsigned=negative?value.slice(1):value;
 const [whole,fraction=""]=unsigned.split(".");
 const wholeText=new Intl.NumberFormat("fa-IR").format(BigInt(whole||"0"));
 const decimals=fraction.replace(/0+$/,"").replace(/[0-9]/g,d=>"۰۱۲۳۴۵۶۷۸۹"[Number(d)]);
 return (negative?"−":"")+wholeText+(decimals?"٫"+decimals:"");
};
const dateLabel=(value:string)=>new Date(value+"T00:00:00").toLocaleDateString("fa-IR");

export default function LedgerWorkspace(){
 const [companyId,setCompanyId]=useState("");
 const { accessToken } = useAuth();
  const [token, setToken] = useState(accessToken);
  useEffect(() => setToken(accessToken), [accessToken]);
 const [periods,setPeriods]=useState<FiscalPeriod[]>([]);
 const [periodId,setPeriodId]=useState("");
 const [trial,setTrial]=useState<TrialBalance|null>(null);
 const [selectedAccountId,setSelectedAccountId]=useState("");
 const [activity,setActivity]=useState<Activity|null>(null);
 const [fromDate,setFromDate]=useState("");
 const [toDate,setToDate]=useState("");
 const [page,setPage]=useState(1);
 const [loading,setLoading]=useState(false);
 const [error,setError]=useState("");
 const [notice,setNotice]=useState("");
 const configured=Boolean(companyId.trim()&&token.trim());

 async function request(path:string){
  const response=await fetch(path,{headers:{Accept:"application/json",Authorization:"Bearer "+token.trim()}});
  if(!response.ok){
   let message="خطای سرویس (HTTP "+response.status+")";
   try{const body=await response.json();message=body?.error??body?.title??Object.values(body?.errors??{}).flat().join(" ")??message;}catch{}
   throw new Error(message);
  }
  return response.json();
 }
 async function loadPeriods(){
  if(!configured)return;
  setLoading(true);setError("");setNotice("");
  try{
   const rows=await request("/api/companies/"+encodeURIComponent(companyId.trim())+"/fiscal-periods/");
   const list:Array<FiscalPeriod>=Array.isArray(rows)?rows:[];
   setPeriods(list);
   const selected=periodId||list.find(x=>x.status==="OPEN")?.id||list[0]?.id||"";
   setPeriodId(selected);
   if(selected)await loadTrialBalance(selected);
   else{setTrial(null);setActivity(null);setNotice("دوره مالی برای این شرکت تعریف نشده است.");}
  }catch(e){setError(e instanceof Error?e.message:"دریافت دوره‌های مالی ناموفق بود.");setPeriods([]);setTrial(null);setActivity(null);}
  finally{setLoading(false);}
 }
 async function loadTrialBalance(id=periodId){
  if(!configured||!id)return;
  setLoading(true);setError("");setNotice("");
  try{
   const result=await request("/api/companies/"+encodeURIComponent(companyId.trim())+"/ledger/trial-balance?fiscalPeriodId="+encodeURIComponent(id)) as TrialBalance;
   setTrial(result);setPeriodId(id);setSelectedAccountId("");setActivity(null);setPage(1);
   setNotice("تراز آزمایشی از دفتر کل ثبت‌شده دریافت شد.");
  }catch(e){setError(e instanceof Error?e.message:"دریافت تراز آزمایشی ناموفق بود.");setTrial(null);}
  finally{setLoading(false);}
 }
 async function loadActivity(accountId=selectedAccountId,nextPage=1){
  if(!configured||!periodId||!accountId)return;
  setLoading(true);setError("");
  try{
   const params=new URLSearchParams({fiscalPeriodId:periodId,page:String(nextPage),pageSize:"50"});
   if(fromDate)params.set("fromDate",fromDate);
   if(toDate)params.set("toDate",toDate);
   const result=await request("/api/companies/"+encodeURIComponent(companyId.trim())+"/ledger/accounts/"+encodeURIComponent(accountId)+"/activity?"+params.toString()) as Activity;
   setActivity(result);setSelectedAccountId(accountId);setPage(nextPage);
  }catch(e){setError(e instanceof Error?e.message:"دریافت گردش حساب ناموفق بود.");setActivity(null);}
  finally{setLoading(false);}
 }
 function connectChanged(){
  setPeriods([]);setTrial(null);setActivity(null);setPeriodId("");setSelectedAccountId("");setError("");setNotice("");setPage(1);
 }
 return <section className="panel account-panel ledger-workspace">
  <div className="panel-head"><div><h3>دفتر کل و تراز آزمایشی</h3><p>گزارش بر مبنای سطرهای قطعی دفتر کل؛ اسناد پیش‌نویس و تأییدنشده در این گزارش وارد نمی‌شوند.</p></div><span className="tag">متصل به API</span></div>
  <div className="ledger-toolbar">
   <label>شناسه شرکت<input value={companyId} onChange={e=>{setCompanyId(e.target.value);connectChanged();}} placeholder="UUID شرکت" dir="ltr"/></label>
   <label>وضعیت ورود سازمانی<input type="password" value={token ? "فعال" : ""} onChange={e= readOnly>{setToken(e.target.value);connectChanged();}} placeholder="از دکمه ورود سازمانی استفاده کنید" dir="ltr" autoComplete="off"/></label>
   <button className="primary-button" disabled={!configured||loading} onClick={loadPeriods}>دریافت دوره‌ها و تراز</button>
  </div>
  <p className="account-security-note">توکن فقط در حافظه همین صفحه نگهداری می‌شود. مشاهده دفتر کل نیازمند مجوز LEDGER_READ است.</p>
  {error&&<div className="account-alert error" role="alert">{error}</div>}
  {notice&&<div className="account-alert success" role="status">{notice}</div>}
  {periods.length>0&&<div className="ledger-filters">
   <label>دوره مالی<select value={periodId} onChange={e=>{setPeriodId(e.target.value);void loadTrialBalance(e.target.value);}} disabled={loading}>{periods.map(p=><option key={p.id} value={p.id}>{p.code} · {dateLabel(p.startsOn)} تا {dateLabel(p.endsOn)} · {p.status}</option>)}</select></label>
   <div className="account-footnote">وضعیت دوره: {periods.find(p=>p.id===periodId)?.status??"—"}</div>
   <button className="secondary-button" disabled={!configured||loading||!periodId} onClick={()=>void loadTrialBalance()}>به‌روزرسانی تراز</button>
  </div>}
  {trial&&<>
   <div className="ledger-summary">
    <article><small>جمع بدهکار</small><strong>{money(trial.debitTotal)} ریال</strong></article>
    <article><small>جمع بستانکار</small><strong>{money(trial.creditTotal)} ریال</strong></article>
    <article><small>وضعیت تراز · {trial.periodCode}</small><strong>{trial.isBalanced?"متوازن":"نامتوازن"}</strong></article>
   </div>
   {!trial.isBalanced&&<div className="ledger-state bad">جمع بدهکار و بستانکار دفتر کل برابر نیست؛ پیش از بستن دوره، اختلاف باید بررسی شود.</div>}
   {trial.isBalanced&&<div className="ledger-state good">جمع گردش بدهکار و بستانکار دفتر کل برابر است.</div>}
   <section className="ledger-section">
    <h4>تراز حساب‌های قابل ثبت</h4>
    {trial.rows.length===0?<p className="account-footnote">برای این دوره، حساب قابل ثبت یا گردش دفتر کل وجود ندارد.</p>:
     <div className="table-wrap"><table className="ledger-table"><thead><tr><th>کد حساب</th><th>عنوان حساب</th><th>ماهیت</th><th>گردش بدهکار</th><th>گردش بستانکار</th><th>مانده بدهکار</th><th>مانده بستانکار</th><th>گردش حساب</th></tr></thead>
      <tbody>{trial.rows.map(row=><tr key={row.accountId} className={selectedAccountId===row.accountId?"selected-account":""}><td className="code">{row.code}</td><td>{row.name}</td><td>{row.normalBalance==="DEBIT"?"بدهکار":"بستانکار"}</td><td>{money(row.debit)}</td><td>{money(row.credit)}</td><td>{money(row.debitBalance)}</td><td>{money(row.creditBalance)}</td><td><button className="ledger-row-button" disabled={loading} onClick={()=>void loadActivity(row.accountId,1)}>مشاهده گردش</button></td></tr>)}</tbody>
     </table></div>}
   </section>
  </>}
  {selectedAccountId&&<section className="ledger-section">
   <h4>گردش حساب انتخاب‌شده</h4>
   <div className="ledger-filters">
    <label>از تاریخ<input type="date" value={fromDate} onChange={e=>setFromDate(e.target.value)}/></label>
    <label>تا تاریخ<input type="date" value={toDate} onChange={e=>setToDate(e.target.value)}/></label>
    <button className="secondary-button" disabled={loading} onClick={()=>void loadActivity(selectedAccountId,1)}>اعمال بازه</button>
   </div>
   {activity&&<>
    <p className="account-footnote">تعداد کل سطرها: {activity.totalRows.toLocaleString("fa-IR")} · صفحه {activity.page.toLocaleString("fa-IR")}</p>
    {activity.rows.length===0?<p className="account-footnote">در بازه انتخاب‌شده گردش ثبت‌شده‌ای وجود ندارد.</p>:
     <div className="table-wrap"><table className="ledger-table"><thead><tr><th>تاریخ</th><th>شماره سند</th><th>شرح</th><th>بدهکار</th><th>بستانکار</th><th>مانده خالص تجمعی</th></tr></thead><tbody>
      {activity.rows.map(row=><tr key={row.journalLineId}><td>{dateLabel(row.entryDate)}</td><td>{row.entryNumber}</td><td>{row.description||"—"}</td><td>{money(row.debit)}</td><td>{money(row.credit)}</td><td>{money(row.runningDebitNet)} {row.runningDebitNet.startsWith("-")?"(خالص بستانکار)":"(خالص بدهکار)"}</td></tr>)}
     </tbody></table></div>}
    <div className="ledger-pagination"><button className="secondary-button" disabled={loading||page<=1} onClick={()=>void loadActivity(selectedAccountId,page-1)}>صفحه قبل</button><span>صفحه {page.toLocaleString("fa-IR")} · {activity.totalRows.toLocaleString("fa-IR")} سطر</span><button className="secondary-button" disabled={loading||!activity.hasMore} onClick={()=>void loadActivity(selectedAccountId,page+1)}>صفحه بعد</button></div>
   </>}
  </section>}
 </section>;
}
