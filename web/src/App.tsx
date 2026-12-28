import { useAuth } from "./auth/AuthContext";
import { useEffect, useState } from "react";
import AccountsWorkspace from "./AccountsWorkspace";
import JournalWorkspace from "./JournalWorkspace";
import JournalApprovalInbox from "./JournalApprovalInbox";
import YearEndClosingWorkspace from "./YearEndClosingWorkspace";
import LedgerWorkspace from "./LedgerWorkspace";
import BankReconciliationWorkspace from "./BankReconciliationWorkspace";
import BankRulesWorkspace from "./BankRulesWorkspace";
import CashPositionWorkspace from "./CashPositionWorkspace";
import CashFlowForecastWorkspace from "./CashFlowForecastWorkspace";
import TreasuryInvoiceAllocationWorkspace from "./TreasuryInvoiceAllocationWorkspace";
import BusinessPartnerTreasuryWorkspace from "./BusinessPartnerTreasuryWorkspace";
import InvoiceWorkspace from "./InvoiceWorkspace";
import SourceDocumentJournalWorkspace from "./SourceDocumentJournalWorkspace";
import InventoryWorkspace from "./InventoryWorkspace";
import InventoryTraceabilityWorkspace from "./InventoryTraceabilityWorkspace";
import FixedAssetsWorkspace from "./FixedAssetsWorkspace";
import BudgetWorkspace from "./BudgetWorkspace";
import CostAccountingWorkspace from "./CostAccountingWorkspace";
import ProductionWorkspace from "./ProductionWorkspace";
import ProductionQualityMaintenanceWorkspace from "./ProductionQualityMaintenanceWorkspace";
import PayrollWorkspace from "./PayrollWorkspace";
import HrDevelopmentWorkspace from "./HrDevelopmentWorkspace";
import MembershipWorkspace from "./MembershipWorkspace";
import AnalyticsWorkspace from "./AnalyticsWorkspace";

type ModuleKey = "overview" | "accounts" | "journals" | "ledger" | "treasury" | "inventory" | "production" | "reports" | "audit" | "yearEnd" | "approvals" | "bank" | "bankRules" | "cashPosition" | "cashFlow" | "treasuryAllocations" | "partnersTreasury" | "invoices" | "sourceJournals" | "fixedAssets" | "budgets" | "costAccounting" | "production" | "payroll" | "hrDevelopment" | "memberships";
const modules: { key: ModuleKey; label: string; icon: string; status: string }[] = [
  { key: "overview", label: "نمای کلی", icon: "◫", status: "نمایش" },
  { key: "accounts", label: "کدینگ حساب‌ها", icon: "▤", status: "متصل به API" },
  { key: "journals", label: "ثبت اسناد حسابداری", icon: "▧", status: "متصل به API" },
  { key: "approvals", label: "کارتابل تأیید اسناد", icon: "✓", status: "متصل به API" },
  { key: "yearEnd", label: "بستن سال و افتتاحیه", icon: "◷", status: "متصل به API" },
  { key: "ledger", label: "دفتر کل و تراز آزمایشی", icon: "▥", status: "متصل به API" },
  { key: "bank", label: "خزانه و مغایرت‌گیری بانکی", icon: "⇄", status: "متصل به API" },
  { key: "bankRules", label: "قواعد دسته‌بندی بانکی", icon: "⌘", status: "متصل به API" },
  { key: "cashPosition", label: "وضعیت نقدینگی", icon: "◉", status: "متصل به API" },
  { key: "cashFlow", label: "سررسید و جریان وجوه", icon: "↗", status: "متصل به API" },
  { key: "treasuryAllocations", label: "تخصیص چک به فاکتور", icon: "⇄", status: "متصل به API" },
  { key: "partnersTreasury", label: "طرف حساب‌ها و چک‌ها", icon: "◈", status: "متصل به API" },
  { key: "invoices", label: "فاکتور و مطالبات", icon: "▣", status: "متصل به API" },
  { key: "sourceJournals", label: "اتصال اسناد به حسابداری", icon: "⇢", status: "متصل به API" },
  { key: "inventory", label: "انبار و کالا", icon: "▦", status: "متصل به API" },
  { key: "fixedAssets", label: "دارایی‌های ثابت", icon: "▣", status: "متصل به API" },
  { key: "budgets", label: "بودجه و کنترل انحراف", icon: "▤", status: "متصل به API" },
  { key: "costAccounting", label: "مراکز هزینه و تخصیص سربار", icon: "◉", status: "متصل به API" },
  { key: "production", label: "برنامه‌ریزی تولید", icon: "⚙", status: "عملیاتی و متصل به حسابداری" },
  { key: "payroll", label: "حقوق و دستمزد", icon: "٪", status: "متصل به API" },
  { key: "hrDevelopment", label: "آموزش و ارزیابی کارکنان", icon: "♧", status: "متصل به API" },
  { key: "memberships", label: "مدیریت کاربران و دسترسی", icon: "♙", status: "متصل به API" },
  { key: "reports", label: "گزارش‌های مدیریتی", icon: "▥", status: "در دست توسعه" },
  { key: "audit", label: "حسابرسی و کنترل داخلی", icon: "✓", status: "در دست توسعه" },
];
const money = (n: number) => new Intl.NumberFormat("fa-IR").format(n) + " ریال";

