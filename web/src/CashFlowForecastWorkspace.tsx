import { useAuth } from "./auth/AuthContext";
import { useState } from "react";

type Exposure = { type: string; currencyCode: string; bucket: string; count: number; amount: string; status?: string };
type Bank = { bankAccountId: string; bankName: string; accountTitle: string; currencyCode: string; statementDate: string | null; statementReference: string | null; closingBalance: string | null };
type NetForecast = { currencyCode: string; bucket: string; inflowCount: number; inflowAmount: string; outflowCount: number; outflowAmount: string; netAmount: string };
type ProjectedPosition = { currencyCode: string; activeBankAccountCount: number; accountsWithoutStatement: number; accountsWithStatementNotOnAsOf: number; actualBankBalance: string | null; netExpectedFlow: string; projectedBalance: string | null; status: string };
type Result = {
  asOf: string;
  until: string;
  horizonDays: number;
  actualBankBalances: Bank[];
  invoiceExposure: Exposure[];
  treasuryInstrumentExposure: Exposure[];
  netCashForecast: NetForecast[];
  projectedCashPosition: ProjectedPosition[];
  statusBasis: string;
  interpretation: string;
};

const fmt = (value: string | null) => {
  if (value === null) return "—";
  const [whole, fraction = ""] = value.split(".");
  const trimmed = fraction.replace(/0+$/, "");
  return whole.replace(/\B(?=(\d{3})+(?!\d))/g, "٬") + (trimmed ? "٫" + trimmed : "");
};
const bucketLabels: Record<string, string> = {
  OVERDUE: "سررسیدگذشته",
  DUE_1_7: "۱ تا ۷ روز",
  DUE_8_30: "۸ تا ۳۰ روز",
  DUE_31_90: "۳۱ تا ۹۰ روز",
  DUE_91_PLUS: "بیش از ۹۰ روز"
};
const typeLabels: Record<string, string> = {
  SALE: "دریافتنی فروش",
  PURCHASE: "پرداختنی خرید",
  RECEIVED: "چک دریافتی",
  PAYABLE: "چک پرداختی"
};
const statusLabels: Record<string, string> = {
  NO_BANK_ACCOUNT: "بدون حساب بانکی فعال",
  MISSING_BANK_STATEMENT: "صورت‌حساب بانکی ناقص",
  STATEMENT_DATE_MISMATCH: "تاریخ صورت‌حساب با تاریخ مبنا متفاوت است",
  PROJECTED: "پیش‌بینی قابل محاسبه"
};

