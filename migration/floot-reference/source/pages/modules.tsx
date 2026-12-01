import { useEffect, useMemo, useState } from "react";
import { Button } from "../components/Button";
import styles from "./modules.module.css";
type Module={id:string;title:string;group:string;desc:string;core?:boolean};
const MODULES:Module[]=[
{id:"financial",title:"حسابداری مالی",group:"هسته مالی",desc:"دفتر کل، معین، تفصیلی، اسناد، دفاتر و صورت‌های مالی",core:true},
{id:"treasury",title:"خزانه و نقدینگی",group:"هسته مالی",desc:"بانک، صندوق، دریافت، پرداخت، چک و مغایرت بانکی",core:true},
{id:"reports",title:"گزارش‌گیری و تحلیل",group:"مدیریت",desc:"تراز آزمایشی، گزارش‌ساز و تحلیل‌های مدیریتی",core:true},
{id:"industrial",title:"حسابداری صنعتی و بهای تمام‌شده",group:"صنعت و تولید",desc:"مواد، دستمزد، سربار، مراکز هزینه و بهای محصول"},
{id:"production",title:"تولید و برنامه‌ریزی",group:"صنعت و تولید",desc:"فرآیند تولید، سفارش ساخت، مصرف مواد و محصول نهایی"},
{id:"inventory",title:"انبار و لجستیک",group:"عملیات",desc:"مواد اولیه، کالای تجاری، محصول، تجهیزات و گردش موجودی"},
{id:"commerce",title:"بازرگانی و فروش",group:"عملیات",desc:"خرید، فروش، مشتریان و تأمین‌کنندگان"},
{id:"import-export",title:"واردات و صادرات",group:"بین‌الملل",desc:"خرید خارجی، حمل، بیمه، گمرک، ترخیص و صادرات"},
{id:"multi-currency",title:"چندارزی",group:"بین‌الملل",desc:"ارزهای متعدد، نرخ‌ها، تسعیر و سود و زیان ارزی"},
{id:"inflation",title:"حسابداری تورمی",group:"تحلیل",desc:"شاخص‌ها، تعدیلات تورمی و گزارش‌های مقایسه‌ای"},
{id:"fixed-assets",title:"دارایی ثابت و تجهیزات",group:"عملیات",desc:"ثبت، استهلاک، انتقال، تجدید ارزیابی و فروش دارایی"},
{id:"payroll",title:"حقوق و دستمزد",group:"منابع انسانی",desc:"حقوق، مزایا، کسورات، بیمه و مالیات حقوق"},
{id:"tax",title:"مالیات و ارزش افزوده",group:"مالی و قانونی",desc:"مالیات، ارزش افزوده و کنترل تکالیف"},
{id:"projects",title:"پروژه و پیمانکاری",group:"مدیریت",desc:"قرارداد، صورت‌وضعیت، پیشرفت و بهای پروژه"},
{id:"holding",title:"هلدینگ و تلفیق",group:"سازمانی",desc:"شرکت‌های تابعه، معاملات درون‌گروهی و تلفیق"},
{id:"investment",title:"سرمایه‌گذاری و بورس",group:"سرمایه‌گذاری",desc:"پرتفوی، معاملات، سود سهام و ارزش‌گذاری"},
{id:"audit",title:"حسابرسی و کنترل داخلی",group:"کنترل",desc:"ردیابی، کنترل‌ها، مغایرت و کاربرگ حسابرسی"},
{id:"budget",title:"بودجه و برنامه‌ریزی",group:"مدیریت",desc:"بودجه، سناریو، انحرافات و پیش‌بینی نقدینگی"},
{id:"ai",title:"دستیار هوشمند مالی",group:"هوش مصنوعی",desc:"تحلیل اسناد، پیشنهاد سند و Agentهای مالی"}
,{id:"test-scenario",title:"سناریوی تست",group:"کنترل کیفیت",desc:"اجرای داده‌های آزمایشی، آزمون یکپارچه ماژول‌ها و گزارش قبول/رد؛ قابل غیرفعال‌سازی پس از نهایی‌سازی"}
];
const KEY="financial-enabled-modules-v2";
export default function ModulesPage(){
 const core=useMemo(()=>new Set(MODULES.filter(m=>m.core).map(m=>m.id)),[]);
 const defaultEnabled=useMemo(()=>new Set([...MODULES.filter(m=>m.core).map(m=>m.id),"test-scenario"]),[]);
 const [enabled,setEnabled]=useState<Set<string>>(defaultEnabled);
 useEffect(()=>{try{const saved=localStorage.getItem(KEY);if(saved!==null){const x=JSON.parse(saved);if(Array.isArray(x))setEnabled(new Set([...core,...x.filter((id):id is string=>typeof id==="string"&&MODULES.some(m=>m.id===id))]));return}const old=JSON.parse(localStorage.getItem("financial-enabled-modules-v1")||"[]");const migrated=new Set([...defaultEnabled,...(Array.isArray(old)?old.filter((id):id is string=>typeof id==="string"&&MODULES.some(m=>m.id===id)):[])]);localStorage.setItem(KEY,JSON.stringify([...migrated]));setEnabled(migrated)}catch{setEnabled(defaultEnabled)}},[core,defaultEnabled]);
 const toggle=(id:string)=>{if(core.has(id))return;setEnabled(s=>{const n=new Set(s);n.has(id)?n.delete(id):n.add(id);try{localStorage.setItem(KEY,JSON.stringify([...n]));if(id==="test-scenario"){const menuKey="financial-menu-preferences-v1",p=JSON.parse(localStorage.getItem(menuKey)||"{}");const hidden=Array.isArray(p.hidden)?p.hidden:[];const nextHidden=n.has(id)?hidden.filter((x:string)=>x!=="سناریوی تست"):[...new Set([...hidden,"سناریوی تست"])];localStorage.setItem(menuKey,JSON.stringify({...p,hidden:nextHidden}))}}catch{}return n})};
 const groups=[...new Set(MODULES.map(m=>m.group))];
 return <main className={styles.page} dir="rtl"><header className={styles.header}><div><span>پیکربندی سیستم</span><h1>ماژول‌های مالی</h1><p>قابلیت‌های موردنیاز سازمان را فعال کنید؛ هسته مالی همیشه فعال است.</p></div><div className={styles.summary}><b>{enabled.size}</b><small>ماژول فعال</small></div></header>{groups.map(g=><section className={styles.group} key={g}><h2>{g}</h2><div className={styles.grid}>{MODULES.filter(m=>m.group===g).map(m=><article className={styles.card+" "+(enabled.has(m.id)?styles.on:"")} key={m.id}><div className={styles.icon}>{m.core?"●":"◇"}</div><div className={styles.body}><div className={styles.titleRow}><h3>{m.title}</h3><span>{enabled.has(m.id)?"فعال":"غیرفعال"}</span></div><p>{m.desc}</p><Button disabled={!!m.core} variant={enabled.has(m.id)?"secondary":"primary"} onClick={()=>toggle(m.id)}>{m.core?"هسته سیستم":(enabled.has(m.id)?"غیرفعال کردن":"فعال کردن")}</Button></div></article>)}</div></section>)}</main>
}