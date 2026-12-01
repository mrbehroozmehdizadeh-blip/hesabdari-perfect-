import { useEffect, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { useLocation, useNavigate } from "react-router-dom";
import { Button } from "../components/Button";
import { ThemeModeSwitch } from "../components/ThemeModeSwitch";
import { useAuth } from "../helpers/useAuth";
import { MenuCustomizer, DEFAULT_MENU_PREFS, loadMenuPrefs, applyMenuPrefs, MenuPrefs } from "../components/MenuCustomizer";
import { getDashboard } from "../endpoints/financial/dashboard_GET.schema";
import styles from "./_index.module.css";
import ContextHelp from "../components/ContextHelp";

export default function IndexPage() {
  const navigate = useNavigate();
  const {authState, logout} = useAuth();
  const location = useLocation();
  const [active, setActive] = useState("داشبورد");
  const [period, setPeriod] = useState("شش ماه اخیر");
  const [menuPrefs, setMenuPrefs] = useState<MenuPrefs>(DEFAULT_MENU_PREFS);
  useEffect(() => { const saved=loadMenuPrefs(); setMenuPrefs(saved); applyMenuPrefs(saved); }, []);
  useEffect(() => {
    const current: Record<string,string> = {"/":"داشبورد","/modules":"ماژول‌های مالی","/control-tower":"مرکز کنترل مدیریتی","/controls":"مرکز کنترل مالی","/reconciliation":"مغایرت‌گیری جامع","/period-close":"آمادگی بستن دوره","/tax":"مالیات و ارزش افزوده","/cost":"بهای تمام‌شده","/budget":"بودجه و نقدینگی","/accounts":"حساب‌ها","/vouchers":"ثبت سند","/journal":"دفتر روزنامه","/trial-balance":"تراز آزمایشی","/reports":"گزارش‌ها","/academy":"آموزش حسابداری","/banks":"خزانه","/inventory":"موجودی","/fixed-assets":"دارایی‌ها","/payroll":"حقوق و دستمزد","/production":"تولید و برنامه‌ریزی","/import-export":"واردات و صادرات","/harvey":"Harvey مالی","/demo-scenario":"سناریوی تست"};
    setActive(current[location.pathname] ?? "داشبورد");
  }, [location.pathname]);
  const {data,isFetching,error}=useQuery({queryKey:["financial-dashboard"],queryFn:()=>getDashboard(),staleTime:30000});
  const totals = data?.kpis ?? {assets:"—", receivable:"—", payable:"—", profit:"—"};
  const flow = (data?.cashFlow ?? []).slice(period==="ماه اخیر"?-1:period==="سه ماه اخیر"?-3:0);
  const maxFlow = Math.max(1, ...flow.flatMap(x => [x.inflow, x.outflow]));
  return <main className={styles.app} dir="rtl" style={{fontSize:menuPrefs.fontSize}}>
    <aside className={styles.sidebar} data-side={menuPrefs.sidebar} style={{"--menu-accent":menuPrefs.accent} as React.CSSProperties}>
      <div className={styles.brand}><div className={styles.logo}>س</div><div><strong>سامانه مالی و جامع هوشمند</strong><span>FINANCIAL COMMAND CENTER</span></div></div>
      <div className={styles.company}><span>{data?.company?.name ?? "شرکت مالی"}</span><b>سال مالی {data?.company?.fiscalYear?.toLocaleString("fa-IR") ?? "—"}</b></div>
      <nav className={menuPrefs.density==="compact"?styles.compactNav:""} style={{gap:menuPrefs.density==="spacious"?8:menuPrefs.density==="compact"?2:4}}>{menuPrefs.items.filter(([label])=>!menuPrefs.hidden.includes(label)).sort((a,b)=>Number(menuPrefs.favorites.includes(b[0]))-Number(menuPrefs.favorites.includes(a[0]))).map(([label,icon])=><button key={label} className={active===label?styles.navActive:styles.navItem} onClick={()=>{
      const routes:Record<string,string>={"ماژول‌های مالی":"/modules","مرکز کنترل مدیریتی":"/control-tower","مرکز کنترل مالی":"/controls","مغایرت‌گیری جامع":"/reconciliation","آمادگی بستن دوره":"/period-close","مالیات و ارزش افزوده":"/tax","بهای تمام‌شده":"/cost","بودجه و نقدینگی":"/budget","حساب‌ها":"/accounts","ثبت سند":"/vouchers","دفتر روزنامه":"/journal","گزارش‌ها":"/reports","آموزش حسابداری":"/academy","خزانه":"/banks","موجودی":"/inventory","دارایی‌ها":"/fixed-assets","حقوق و دستمزد":"/payroll","تولید و برنامه‌ریزی":"/production","واردات و صادرات":"/import-export","تحلیل حرفه‌ای":"/trial-balance","Harvey مالی":"/harvey","سناریوی تست":"/demo-scenario","پروژه نمونه":"/demo-scenario"};
        const route=label==="داشبورد"?"/":routes[label];
        if(route) navigate(route);
        else navigate("/modules");
      }}><i>{icon}</i><span>{label}</span>{label==="گزارش‌ها"&&<em>۴</em>}</button>)}</nav>
      <div className={styles.sideBottom}><div className={styles.aiBadge}><span>✦</span><div><b>دستیار هوشمند</b><small>آماده تحلیل اسناد مالی</small></div></div><div className={styles.user}><div className={styles.avatar}>ک</div><div><b>کاربر سامانه</b><small>نقش و مجوز از تنظیمات حساب</small></div></div></div>
    </aside>
    <section className={styles.main}>
      <header className={styles.header}><div><p className={styles.eyebrow}>کنترل مالی / {active}</p><h1>{active}</h1><small className={styles.live}>{isFetching?"در حال همگام‌سازی…":data?"● داده واقعی دریافت شد":error?"نیازمند نشست معتبر":"در انتظار دریافت داده"}</small></div><div className={styles.headerActions}><ContextHelp/><Button onClick={()=>navigate("/vouchers")}>＋ ثبت سند جدید</Button><MenuCustomizer prefs={menuPrefs} onChange={setMenuPrefs}/><ThemeModeSwitch />{authState.type === "authenticated" ? <Button variant="secondary" onClick={async()=>{try{await logout();}catch(error){console.error("Logout failed",error)}navigate("/login")}}>خروج / تغییر کاربر</Button> : <Button variant="secondary" onClick={()=>navigate("/login")}>ورود به سامانه</Button>}</div></header>
      <section role="note" style={{marginTop:16,padding:"11px 14px",border:"1px solid var(--border)",borderRight:"3px solid var(--primary)",borderRadius:10,background:"var(--card)",fontSize:11,lineHeight:1.9}}>
        <strong>محیط پیش‌نمایش سامانه</strong>
        <span style={{display:"block",color:"var(--muted-foreground)"}}>این نسخه برای مشاهده و ارزیابی رابط کاربری است و هنوز به هسته اصلی ‎.NET در مخزن GitHub متصل نشده است. ارقام و عملیات این محیط را مبنای ثبت یا تصمیم مالی واقعی قرار ندهید.</span>
      </section>
      {error && <section role="status" style={{marginTop:12,padding:"12px 14px",border:"1px solid var(--border)",borderRadius:10,background:"var(--card)",display:"flex",justifyContent:"space-between",alignItems:"center",gap:12,flexWrap:"wrap"}}><div><strong>نمایش آزمایشی — اتصال داده مالی برقرار نیست</strong><p style={{margin:"5px 0 0",fontSize:12,color:"var(--muted-foreground)"}}>برای حفاظت از اطلاعات، سرویس مالی بدون نشست معتبر داده واقعی یا عملیات ثبت را ارائه نمی‌کند. منوها برای مرور صفحات در دسترس‌اند.</p></div><Button variant="secondary" onClick={()=>navigate("/login")}>ورود به سامانه</Button></section>}
      <div className={styles.toolbar}><div className={styles.periods}>{["ماه اخیر","سه ماه اخیر","شش ماه اخیر"].map(x=><button key={x} className={period===x?styles.periodActive:styles.period} onClick={()=>setPeriod(x)}>{x}</button>)}</div><span>{isFetching?"در حال دریافت اطلاعات واقعی…":"بر اساس داده‌های ثبت‌شده"}</span></div>
      <div className={styles.kpis}>
        <Kpi title="جمع دارایی‌ها" value={totals.assets} unit="واحد پول ثبت‌شده" note="مانده گردش ثبت‌شده" />
        <Kpi title="مطالبات از مشتریان" value={totals.receivable} unit="واحد پول ثبت‌شده" note="حساب‌های با کد ۱۱۰۳" />
        <Kpi title="بدهی به تأمین‌کنندگان" value={totals.payable} unit="واحد پول ثبت‌شده" note="حساب‌های با کد ۲۱۰۱" negative />
        <Kpi title="سود/زیان محاسباتی" value={totals.profit} unit="واحد پول ثبت‌شده" note="درآمد منهای هزینه ثبت‌شده" />
      </div>
      <div className={styles.grid}>
        <section className={styles.cardWide}><div className={styles.cardHead}><div><h2>جریان مالی</h2><p>ورودی و خروجی ثبت‌شده خزانه · {period}</p></div><span className={styles.legend}><i/> دریافتی <i/> پرداختی</span></div>{flow.length===0||flow.every(x=>x.inflow===0&&x.outflow===0)?<div className={styles.chart}><p>برای این بازه هنوز تراکنش خزانه‌ای ثبت نشده است.</p></div>:<div className={styles.chart} style={{display:"flex",alignItems:"flex-end",justifyContent:"space-around",gap:12,paddingTop:18}}>{flow.map(x=><div key={x.month} style={{display:"flex",flex:1,height:"100%",alignItems:"flex-end",justifyContent:"center",gap:4,position:"relative",paddingBottom:28}}><div title={`دریافتی: ${x.inflow.toLocaleString("fa-IR")}`} style={{height:`${Math.max(x.inflow?3:0,x.inflow/maxFlow*78)}%`,width:"35%",background:"var(--primary)",borderRadius:"4px 4px 0 0"}}/><div title={`پرداختی: ${x.outflow.toLocaleString("fa-IR")}`} style={{height:`${Math.max(x.outflow?3:0,x.outflow/maxFlow*78)}%`,width:"35%",background:"var(--info)",borderRadius:"4px 4px 0 0"}}/><span style={{position:"absolute",bottom:0,fontSize:10,color:"var(--muted-foreground)"}}>{x.month}</span></div>)}</div>}</section>
        <section className={styles.card}><div className={styles.cardHead}><div><h2>اقدام سریع</h2><p>عملیات پرتکرار</p></div><span className={styles.kebab}>•••</span></div><div className={styles.quickGrid}>{["ثبت سند","دریافت وجه","پرداخت وجه","تعریف حساب"].map((x,i)=><Button key={x} variant="secondary" className={styles.quick} onClick={()=>navigate(x==="تعریف حساب"?"/accounts":x==="ثبت سند"?"/vouchers":"/banks")}>{["＋","↓","↑","◎"][i]} {x}</Button>)}</div><button className={styles.aiPrompt} style={{border:0,width:"100%",textAlign:"right",cursor:"pointer",color:"inherit"}} onClick={()=>navigate("/harvey")}><span>✦</span><div><b>Harvey مالی</b><p>برای تحلیل مالی و بررسی اسناد به دستیار هوشمند بروید.</p></div></button></section>
        <section className={styles.cardWide}><div className={styles.cardHead}><div><h2>آخرین اسناد حسابداری</h2><p>داده واقعی ذخیره‌شده در فضای ابری</p></div><Button variant="ghost" onClick={()=>navigate("/vouchers")}>مشاهده همه ←</Button></div><div className={styles.table}><div className={styles.row+" "+styles.tableHead}><span>شماره</span><span>تاریخ</span><span>شرح</span><span>بدهکار</span><span>بستانکار</span><span>وضعیت</span></div>{(data?.vouchers ?? []).map(v=><div className={styles.row} key={v.no}><span className={styles.mono}>{v.no}</span><span>{v.date}</span><strong>{v.desc}</strong><span>{v.debit}</span><span>{v.credit}</span><b className={v.status==="قطعی"?styles.ok:styles.wait}>{v.status}</b></div>)}</div></section>
        <section className={styles.card}><div className={styles.cardHead}><div><h2>وضعیت داده‌های مالی</h2><p>مواردی که واقعاً از سرویس داشبورد قابل تأییدند</p></div></div><div className={styles.checks}><Check title="اسناد اخیر" value={`${data?.vouchers?.length ?? 0} سند`} ok={!!data&&(data.vouchers?.length ?? 0)>0}/><Check title="حساب‌های فعال" value={`${data?.accounts?.length ?? 0} حساب`} ok={!!data&&(data.accounts?.length ?? 0)>0}/><Check title="تراکنش خزانه" value={`${flow.filter(x=>x.inflow+x.outflow>0).length} ماه دارای گردش`} ok={flow.some(x=>x.inflow+x.outflow>0)}/><Check title="کنترل‌های کامل بانکی" value="در صفحه مغایرت‌گیری بررسی شود" warn/></div></section>
      </div>
    </section>
  </main>;
}
function Kpi({title,value,unit,note,negative}:{title:string,value:string,unit:string,note:string,negative?:boolean}){return <div className={styles.kpi}><div className={styles.kpiTop}><span>{title}</span></div><strong>{value}</strong><small>{unit} · {note}</small></div>}
function Check({title,value,ok,warn}:{title:string,value:string,ok?:boolean,warn?:boolean}){return <div className={styles.check}><span className={ok?styles.dotOk:warn?styles.dotWarn:styles.dot}></span><div><b>{title}</b><small>{value}</small></div></div>}
