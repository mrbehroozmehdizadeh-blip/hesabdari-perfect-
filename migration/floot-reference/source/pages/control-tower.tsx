import {useQuery} from "@tanstack/react-query";
import {useNavigate} from "react-router-dom";
import {getFinancialControls} from "../endpoints/financial/controls_GET.schema";
import {getReconciliation} from "../endpoints/financial/reconciliation_GET.schema";
import styles from "./control-tower.module.css";
const money=(n:number)=>Math.round(n).toLocaleString("fa-IR")+" تومان";
export default function ControlTower(){
 const nav=useNavigate();
 const c=useQuery({queryKey:["tower-controls"],queryFn:getFinancialControls,staleTime:20000});
 const r=useQuery({queryKey:["tower-reconciliation"],queryFn:getReconciliation,staleTime:20000});
 if(c.isLoading||r.isLoading)return <main className={styles.page} dir="rtl"><h1>در حال ساخت تصویر کنترل مالی…</h1><p>داده‌های حسابداری، خزانه و مغایرت‌گیری در حال جمع‌آوری است.</p></main>;
 if(c.error||r.error||!c.data||!r.data||!Array.isArray((c.data as any).controls)||!Array.isArray((r.data as any).items))return <main className={styles.page} dir="rtl"><h1>مرکز کنترل مالی</h1><p className={styles.error}>{(c.data as any)?.error==="Not authenticated"||(r.data as any)?.error==="Not authenticated"?"نشست ورود معتبر نیست؛ برای مشاهده داده‌های مالی وارد سامانه شوید.":"دریافت داده‌های کنترل مالی ناموفق بود یا پاسخ سرویس ناقص است."}</p><a href="/login">ورود به سامانه</a></main>;
 const cd=c.data, rd=r.data;
 const serious=cd.controls.filter(x=>x.status==="fail");
 const warnings=cd.controls.filter(x=>x.status==="warning");
 const matched=rd.items.filter(x=>x.status==="pass").length;
 const total=rd.items.length;
 const priorities=[...serious,...warnings].slice(0,4);
 const health=Math.round((cd.score+rd.score)/2);
 return <main className={styles.page} dir="rtl">
  <header className={styles.header}><div><span>Financial Control Tower · نمای مدیریتی</span><h1>مرکز کنترل مالی</h1><p>یک تصویر واحد از سلامت دفاتر، نقدینگی، مغایرت‌ها و ریسک‌های عملیاتی.</p></div><div className={styles.health}><b>{health}</b><small>امتیاز سلامت</small></div></header>
  <section className={styles.kpis}>
   <div><small>سلامت کنترل‌ها</small><b>{cd.score}</b><span>{cd.status==="healthy"?"وضعیت مطلوب":cd.status==="warning"?"نیازمند توجه":"اقدام فوری"}</span></div>
   <div><small>تطبیق مالی</small><b>{rd.score}</b><span>{matched} از {total} موتور منطبق</span></div>
   <div><small>خطاهای مهم</small><b>{serious.length}</b><span>مورد نیازمند اقدام</span></div>
   <div><small>هشدارها</small><b>{warnings.length}</b><span>مورد نیازمند بررسی</span></div>
  </section>
  <section className={styles.grid}>
   <article className={styles.card}><div className={styles.head}><div><h2>۳ رویداد مهم امروز</h2><p>اولویت‌بندی بر اساس شدت کنترل</p></div></div>{priorities.length?priorities.slice(0,3).map(x=><button className={styles.event} key={x.id} onClick={()=>nav(x.id.includes("bank")||x.id.includes("checks")?"/banks":x.id.includes("inventory")?"/inventory":"/controls")}><span className={x.status==="fail"?styles.fail:styles.warn}>{x.status==="fail"?"✕":"⚠"}</span><div><b>{x.title}</b><small>{x.message}</small></div><i>›</i></button>):<div className={styles.empty}>کنترل بحرانی یا هشدار مهمی شناسایی نشد.</div>}</article>
   <article className={styles.card}><div className={styles.head}><div><h2>شاخص‌های کلیدی</h2><p>مبنای تصمیم‌گیری مدیر مالی</p></div></div><div className={styles.metrics}><div><span>مغایرت بانکی</span><b>{cd.controls.find(x=>x.id==="bank-reconciliation")?.count??0} مورد</b></div><div><span>موجودی منفی</span><b>{cd.controls.find(x=>x.id==="inventory-negative")?.count??0} مورد</b></div><div><span>چک باز</span><b>{cd.controls.find(x=>x.id==="checks-open")?.count??0} مورد</b></div><div><span>اسناد نهایی‌نشده</span><b>{cd.controls.find(x=>x.id==="vouchers-status")?.count??0} مورد</b></div></div></article>
   <article className={styles.cardWide}><div className={styles.head}><div><h2>نقشه سلامت مالی</h2><p>ترکیب کنترل داخلی و مغایرت‌گیری جامع</p></div><button onClick={()=>nav("/reconciliation")}>جزئیات مغایرت‌گیری ←</button></div><div className={styles.bars}>{rd.items.map(x=><div key={x.id}><span>{x.title}</span><div><i className={x.status==="pass"?styles.barPass:x.status==="warning"?styles.barWarn:styles.barFail} style={{width:x.status==="pass"?"100%":"62%"}}/></div><b>{x.status==="pass"?"منطبق":x.status==="warning"?"بررسی":"مغایرت"}</b></div>)}</div></article>
  </section>
 </main>;
}
