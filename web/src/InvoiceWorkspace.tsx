import { useAuth } from "./auth/AuthContext";
import { useState, useEffect } from "react";

type Partner={id:string;code:string;name:string;type:string;isActive:boolean};
type Invoice={id:string;type:string;number:string;invoiceDate:string;dueDate:string;currencyCode:string;grandTotal:string;partnerId:string;partnerCode:string;partnerName:string;settledAmount:string;outstandingAmount:string;description:string};
type Aging={type:string;currencyCode:string;bucket:string;count:number;overdueCount:number;outstandingAmount:string};
const fmt=(v:string)=>{const [a,b=""]=v.split(".");const tail=b.replace(/0+$/,"");return a.replace(/\B(?=(\d{3})+(?!\d))/g,"٬")+(tail?"٫"+tail:"");};
const bucketLabel=(v:string)=>({NOT_DUE:"سررسیدنشده",DAYS_01_30:"۱ تا ۳۰ روز",DAYS_31_60:"۳۱ تا ۶۰ روز",DAYS_61_90:"۶۱ تا ۹۰ روز",DAYS_90_PLUS:"بیش از ۹۰ روز"}[v]??v);
export default function InvoiceWorkspace(){
 const [company,setCompany]=useState("");const { accessToken } = useAuth();
  const [token, setToken] = useState(accessToken);
  useEffect(() => setToken(accessToken), [accessToken]);
 const [partners,setPartners]=useState<Partner[]>([]);const [invoices,setInvoices]=useState<Invoice[]>([]);const [aging,setAging]=useState<Aging[]>([]);
 const [type,setType]=useState("SALE");const [partnerId,setPartnerId]=useState("");const [number,setNumber]=useState("");
 const [invoiceDate,setInvoiceDate]=useState(new Date().toISOString().slice(0,10));const [dueDate,setDueDate]=useState(new Date(Date.now()+30*86400000).toISOString().slice(0,10));
 const [currency,setCurrency]=useState("IRR");const [description,setDescription]=useState("");
 const [item,setItem]=useState("");const [quantity,setQuantity]=useState("1");const [unitPrice,setUnitPrice]=useState("");const [discount,setDiscount]=useState("0");const [taxRate,setTaxRate]=useState("0");
 const [selected,setSelected]=useState("");const [settlementAmount,setSettlementAmount]=useState("");const [settlementDate,setSettlementDate]=useState(new Date().toISOString().slice(0,10));const [reference,setReference]=useState("");
 const [asOf,setAsOf]=useState(new Date().toISOString().slice(0,10));const [busy,setBusy]=useState(false);const [error,setError]=useState("");const [notice,setNotice]=useState("");
 const base="/api/companies/"+encodeURIComponent(company.trim());
 async function request(path:string,init:RequestInit={}){const h=new Headers(init.headers);h.set("Accept","application/json");h.set("Authorization","Bearer "+token.trim());if(init.body)h.set("Content-Type","application/json");const res=await fetch(path,{...init,headers:h});if(!res.ok){let msg="خطای سرویس (HTTP "+res.status+")";try{const p=await res.json();msg=p?.error??p?.title??msg;}catch{}throw new Error(msg);}return res.status===204?null:res.json();}
 async function run(task:()=>Promise<void>){setBusy(true);setError("");setNotice("");try{await task();}catch(e){setError(e instanceof Error?e.message:"عملیات ناموفق بود.");}finally{setBusy(false);}}
 async function load(){await run(async()=>{const [p,i,a]=await Promise.all([request(base+"/partners/"),request(base+"/invoices/"),request(base+"/invoices/aging?asOf="+encodeURIComponent(asOf))]);setPartners(Array.isArray(p)?p:[]);setInvoices(Array.isArray(i)?i:[]);setAging(a?.groups??[]);});}
 async function refresh(){const [i,a]=await Promise.all([request(base+"/invoices/"),request(base+"/invoices/aging?asOf="+encodeURIComponent(asOf))]);setInvoices(Array.isArray(i)?i:[]);setAging(a?.groups??[]);}
 async function createInvoice(){if(!partnerId||!number.trim()||!item.trim()||!unitPrice.trim())throw new Error("طرف حساب، شماره فاکتور، شرح ردیف و قیمت واحد الزامی است.");await request(base+"/invoices/",{method:"POST",body:JSON.stringify({type,partnerId,number,invoiceDate,dueDate,currencyCode:currency,description,lines:[{description:item,quantity,unitPrice,discountAmount:discount,taxRate}]})});setNumber("");setItem("");setUnitPrice("");setNotice("فاکتور ثبت شد؛ هنوز سند حسابداری قطعی ایجاد نشده است.");await refresh();}
 async function settle(){if(!selected||!settlementAmount.trim())throw new Error("فاکتور و مبلغ تسویه را انتخاب کنید.");await request(base+"/invoices/"+selected+"/settlements",{method:"POST",body:JSON.stringify({settlementDate,amount:settlementAmount,reference,description:""})});setSettlementAmount("");setReference("");setNotice("دریافت/پرداخت ثبت شد و مانده فاکتور به‌روزرسانی شد.");await refresh();}
 async function loadAging(){await run(async()=>{const a=await request(base+"/invoices/aging?asOf="+encodeURIComponent(asOf));setAging(a?.groups??[]);});}
 const eligible=partners.filter(p=>p.isActive&&(p.type===(type==="SALE"?"CUSTOMER":"SUPPLIER")||p.type==="BOTH"));
 const selectedInvoice=invoices.find(i=>i.id===selected);
 return <section className="panel account-panel invoice-workspace">
  <div className="panel-head"><div><h3>فاکتورهای فروش و خرید، تسویه و مطالبات</h3><p>ثبت فاکتور، دریافت/پرداخت مرحله‌ای و گزارش سنی مانده‌ها</p></div><span className="tag">متصل به API</span></div>
  <div className="account-connection"><label>شناسه شرکت<input value={company} onChange={e=>{setCompany(e.target.value);setPartners([]);setInvoices([]);setAging([]);}} placeholder="UUID شرکت" dir="ltr"/></label><label>وضعیت ورود سازمانی<input type="password" value={token ? "فعال" : ""} onChange={e=>{setToken(e.target.value);setPartners([]);setInvoices([]);setAging([]);}} placeholder="از دکمه ورود سازمانی استفاده کنید" dir="ltr" autoComplete="off" readOnly/></label><button className="primary-button" disabled={busy||!company.trim()||!token.trim()} onClick={load}>{busy?"در حال دریافت…":"بارگذاری فاکتورها و طرف‌حساب‌ها"}</button></div>
  <p className="account-security-note">مبالغ به‌صورت اعشاری دقیق نگهداری می‌شوند؛ تسویه بیش از مانده با کنترل هم‌زمانی در پایگاه داده رد می‌شود. گزارش سنی به تفکیک ارز است. این مرحله فاکتور و تسویه را ثبت می‌کند اما سند حسابداری یا پرداخت بانکی خودکار ایجاد نمی‌کند.</p>
  {error&&<div className="account-alert error" role="alert">{error}</div>}{notice&&<div className="account-alert success" role="status">{notice}</div>}
  <section className="invoice-section"><h4>۱. ثبت فاکتور فروش یا خرید</h4>
   <div className="account-form-grid">
    <label>نوع فاکتور<select value={type} onChange={e=>{setType(e.target.value);setPartnerId("");}}><option value="SALE">فروش</option><option value="PURCHASE">خرید</option></select></label>
    <label>طرف حساب<select value={partnerId} onChange={e=>setPartnerId(e.target.value)}><option value="">انتخاب طرف حساب</option>{eligible.map(p=><option key={p.id} value={p.id}>{p.code} · {p.name}</option>)}</select></label>
    <label>شماره فاکتور<input value={number} onChange={e=>setNumber(e.target.value)} maxLength={60}/></label>
    <label>ارز<input value={currency} onChange={e=>setCurrency(e.target.value.toUpperCase())} maxLength={3}/></label>
    <label>تاریخ فاکتور<input type="date" value={invoiceDate} onChange={e=>setInvoiceDate(e.target.value)}/></label>
    <label>سررسید<input type="date" value={dueDate} onChange={e=>setDueDate(e.target.value)}/></label>
    <label>شرح ردیف<input value={item} onChange={e=>setItem(e.target.value)} maxLength={300}/></label>
    <label>تعداد<input inputMode="decimal" value={quantity} onChange={e=>setQuantity(e.target.value)}/></label>
    <label>قیمت واحد<input inputMode="decimal" value={unitPrice} onChange={e=>setUnitPrice(e.target.value)}/></label>
    <label>تخفیف ردیف<input inputMode="decimal" value={discount} onChange={e=>setDiscount(e.target.value)}/></label>
    <label>نرخ مالیات (%)<input inputMode="decimal" value={taxRate} onChange={e=>setTaxRate(e.target.value)}/></label>
    <label>توضیحات<input value={description} onChange={e=>setDescription(e.target.value)} maxLength={500}/></label>
   </div>
   <div className="invoice-actions"><button className="primary-button" disabled={busy||!company.trim()||!token.trim()||!partnerId||!number.trim()||!item.trim()||!unitPrice.trim()||dueDate<invoiceDate} onClick={()=>run(createInvoice)}>ثبت فاکتور</button></div>
  </section>
  <section className="invoice-section"><h4>۲. ثبت دریافت از مشتری یا پرداخت به تأمین‌کننده</h4>
   <div className="account-form-grid">
    <label className="wide-field">فاکتور باز<select value={selected} onChange={e=>setSelected(e.target.value)}><option value="">انتخاب فاکتور</option>{invoices.filter(i=>Number(i.outstandingAmount)>0).map(i=><option key={i.id} value={i.id}>{i.number} · {i.partnerName} · مانده {fmt(i.outstandingAmount)} {i.currencyCode}</option>)}</select></label>
    <label>مبلغ تسویه<input inputMode="decimal" value={settlementAmount} onChange={e=>setSettlementAmount(e.target.value)}/></label>
    <label>تاریخ تسویه<input type="date" value={settlementDate} onChange={e=>setSettlementDate(e.target.value)}/></label>
    <label>شماره پیگیری / مرجع<input value={reference} onChange={e=>setReference(e.target.value)} maxLength={120}/></label>
   </div>
   {selectedInvoice&&<p className="invoice-balance-note">مانده فعلی: <strong>{fmt(selectedInvoice.outstandingAmount)} {selectedInvoice.currencyCode}</strong> · {selectedInvoice.type==="SALE"?"دریافت از مشتری":"پرداخت به تأمین‌کننده"}</p>}
   <div className="invoice-actions"><button className="primary-button" disabled={busy||!selected||!settlementAmount.trim()} onClick={()=>run(settle)}>ثبت تسویه</button></div>
  </section>
  <section className="invoice-section"><div className="invoice-section-head"><div><h4>۳. گزارش سنی مطالبات و بدهی‌ها</h4><p>مانده فاکتورهای باز در تاریخ مبنا</p></div><label>تاریخ مبنا<input type="date" value={asOf} onChange={e=>setAsOf(e.target.value)}/></label><button className="secondary-button" disabled={busy||!company.trim()||!token.trim()} onClick={loadAging}>به‌روزرسانی</button></div>
   {aging.length>0?<div className="table-wrap"><table><thead><tr><th>نوع</th><th>ارز</th><th>گروه سنی</th><th>تعداد فاکتور</th><th>تعداد سررسیدگذشته</th><th>مانده</th></tr></thead><tbody>{aging.map((a,n)=><tr key={n}><td>{a.type==="SALE"?"مطالبات فروش":"بدهی خرید"}</td><td>{a.currencyCode}</td><td>{bucketLabel(a.bucket)}</td><td>{a.count}</td><td>{a.overdueCount}</td><td>{fmt(a.outstandingAmount)}</td></tr>)}</tbody></table></div>:<p className="invoice-empty">برای تاریخ مبنا، مانده باز ثبت‌شده‌ای وجود ندارد یا گزارش هنوز بارگذاری نشده است.</p>}
  </section>
  <section className="invoice-section"><h4>فهرست فاکتورها</h4><div className="table-wrap"><table><thead><tr><th>نوع</th><th>شماره</th><th>طرف حساب</th><th>تاریخ</th><th>سررسید</th><th>مبلغ کل</th><th>تسویه‌شده</th><th>مانده</th><th>ارز</th></tr></thead><tbody>{invoices.map(i=><tr key={i.id}><td>{i.type==="SALE"?"فروش":"خرید"}</td><td>{i.number}</td><td>{i.partnerName}</td><td>{i.invoiceDate}</td><td>{i.dueDate}</td><td>{fmt(i.grandTotal)}</td><td>{fmt(i.settledAmount)}</td><td>{fmt(i.outstandingAmount)}</td><td>{i.currencyCode}</td></tr>)}</tbody></table></div></section>
 </section>;
}
