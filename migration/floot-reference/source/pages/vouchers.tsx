import { useEffect, useMemo, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useNavigate } from "react-router-dom";
import { Button } from "../components/Button";
import { Input } from "../components/Input";
import { Textarea } from "../components/Textarea";
import { getDashboard } from "../endpoints/financial/dashboard_GET.schema";
import { postVoucher } from "../endpoints/financial/voucher_POST.schema";
import { suggestVoucher } from "../endpoints/financial/voucher_suggest_POST.schema";
import styles from "./vouchers.module.css";
import {loadMenuPrefs} from "../components/MenuCustomizer";
import {formatFinancialDate,financialDateToIso} from "../helpers/financialDate";

type Line = { accountId: string; debit: number; credit: number; description?: string };

export default function VouchersPage() {
  const navigate = useNavigate();
  const qc = useQueryClient();
  const { data } = useQuery({ queryKey: ["financial-dashboard"], queryFn: () => getDashboard() });
  const [mode, setMode] = useState<"manual" | "smart">("manual");
  const [description, setDescription] = useState("");
  const [calendar,setCalendar] = useState<"jalali"|"gregorian">(() => loadMenuPrefs().calendar);
  const toFinancialDate = (value: string | Date) => formatFinancialDate(value,calendar);
  const [date, setDate] = useState(() => toFinancialDate(new Date()));
  useEffect(() => { const sync=()=>{const next=loadMenuPrefs().calendar;setCalendar(next);setDate(current=>{try{return formatFinancialDate(financialDateToIso(current),next)}catch{return current}})};window.addEventListener("financial-prefs-changed",sync);return ()=>window.removeEventListener("financial-prefs-changed",sync); }, []);
  const [lines, setLines] = useState<Line[]>([{ accountId: "", debit: 0, credit: 0 }, { accountId: "", debit: 0, credit: 0 }]);
  const [smartText, setSmartText] = useState("");
  const [smartExplanation, setSmartExplanation] = useState("");
  const [smartBusy, setSmartBusy] = useState(false);
  const [message, setMessage] = useState("");
  const allAccounts = [...(data?.accounts ?? [])].sort((a:any,b:any)=>String(a.code).localeCompare(String(b.code),"en"));
  const accounts = allAccounts.filter((a:any)=>Number(a.accountLevel)>=2 && !allAccounts.some((x:any)=>String(x.parentId)===String(a.id)));
  const natureOf=(id:string)=>{const a:any=accounts.find(x=>String(x.id)===String(id));return a?.accountType==="asset"||a?.accountType==="expense"?"debit":a?.accountType?"credit":null};
  const [correction,setCorrection]=useState(false);
  const levelName=(n:number)=>n===0?"کل":n===1?"معین":"تفصیلی "+(n-1);
  const totals = useMemo(() => ({
    debit: lines.reduce((s, l) => s + l.debit, 0),
    credit: lines.reduce((s, l) => s + l.credit, 0),
  }), [lines]);
  const balanced = Math.abs(totals.debit - totals.credit) < 0.005 && totals.debit > 0;

  const update = (i: number, k: keyof Line, v: string) => setLines(ls => ls.map((l, n) =>
    n === i ? { ...l, [k]: k === "accountId" ? v : Number(v.replace(/,/g, "")) || 0 } : l
  ));

  async function save() {
    setMessage("");
    try {
      const r = await postVoucher({ description, voucherDate: date, correction, lines });
      setMessage(`سند ${r.voucherNo} با موفقیت ثبت شد.`);
      setLines([{ accountId: "", debit: 0, credit: 0 }, { accountId: "", debit: 0, credit: 0 }]);
      setDescription("");
      qc.invalidateQueries({ queryKey: ["financial-dashboard"] });
      qc.invalidateQueries({ queryKey: ["trial-balance"] });
      qc.invalidateQueries({ queryKey: ["financial-journal"] });
    } catch (e) {
      setMessage(e instanceof Error ? e.message : "ثبت سند ناموفق بود");
    }
  }

  async function buildSmartVoucher() {
    setMessage("");
    setSmartExplanation("");
    setSmartBusy(true);
    try {
      const r = await suggestVoucher({ text: smartText });
      setDescription(r.description);
      setDate(/^\d{4}-\d{2}-\d{2}$/.test(r.voucherDate) ? toFinancialDate(r.voucherDate) : r.voucherDate);
      setLines(r.lines.map(l => ({
        accountId: l.accountId ?? "",
        debit: l.debit,
        credit: l.credit,
        description: l.description ?? "",
      })));
      setSmartExplanation(r.explanation + (r.needsReview ? " — این پیش‌نویس قبل از ثبت باید بررسی شود." : ""));
      setMessage(r.needsReview ? "پیش‌نویس هوشمند ساخته شد؛ قبل از ثبت آن را بررسی کنید." : "پیش‌نویس هوشمند آماده ثبت است.");
      setMode("manual");
    } catch (e) {
      setMessage(e instanceof Error ? e.message : "ساخت سند هوشمند ناموفق بود");
    } finally {
      setSmartBusy(false);
    }
  }

  return <main className={styles.page} dir="rtl">
    <header>
      <div><span>حسابداری / اسناد</span><h1>ثبت سند حسابداری</h1><p>ثبت دستی یا ساخت پیش‌نویس با دستیار هوشمند</p></div>
      <Button variant="secondary" onClick={() => navigate(-1)}>بازگشت</Button>
    </header>

    <section className={styles.card}>
      <div className={styles.modeBar}>
        <button className={mode === "manual" ? styles.modeActive : styles.mode} onClick={() => setMode("manual")}>✎ ثبت دستی</button>
        <button className={mode === "smart" ? styles.modeActive : styles.mode} onClick={() => setMode("smart")}>✦ سند هوشمند</button>
      </div>

      {mode === "smart" ? <div className={styles.smartBox}>
        <h2>ساخت سند با هوش مصنوعی</h2>
        <p>رویداد مالی را به زبان طبیعی بنویسید؛ سیستم حساب‌های موجود را بررسی کرده و یک پیش‌نویس قابل ویرایش می‌سازد.</p>
        <Textarea value={smartText} onChange={e => setSmartText(e.target.value)} placeholder="مثلاً: امروز ۸۰ میلیون تومان تجهیزات پزشکی خریدیم؛ ۳۰ میلیون نقد پرداخت شد و ۵۰ میلیون نسیه است." />
        <div className={styles.smartActions}><Button disabled={smartBusy || smartText.trim().length < 3} onClick={buildSmartVoucher}>{smartBusy ? "در حال تحلیل..." : "ساخت پیش‌نویس سند"}</Button></div>
        <small>هوش مصنوعی سند را مستقیماً ثبت نمی‌کند؛ ابتدا پیش‌نویس را می‌سازد تا شما کنترل و تأیید کنید.</small>
      </div> : <>
        <div className={styles.meta}>
          <label>تاریخ سند<Input inputMode="numeric" value={date} onChange={e => setDate(e.target.value.replace(/[^0-9۰-۹/\\-]/g, ""))} placeholder="۱۴۰۵/۰۷/۰۷" /><small className={styles.dateHint}>{calendar==="jalali"?"تقویم شمسی — نمونه: ۱۴۰۵/۰۷/۰۷":"تقویم میلادی — نمونه: 2026-11-02"}</small></label>
          <label className={styles.grow}>شرح سند<Textarea value={description} onChange={e => setDescription(e.target.value)} placeholder="مثلاً خرید تجهیزات پزشکی از شرکت..." /></label>
          <div><small>نوع ثبت</small><div><Button variant={correction?"primary":"secondary"} onClick={()=>setCorrection(v=>!v)}>{correction?"✓ سند اصلاحی / معکوس":"سند عادی"}</Button></div><small>{correction?"سند اصلاحی مشخص شده است؛ صحت بدهکار و بستانکار را بر اساس رویداد اصلاحی کنترل کنید.":"ماهیت طبیعی حساب راهنماست؛ هر حساب بسته به رویداد می‌تواند بدهکار یا بستانکار شود. هر ردیف فقط یک سمت و سند باید متوازن باشد."}</small></div>
        </div>
        {smartExplanation && <div className={styles.smartNote}>✦ {smartExplanation}</div>}
        <div className={styles.toolbar}><strong>آرتیکل‌های سند</strong><Button variant="ghost" onClick={() => setLines(ls => [...ls, { accountId: "", debit: 0, credit: 0 }])}>＋ افزودن ردیف</Button></div>
        <div className={styles.table}>
          <div className={styles.head}><span>حساب</span><span>شرح</span><span>بدهکار</span><span>بستانکار</span><span></span></div>
          {lines.map((l, i) => <div className={styles.row} key={i}>
            <select value={l.accountId} onChange={e => update(i, "accountId", e.target.value)}><option value="">انتخاب حساب</option>{accounts.map((a:any) => <option key={a.id} value={a.id}>{a.code} — {a.name} ({levelName(a.accountLevel)})</option>)}</select>
            <Input value={l.description ?? ""} onChange={e => setLines(ls => ls.map((x, n) => n === i ? { ...x, description: e.target.value } : x))} placeholder="شرح ردیف" />
            <Input type="number" disabled={l.credit>0} value={l.debit || ""} onChange={e => update(i, "debit", e.target.value)} placeholder="۰" />
            <Input type="number" disabled={l.debit>0} value={l.credit || ""} onChange={e => update(i, "credit", e.target.value)} placeholder="۰" />
            <button onClick={() => setLines(ls => ls.length > 2 ? ls.filter((_, n) => n !== i) : ls)}>×</button>
          </div>)}
        </div>
        <div className={styles.total}><span>جمع بدهکار: <b>{totals.debit.toLocaleString("fa-IR")}</b></span><span>جمع بستانکار: <b>{totals.credit.toLocaleString("fa-IR")}</b></span><strong className={balanced ? styles.good : styles.bad}>{balanced ? "✓ سند متوازن است" : "⚠ سند هنوز متوازن نیست"}</strong></div>
        <div className={styles.actions}><Button variant="secondary" onClick={() => navigate(-1)}>انصراف</Button><Button disabled={!balanced || !description || lines.some(l => !l.accountId)} onClick={save}>ثبت قطعی سند</Button></div>
      </>}
      {message && <div className={styles.message}>{message}</div>}
    </section>
  </main>;
}
  128