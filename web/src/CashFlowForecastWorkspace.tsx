import { useAuth } from "./auth/AuthContext";
import { useState, useEffect } from "react";
type Exposure={type:string;currencyCode:string;bucket:string;count:number;amount:string;status?:string};
type Bank={bankAccountId:string;bankName:string;accountTitle:string;currencyCode:string;statementDate:string|null;statementReference:string|null;closingBalance:string|null};
type Result={asOf:string;until:string;horizonDays:number;actualBankBalances:Bank[];invoiceExposure:Exposure[];treasuryInstrumentExposure:Exposure[];interpretation:string};
const fmt=(v:string|null)=>{if(v===null)return "—";const [a,b=""]=v.split(".");const tail=b.replace(/0+$/,"");return a.replace(/\B(?=(\d{3})+(?!\d))/g,"٬")+(tail?"٫"+tail:"");};
const bucketLabels:Record<string,string>={OVERDUE:"سررسیدگذشته",DUE_1_7:"۱ تا ۷ روز",DUE_8_30:"۸ تا ۳۰ روز",DUE_31_90:"۳۱ تا ۹۰ روز",DUE_91_PLUS:"بیش از ۹۰ روز"};
const typeLabels:Record<string,string>={SALE:"دریافتنی فروش",PURCHASE:"پرداختنی خرید",RECEIVED:"چک دریافتی",PAYABLE:"چک پرداختی"};
export default function CashFlowForecastWorkspace(){
 const [company,setCompany]=useState("");const { accessToken } = useAuth();
  const [token, setToken] = useState(accessToken);
  useEffect(() => setToken(accessToken), [accessToken]);const [asOf,setAsOf]=useState(new Date().toISOString().slice(0,10));const [days,setDays]=useState("90");
 const [data,setData]=useState<Result|null>(null);const [busy,setBusy]=useState(false);const [error,setError]=useState("");
 async function load(){setBusy(true);setError("");try{
  const url="/api/companies/"+encodeURIComponent(company.trim())+"/cash-flow-forecast?asOf="+encodeURIComponent(asOf)+"&horizonDays="+encodeURIComponent(days);
  const res=await fetch(url,{headers:{Accept:"application/json",Authorization:"Bearer "+token.trim()}});
  if(!res.ok){let msg="خطای سرویس (HTTP "+res.status+")";try{const p=await res.json();msg=p?.error??p?.title??msg;}catch{}throw new Error(msg);}
  setData(await res.json());
 }catch(e){setError(e instanceof Error?e.message:"دریافت گزارش ناموفق بود.");setData(null);}finally{setBusy(false);}}
 const render=(rows:Exposure[],title:string)=><section className="panel"><div className="panel-head"><div><h3>{title}</h3><p>تفکیک بر اساس نوع، ارز و بازه سررسید</p></div></div>{rows.length===0?<p className="account-footnote">موردی در بازه انتخابی یافت نشد.</p>:<div className="table-wrap"><table><thead><tr><th>نوع</th><th>ارز</th><th>بازه سررسید</th><th>وضعیت چک</th><th>تعداد</th><th>مبلغ</th></tr></thead><tbody>{rows.map((r,i)=><tr key={r.type+r.currencyCode+r.bucket+(r.status??"")+i}><td>{typeLabels[r.type]??r.type}</td><td>{r.currencyCode}</td><td>{bucketLabels[r.bucket]??r.bucket}</td><td>{r.status??"—"}</td><td>{r.count.toLocaleString("fa-IR")}</td><td>{fmt(r.amount)}</td></tr>)}</tbody></table></div>}</section>;
 return <section className="panel account-panel"><div className="panel-head"><div><h3>تحلیل سررسید و جریان وجوه</h3><p>مانده بانکی ثبت‌شده در کنار مطالبات و تعهدات سررسیددار</p></div><span className="tag">گزارش متصل به API</span></div>
  <div className="account-connection"><label>شناسه شرکت<input value={company} onChange={e=>{setCompany(e.target.value);setData(null);}} placeholder="UUID شرکت" dir="ltr"/></label><label>وضعیت ورود سازمانی<input type="password" value={token ? "فعال" : ""} onChange={e=>{setToken(e.target.value);setData(null);}} placeholder="از دکمه ورود سازمانی استفاده کنید" dir="ltr" autoComplete="off" readOnly/></label><label>تاریخ مبنا<input type="date" value={asOf} onChange={e=>{setAsOf(e.target.value);setData(null);}}/></label><label>افق گزارش<select value={days} onChange={e=>{setDays(e.target.value);setData(null);}}><option value="30">۳۰ روز</option><option value="60">۶۰ روز</option><option value="90">۹۰ روز</option><option value="180">۱۸۰ روز</option><option value="365">۳۶۵ روز</option></select></label><button className="primary-button" disabled={busy||!company.trim()||!token.trim()||!asOf} onClick={load}>{busy?"در حال دریافت…":"محاسبه گزارش"}</button></div>
  {error&&<div className="account-alert error" role="alert">{error}</div>}
  {data&&<><p className="account-security-note">{data.interpretation}</p><p className="account-footnote">بازه: {data.asOf} تا {data.until} · {data.horizonDays.toLocaleString("fa-IR")} روز</p>
   <section className="panel"><div className="panel-head"><div><h3>مانده واقعی بانکی</h3><p>آخرین صورت‌حساب واردشده تا تاریخ مبنا؛ نه موجودی لحظه‌ای بانک</p></div></div><div className="table-wrap"><table><thead><tr><th>بانک</th><th>حساب</th><th>ارز</th><th>تاریخ صورت‌حساب</th><th>مرجع</th><th>مانده</th></tr></thead><tbody>{data.actualBankBalances.map(b=><tr key={b.bankAccountId}><td>{b.bankName}</td><td>{b.accountTitle}</td><td>{b.currencyCode}</td><td>{b.statementDate??"فاقد صورت‌حساب"}</td><td>{b.statementReference??"—"}</td><td>{fmt(b.closingBalance)}</td></tr>)}</tbody></table></div></section>
   {render(data.invoiceExposure,"مطالبات و بدهی‌های فاکتوری")}{render(data.treasuryInstrumentExposure,"چک‌ها و اسناد خزانه")}
  </>}
 </section>;
}
