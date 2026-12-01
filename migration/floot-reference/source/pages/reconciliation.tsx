import {useQuery} from "@tanstack/react-query";
import {useNavigate} from "react-router-dom";
import {getReconciliation} from "../endpoints/financial/reconciliation_GET.schema";
import styles from "./reconciliation.module.css";
const money=(n:number)=>n.toLocaleString("fa-IR")+" تومان";
export default function Reconciliation(){
 const q=useQuery({queryKey:["reconciliation"],queryFn:getReconciliation});
 const nav=useNavigate();
 if(q.isLoading)return <main className={styles.page} dir="rtl"><h1>مرکز مغایرت‌گیری جامع</h1><p>در حال تطبیق اطلاعات…</p></main>;
 if(q.error||!q.data)return <main className={styles.page} dir="rtl"><h1>مرکز مغایرت‌گیری جامع</h1><p className={styles.error}>نتیجه مغایرت‌گیری دریافت نشد. بدون نشست معتبر، هیچ وضعیت تطبیقی تأییدشده محسوب نمی‌شود.</p><button onClick={()=>nav("/login")}>ورود به سامانه</button><button onClick={()=>nav("/modules")}>بازگشت به فهرست ماژول‌ها</button></main>;
 const d=q.data;
 const go=(x:any)=>{if(x.id==="bank"||x.id==="checks")nav("/banks");else if(x.id==="inventory")nav("/inventory");else if(x.id.includes("receiv")||x.id.includes("pay"))nav("/inventory");else nav("/modules");};
 return <main className={styles.page} dir="rtl">
  <header className={styles.header}><div><span>Reconciliation Engine · تطبیق هوشمند داده‌های مالی</span><h1>مرکز مغایرت‌گیری جامع</h1><p>یک موتور واحد برای کشف اختلاف بین عملیات، اسناد و دفتر کل.</p></div><div className={styles.score}><b>{d.score}</b><small>امتیاز تطبیق</small></div></header>
  <section className={styles.summary}><div><b>{d.summary.fail}</b><span>مغایرت جدی</span></div><div><b>{d.summary.warning}</b><span>نیازمند بررسی</span></div><div><b>{d.summary.pass}</b><span>منطبق</span></div><div><b>{d.summary.total}</b><span>موتورهای کنترل</span></div></section>
  <section className={styles.grid}>{d.items.map(x=><article className={styles.card} key={x.id}>
   <div className={styles.top}><span className={styles.badge+" "+styles[x.status]}>{x.status==="pass"?"✓ منطبق":x.status==="warning"?"⚠ بررسی":"✕ مغایرت"}</span><small>{x.category}</small></div>
   <h2>{x.title}</h2><p>{x.message}</p>
   {x.configured&&<div className={styles.numbers}><div><small>عملیات</small><b>{money(x.current)}</b></div><div><small>دفتر/مبنای مقایسه</small><b>{money(x.expected)}</b></div><div><small>اختلاف</small><b>{money(x.difference)}</b></div></div>}
   {!x.configured&&<div className={styles.notReady}>این کنترل هنوز داده کافی یا تطبیق عملیاتی کامل ندارد؛ وضعیت آن تأییدشده محسوب نمی‌شود.</div>}
   {x.status!=="pass"&&<button onClick={()=>go(x)}>مشاهده و پیگیری ←</button>}
  </article>)}</section>
 </main>;
}