import {useQuery} from "@tanstack/react-query";
import {useNavigate} from "react-router-dom";
import {getPeriodClose} from "../endpoints/financial/periodClose_GET.schema";
import styles from "./period-close.module.css";
export default function PeriodClose(){
 const q=useQuery({queryKey:["period-close"],queryFn:getPeriodClose});
 const nav=useNavigate();
 if(q.isLoading)return <main className={styles.page} dir="rtl"><p>در حال اجرای کنترل‌های بستن دوره…</p></main>;
 if(q.error||!q.data)return <main className={styles.page} dir="rtl"><h1>آمادگی بستن دوره</h1><p className={styles.error}>نتیجه کنترل‌ها دریافت نشد. برای مشاهده داده واقعی، نشست معتبر لازم است؛ در این وضعیت بستن دوره تأیید نمی‌شود.</p><button onClick={()=>nav("/login")}>ورود به سامانه</button><button onClick={()=>nav("/modules")}>بازگشت به فهرست ماژول‌ها</button></main>;
 const d=q.data;
 const go=(c:any)=>{
  const ref=c.refs?.[0];
  if(c.id.includes("voucher")||c.id.includes("ledger"))nav(ref?"/vouchers?ref="+encodeURIComponent(String(ref)):"/vouchers");
  else if(c.id.includes("inventory"))nav("/inventory");
  else if(c.id.includes("bank")||c.id.includes("checks"))nav("/banks");
  else if(c.id.includes("party"))nav("/inventory");
  else nav("/modules");
 };
 return <main className={styles.page} dir="rtl">
  <header className={styles.header}><div><span>کنترل نهایی / دوره مالی {d.fiscalYear}</span><h1>آمادگی بستن دوره</h1><p>{d.message}</p></div><div className={d.readyToClose?styles.ready:styles.blocked}><b>{d.readyToClose?"✓ قابل بستن":"✕ دارای مانع"}</b><small>{d.readyToClose?"Ready to Close":"Blockers Found"}</small></div></header>
  <section className={styles.summary}><div><b>{d.blockers}</b><span>مانع بستن</span></div><div><b>{d.warnings}</b><span>هشدار</span></div><div><b>{d.totalChecks}</b><span>کنترل انجام‌شده</span></div></section>
  <section className={styles.list}>{d.checks.map(c=><article key={c.id} className={styles.card}><div><span className={styles.badge+" "+styles[c.status]}>{c.status==="pass"?"✓ سالم":c.status==="warning"?"⚠ هشدار":"✕ مانع"}</span><small>{c.category}</small></div><h2>{c.title}</h2><p>{c.message}</p>{(c.count!=null||c.value!=null)&&<footer>{c.count!=null&&<span>تعداد: <b>{c.count}</b></span>}{c.value!=null&&<span>فعلی: <b>{Math.round(c.value).toLocaleString("fa-IR")}</b></span>}{c.expected!=null&&<span>مقایسه: <b>{Math.round(c.expected).toLocaleString("fa-IR")}</b></span>}</footer>}{c.status!=="pass"&&<button className={styles.action} onClick={()=>go(c)}>{c.refs?.length?"مشاهده مورد و اصلاح ←":"رفتن به ماژول مرتبط ←"}</button>}</article>)}</section>
 </main>;
}