export default function CashFlowForecastWorkspace() {
  const [company, setCompany] = useState("");
  const { accessToken: token } = useAuth();
  const [asOf, setAsOf] = useState(new Date().toISOString().slice(0, 10));
  const [days, setDays] = useState("90");
  const [data, setData] = useState<Result | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  async function load() {
    setBusy(true);
    setError("");
    try {
      const url = "/api/companies/" + encodeURIComponent(company.trim()) +
        "/cash-flow-forecast?asOf=" + encodeURIComponent(asOf) +
        "&horizonDays=" + encodeURIComponent(days);
      const response = await fetch(url, {
        headers: { Accept: "application/json", Authorization: "Bearer " + token.trim() }
      });
      if (!response.ok) {
        let message = "خطای سرویس (HTTP " + response.status + ")";
        try {
          const payload = await response.json();
          message = payload?.error ?? payload?.title ?? message;
        } catch { /* Response may not be JSON. */ }
        throw new Error(message);
      }
      setData(await response.json());
    } catch (e) {
      setError(e instanceof Error ? e.message : "دریافت گزارش ناموفق بود.");
      setData(null);
    } finally {
      setBusy(false);
    }
  }

  const renderExposure = (rows: Exposure[], title: string) => (
    <section className="panel">
      <div className="panel-head"><div><h3>{title}</h3><p>تفکیک بر اساس نوع، ارز و بازه سررسید</p></div></div>
      {rows.length === 0 ? <p className="account-footnote">موردی در بازه انتخابی یافت نشد.</p> :
        <div className="table-wrap">
          <table>
            <thead><tr><th>نوع</th><th>ارز</th><th>بازه سررسید</th><th>وضعیت چک</th><th>تعداد</th><th>مبلغ</th></tr></thead>
            <tbody>{rows.map((row, index) => (
              <tr key={row.type + row.currencyCode + row.bucket + (row.status ?? "") + index}>
                <td>{typeLabels[row.type] ?? row.type}</td><td>{row.currencyCode}</td>
                <td>{bucketLabels[row.bucket] ?? row.bucket}</td><td>{row.status ?? "—"}</td>
                <td>{row.count.toLocaleString("fa-IR")}</td><td>{fmt(row.amount)}</td>
              </tr>
            ))}</tbody>
          </table>
        </div>}
    </section>
  );

  return (
    <section className="panel account-panel">
      <div className="panel-head">
        <div><h3>تحلیل سررسید و جریان وجوه</h3><p>مانده بانکی، دریافتنی‌ها، پرداختنی‌ها و چک‌ها با محاسبه خالص نقدینگی</p></div>
        <span className="tag">گزارش متصل به API</span>
      </div>
      <div className="account-connection">
        <label>شناسه شرکت<input value={company} onChange={event => { setCompany(event.target.value); setData(null); }} placeholder="UUID شرکت" dir="ltr" /></label>
        <label>تاریخ مبنا<input type="date" value={asOf} onChange={event => { setAsOf(event.target.value); setData(null); }} /></label>
        <label>افق گزارش<select value={days} onChange={event => { setDays(event.target.value); setData(null); }}>
          <option value="30">۳۰ روز</option><option value="60">۶۰ روز</option><option value="90">۹۰ روز</option>
          <option value="180">۱۸۰ روز</option><option value="365">۳۶۵ روز</option>
        </select></label>
        <button className="primary-button" disabled={busy || !company.trim() || !token.trim() || !asOf} onClick={load}>
          {busy ? "در حال دریافت…" : "محاسبه گزارش"}
        </button>
      </div>
      {error && <div className="account-alert error" role="alert">{error}</div>}
      {data && <>
        <p className="account-security-note">{data.interpretation}</p>
        <p className="account-footnote">بازه: {data.asOf} تا {data.until} · {data.horizonDays.toLocaleString("fa-IR")} روز</p>

        <section className="panel">
          <div className="panel-head"><div><h3>مانده واقعی بانکی</h3><p>آخرین صورت‌حساب واردشده تا تاریخ مبنا؛ نه موجودی لحظه‌ای بانک</p></div></div>
          <div className="table-wrap">
            <table><thead><tr><th>بانک</th><th>حساب</th><th>ارز</th><th>تاریخ صورت‌حساب</th><th>مرجع</th><th>مانده</th></tr></thead>
              <tbody>{data.actualBankBalances.map(bank => <tr key={bank.bankAccountId}>
                <td>{bank.bankName}</td><td>{bank.accountTitle}</td><td>{bank.currencyCode}</td>
                <td>{bank.statementDate ?? "فاقد صورت‌حساب"}</td><td>{bank.statementReference ?? "—"}</td>
                <td>{fmt(bank.closingBalance)}</td>
              </tr>)}</tbody>
            </table>
          </div>
        </section>

        <section className="panel">
          <div className="panel-head"><div><h3>پیش‌بینی خالص جریان نقدی</h3><p>ورودی منهای خروجی؛ هر ارز و بازه سررسید جداگانه محاسبه می‌شود.</p></div></div>
          {data.netCashForecast.length === 0 ? <p className="account-footnote">جریان نقدی سررسیددار در افق انتخابی وجود ندارد.</p> :
            <div className="table-wrap">
              <table><thead><tr><th>ارز</th><th>بازه</th><th>تعداد ورودی</th><th>ورودی</th><th>تعداد خروجی</th><th>خروجی</th><th>خالص</th></tr></thead>
                <tbody>{data.netCashForecast.map((row, index) => <tr key={row.currencyCode + row.bucket + index}>
                  <td>{row.currencyCode}</td><td>{bucketLabels[row.bucket] ?? row.bucket}</td>
                  <td>{row.inflowCount.toLocaleString("fa-IR")}</td><td>{fmt(row.inflowAmount)}</td>
                  <td>{row.outflowCount.toLocaleString("fa-IR")}</td><td>{fmt(row.outflowAmount)}</td>
                  <td>{fmt(row.netAmount)}</td>
                </tr>)}</tbody>
              </table>
            </div>}
        </section>

        <section className="panel">
          <div className="panel-head"><div><h3>مانده نقدی پیش‌بینی‌شده</h3><p>مانده بانکی در تاریخ مبنا به‌علاوه خالص جریان‌های افق گزارش</p></div></div>
          {data.projectedCashPosition.length === 0 ? <p className="account-footnote">اطلاعاتی برای محاسبه موقعیت نقدی وجود ندارد.</p> :
            <div className="table-wrap">
              <table><thead><tr><th>ارز</th><th>حساب فعال</th><th>فاقد صورت‌حساب</th><th>تاریخ متفاوت</th><th>مانده مبنا</th><th>خالص جریان</th><th>مانده پیش‌بینی</th><th>وضعیت</th></tr></thead>
                <tbody>{data.projectedCashPosition.map(row => <tr key={row.currencyCode}>
                  <td>{row.currencyCode}</td><td>{row.activeBankAccountCount.toLocaleString("fa-IR")}</td>
                  <td>{row.accountsWithoutStatement.toLocaleString("fa-IR")}</td>
                  <td>{row.accountsWithStatementNotOnAsOf.toLocaleString("fa-IR")}</td>
                  <td>{fmt(row.actualBankBalance)}</td><td>{fmt(row.netExpectedFlow)}</td>
                  <td>{fmt(row.projectedBalance)}</td><td>{statusLabels[row.status] ?? row.status}</td>
                </tr>)}</tbody>
              </table>
            </div>}
        </section>

        {renderExposure(data.invoiceExposure, "مطالبات و بدهی‌های فاکتوری")}
        {renderExposure(data.treasuryInstrumentExposure, "چک‌ها و اسناد خزانه")}
        <p className="account-footnote">تبدیل ارز بین ردیف‌ها انجام نمی‌شود. برای نمایش مانده پیش‌بینی‌شده، صورت‌حساب تمام حساب‌های بانکی فعال باید دقیقاً در تاریخ مبنا موجود باشد.</p>
      </>}
    </section>
  );
}