export default function App() {
  const [active, setActive] = useState<ModuleKey>("overview");
  const [showInfo, setShowInfo] = useState(false);
  const [apiStatus, setApiStatus] = useState<"checking" | "connected" | "unavailable">("checking");
  const [databaseStatus, setDatabaseStatus] = useState<"checking" | "connected" | "unavailable">("checking");
  const { status: authStatus, accessToken, displayName, authorityConfigured, manualTokenAllowed, error: authError, setManualToken, signIn, signOut } = useAuth();
  const [manualTokenDraft, setManualTokenDraft] = useState("");
  useEffect(() => {
    let active = true;
    fetch("/health", { headers: { Accept: "text/plain" } })
      .then(response => {
        if (!response.ok) throw new Error("API health endpoint unavailable");
        if (active) setApiStatus("connected");
      })
      .catch(() => { if (active) setApiStatus("unavailable"); });

    fetch("/health/db", { headers: { Accept: "application/json" } })
      .then(response => {
        if (!response.ok) throw new Error("Database health endpoint unavailable");
        return response.json();
      })
      .then(payload => {
        if (active && payload?.status === "connected") setDatabaseStatus("connected");
        else if (active) setDatabaseStatus("unavailable");
      })
      .catch(() => { if (active) setDatabaseStatus("unavailable"); });
    return () => { active = false; };
  }, []);
  useEffect(() => { setActive("overview"); }, [accessToken]);
  const selected = modules.find(m => m.key === active)!;
  const hasWorkspaceAccess = authStatus === "authenticated";
  return <div className="app" dir="rtl">
    <aside className="sidebar">
      <div className="brand"><div className="brand-mark">س</div><div><strong>سامانه مالی</strong><small>و جامع هوشمند</small></div></div>
      <div className="side-caption">فضای کاری</div>
      <nav>{modules.map(m => <button key={m.key} className={active === m.key ? "nav-item active" : "nav-item"} onClick={() => setActive(m.key)}><span className="nav-icon">{m.icon}</span><span>{m.label}</span>{m.key !== "overview" && m.key !== "accounts" && <i />}</button>)}</nav>
      <div className="sidebar-bottom"><span className="live-dot" /> پیش‌نمایش رابط کاربری <small>وضعیت API: {apiStatus === "connected" ? "در دسترس" : apiStatus === "checking" ? "در حال بررسی" : "غیردر‌دسترس"} · پایگاه داده: {databaseStatus === "connected" ? "متصل" : databaseStatus === "checking" ? "در حال بررسی" : "غیرمتصل"}</small></div>
    </aside>
    <main className="main">
      <header className="topbar"><div><div className="breadcrumb">سامانه مالی <span>/</span> {selected.label}</div><h1>{active === "overview" ? "داشبورد مدیریت مالی" : selected.label}</h1></div><div className="top-actions"><span className={`api-status ${apiStatus}`}>API: {apiStatus === "checking" ? "در حال بررسی" : apiStatus === "connected" ? "در دسترس" : "غیردر‌دسترس"}</span><span className={`api-status ${databaseStatus}`}>PostgreSQL: {databaseStatus === "checking" ? "در حال بررسی" : databaseStatus === "connected" ? "متصل" : "غیرمتصل"}</span>{authorityConfigured ? (authStatus === "authenticated" ? <><span className="period">کاربر: {displayName || "واردشده"}</span><button className="help" onClick={() => void signOut()}>خروج امن</button></> : <button className="help" onClick={() => void signIn()} disabled={authStatus === "loading"}>{authStatus === "loading" ? "در حال بررسی نشست…" : "ورود سازمانی"}</button>) : manualTokenAllowed ? (authStatus === "authenticated" ? <><span className="period">نشست توسعه فعال</span><button className="help" onClick={() => { setManualToken(""); setManualTokenDraft(""); }}>پاک‌کردن نشست</button></> : <><input className="auth-token-input" type="password" value={manualTokenDraft} onChange={e => setManualTokenDraft(e.target.value)} placeholder="توکن توسعه صادرشده" aria-label="توکن توسعه" autoComplete="off" dir="ltr"/><button className="help" onClick={() => setManualToken(manualTokenDraft)} disabled={!manualTokenDraft.trim()}>اتصال توسعه</button></>) : <span className="period">{authorityConfigured ? "ورود سازمانی لازم است" : "بدون نشست کاربری"}</span>}<span className="period">دوره مالی: نمونه ۱۴۰۵</span><button className="help" onClick={() => setShowInfo(!showInfo)}>راهنمای وضعیت</button></div></header>
      {authError && <div className="info-banner" role="alert">{authError}</div>}{authorityConfigured && authStatus !== "authenticated" && authStatus !== "loading" && <div className="info-banner" role="status">برای دسترسی به عملیات سازمانی، ابتدا با ارائه‌دهنده هویت سازمان وارد شوید. توکن دسترسی پس از ورود فقط در حافظه برنامه نگهداری می‌شود.</div>}{showInfo && <div className="info-banner"><strong>شفافیت نسخه نمایشی:</strong> ارقام داشبورد و نمودارها نمونه نمایشی‌اند. در GitHub Pages اتصال backend وجود ندارد؛ در اجرای Docker، دو نشانگر مستقل سلامت API و اتصال PostgreSQL را آزمایش می‌کنند. فضاهای کاری دارای برچسب «متصل به API» در اجرای Docker با توکن معتبر به سرویس مربوط متصل می‌شوند؛ قابلیت‌های هر بخش و محدودیت‌های اتصال بین‌ماژولی در همان صفحه توضیح داده شده است. ارقام داشبورد همچنان نمونه‌اند.</div>}
      {active === "overview" && <><section className="welcome"><div><span className="eyebrow">نمای مدیریتی یکپارچه</span><h2>تصویر روشن‌تری از وضعیت مالی سازمان</h2><p>زیرساخت یکپارچه حسابداری، عملیات و تحلیل مدیریتی در حال ساخت است.</p></div><div className="welcome-symbol">₪</div></section>
        <section className="metrics">
          <article className="metric"><span>دارایی‌ها</span><strong>{money(128450000000)}</strong><small>عدد نمونه نمایشی</small></article>
          <article className="metric"><span>بدهی‌ها</span><strong>{money(42600000000)}</strong><small>عدد نمونه نمایشی</small></article>
          <article className="metric"><span>حقوق مالکانه</span><strong>{money(85850000000)}</strong><small>عدد نمونه نمایشی</small></article>
          <article className="metric"><span>اسناد در انتظار</span><strong>۱۲</strong><small>شمارنده نمایشی</small></article>
        </section>
        <section className="content-grid"><article className="panel chart-panel"><div className="panel-head"><div><h3>روند نمونه درآمد و هزینه</h3><p>نمایش گرافیکی آزمایشی</p></div><span className="tag">۶ ماه اخیر</span></div><div className="chart"><div className="y-labels"><span>۱۰۰</span><span>۷۵</span><span>۵۰</span><span>۲۵</span><span>۰</span></div><div className="bars">{[["فروردین",48,28],["اردیبهشت",62,34],["خرداد",55,30],["تیر",78,43],["مرداد",68,39],["شهریور",88,48]].map(([month,a,b])=><div className="bar-group" key={String(month)}><div className="bar-pair"><i style={{height:a+"%"}}/><i style={{height:b+"%"}}/></div><small>{month}</small></div>)}</div></div><div className="legend"><span><i/> درآمد</span><span><i/> هزینه</span></div></article>
        <article className="panel"><div className="panel-head"><div><h3>وضعیت اجزای سامانه</h3><p>بر اساس مرحله توسعه</p></div></div><div className="module-list">{modules.slice(1).map(m=><button key={m.key} onClick={()=>setActive(m.key)}><span className="module-symbol">{m.icon}</span><span>{m.label}</span><small>{m.status}</small></button>)}</div></article></section>
        <section className="panel lower-panel"><div className="panel-head"><div><h3>اصول طراحی هسته مالی</h3><p>قواعدی که در ساخت سامانه رعایت می‌شوند</p></div></div><div className="principles"><span>محاسبات دقیق Decimal</span><span>دفترکل قابل ممیزی</span><span>تفکیک شرکت‌ها و دسترسی‌ها</span><span>تأیید انسانی عملیات حساس</span></div></section>
      </>}
      {active !== "overview" && !hasWorkspaceAccess && <section className="panel coming" role="status"><div className="coming-icon">🔒</div><h2>ورود برای دسترسی به فضای کاری لازم است</h2><p>{authStatus === "loading" ? "در حال بررسی نشست ورود سازمانی هستیم." : authorityConfigured ? "برای مشاهده و اجرای عملیات این بخش، ابتدا از طریق ارائه‌دهنده هویت سازمانی وارد شوید." : manualTokenAllowed ? "برای دسترسی توسعه، توکن آزمایشی را در نوار بالای صفحه وارد کنید." : "ورود سازمانی هنوز برای این محیط پیکربندی نشده است. تا زمان تنظیم OIDC معتبر، فضای کاری عملیاتی قفل می‌ماند."}</p>{authorityConfigured && authStatus !== "loading" && <button onClick={() => void signIn()}>ورود سازمانی</button>}{!authorityConfigured && <button onClick={() => setActive("overview")}>بازگشت به داشبورد</button>}</section>}
      {hasWorkspaceAccess && active === "accounts" && <AccountsWorkspace />}
      {hasWorkspaceAccess && active === "journals" && <JournalWorkspace />}
      {hasWorkspaceAccess && active === "approvals" && <JournalApprovalInbox />}
      {hasWorkspaceAccess && active === "yearEnd" && <YearEndClosingWorkspace />}
      {hasWorkspaceAccess && active === "ledger" && <LedgerWorkspace />}
      {hasWorkspaceAccess && active === "bank" && <BankReconciliationWorkspace />}
      {hasWorkspaceAccess && active === "bankRules" && <BankRulesWorkspace />}
      {hasWorkspaceAccess && active === "cashPosition" && <CashPositionWorkspace />}
      {hasWorkspaceAccess && active === "cashFlow" && <CashFlowForecastWorkspace />}
      {hasWorkspaceAccess && active === "treasuryAllocations" && <TreasuryInvoiceAllocationWorkspace />}
      {hasWorkspaceAccess && active === "partnersTreasury" && <BusinessPartnerTreasuryWorkspace />}
      {hasWorkspaceAccess && active === "invoices" && <InvoiceWorkspace />}
      {hasWorkspaceAccess && active === "sourceJournals" && <SourceDocumentJournalWorkspace />}
      {hasWorkspaceAccess && active === "inventory" && <><InventoryWorkspace /><InventoryTraceabilityWorkspace /></>}
      {hasWorkspaceAccess && active === "fixedAssets" && <FixedAssetsWorkspace />}
      {hasWorkspaceAccess && active === "budgets" && <BudgetWorkspace />}
      {hasWorkspaceAccess && active === "costAccounting" && <CostAccountingWorkspace />}
      {hasWorkspaceAccess && active === "production" && <><ProductionWorkspace /><ProductionQualityMaintenanceWorkspace /></>}
      {hasWorkspaceAccess && active === "payroll" && <PayrollWorkspace />}
      {hasWorkspaceAccess && active === "hrDevelopment" && <HrDevelopmentWorkspace />}
      {hasWorkspaceAccess && active === "memberships" && <MembershipWorkspace />}
      {hasWorkspaceAccess && active === "reports" && <AnalyticsWorkspace />}
      {hasWorkspaceAccess && active !== "overview" && active !== "accounts" && active !== "journals" && active !== "approvals" && active !== "ledger" && active !== "bank" && active !== "bankRules" && active !== "cashPosition" && active !== "cashFlow" && active !== "treasuryAllocations" && active !== "partnersTreasury" && active !== "invoices" && active !== "sourceJournals" && active !== "inventory" && active !== "fixedAssets" && active !== "budgets" && active !== "costAccounting" && active !== "production" && active !== "payroll" && active !== "hrDevelopment" && active !== "memberships" && active !== "reports" && <section className="panel coming"><div className="coming-icon">{selected.icon}</div><h2>ماژول {selected.label}</h2><span className="tag">در دست توسعه</span><p>ساختار این بخش در نقشه راه سامانه قرار دارد. تا زمان تکمیل منطق کسب‌وکار، API، کنترل دسترسی و آزمون‌ها، عملیات واقعی در این قسمت فعال نیست.</p><button onClick={()=>setActive("overview")}>بازگشت به داشبورد</button></section>}
      <footer className="footer"><span>سامانه مالی و جامع هوشمند</span><span>{window.location.hostname.endsWith("github.io") ? "پیش‌نمایش ایستا · GitHub Pages" : "اجرای محلی Docker · کدینگ متصل به API"}</span></footer>
    </main>
  </div>;
}
