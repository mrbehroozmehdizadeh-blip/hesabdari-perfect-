import { useState } from "react";
import { useAuth } from "./auth/AuthContext";

type Report = { id:string; code:string; name:string; status:string; currentVersion:number; sensitivity:string; category:string };
type ReportVersion = { id:string; version:number; status:string; querySpec:string };
type ReportRun = { id:string; reportId:string; versionId:string; status:string; rowCount?:number; resultUrl?:string|null };
type Kpi = { id:string; code:string; name:string; measure:string; unit:string; target:number|null; status:string };
type Dashboard = { id:string; code:string; name:string; status:string; currentVersion:number };
type Snapshot = { id:string; periodStart:string; periodEnd:string; value:number; target:number|null };
type DashboardView = { version:number; widgets:Array<{type:string;id:string;title?:string}> };
type TrendRow = { periodStart:string; debit:number; credit:number; net:number; debitChangePercent:number|null; creditChangePercent:number|null };
type AlertEvent = { id:string; kpiCode:string; ruleCode:string; observedValue:number; thresholdValue:number; severity:string; status:string; triggeredAt:string };

export default function AnalyticsWorkspace(){
 const {accessToken}=useAuth();
 const [companyId,setCompanyId]=useState("");
 const [reports,setReports]=useState<Report[]>([]);
 const [versions,setVersions]=useState<ReportVersion[]>([]);
 const [selectedReport,setSelectedReport]=useState("");
 const [selectedVersion,setSelectedVersion]=useState("");
 const [reportCode,setReportCode]=useState("GL_TRIAL_BALANCE");
 const [reportName,setReportName]=useState("تراز دفتر کل");
 const [reportSource,setReportSource]=useState<"general_ledger"|"inventory_movements"|"payroll_summary"|"invoice_aging">("general_ledger");
 const [asOfDate,setAsOfDate]=useState("2026-12-31");
 const [currencyCode,setCurrencyCode]=useState("IRR");
 const [run,setRun]=useState<ReportRun|null>(null);
 const [result,setResult]=useState<Record<string,unknown>[]|null>(null);
 const [kpis,setKpis]=useState<Kpi[]>([]);
 const [kpiCode,setKpiCode]=useState("NET_LEDGER_VALUE");
 const [kpiName,setKpiName]=useState("خالص گردش دفتر کل");
 const [kpiMeasure,setKpiMeasure]=useState("net");
 const [kpiTarget,setKpiTarget]=useState("");
 const [snapshots,setSnapshots]=useState<Snapshot[]>([]);
 const [kpiId,setKpiId]=useState("");
 const [periodStart,setPeriodStart]=useState("2026-01-01");
 const [periodEnd,setPeriodEnd]=useState("2026-12-31");
 const [dashboards,setDashboards]=useState<Dashboard[]>([]);
 const [dashboardCode,setDashboardCode]=useState("FINANCE_OVERVIEW");
 const [dashboardName,setDashboardName]=useState("داشبورد مالی");
 const [selectedDashboard,setSelectedDashboard]=useState("");
 const [dashboardView,setDashboardView]=useState<DashboardView|null>(null);
 const [dashboardResult,setDashboardResult]=useState<Record<string,unknown>[]|null>(null);
 const [notice,setNotice]=useState("");
 const [error,setError]=useState("");
 const [busy,setBusy]=useState(false);
 const [trendFrom,setTrendFrom]=useState("2026-01-01");
 const [trendTo,setTrendTo]=useState("2026-12-31");
 const [trendRows,setTrendRows]=useState<TrendRow[]>([]);
 const [alerts,setAlerts]=useState<AlertEvent[]>([]);
 const [alertCode,setAlertCode]=useState("NET_ABOVE_LIMIT");
 const [alertThreshold,setAlertThreshold]=useState("1000000");
 const [alertOperator,setAlertOperator]=useState("ABOVE");
 const configured=Boolean(companyId.trim()&&accessToken.trim());
 const base="/api/companies/"+encodeURIComponent(companyId.trim())+"/analytics";

 async function api<T>(path:string,init:RequestInit={}):Promise<T>{
  const response=await fetch(path,{...init,headers:{Accept:"application/json","Content-Type":"application/json",Authorization:"Bearer "+accessToken,...init.headers}});
  if(!response.ok){let message="خطای سرویس (HTTP "+response.status+")";try{const body=await response.json();message=body?.error??body?.title??Object.values(body?.errors??{}).flat().join(" ")??message;}catch{}throw new Error(message);}
  if(response.status===204)return undefined as T;
  return await response.json() as T;
 }
 async function action(work:()=>Promise<void>){
  setBusy(true);setError("");setNotice("");
  try{await work();}catch(e){setError(e instanceof Error?e.message:"عملیات گزارش‌گیری ناموفق بود.");}
  finally{setBusy(false);}
 }
 async function loadAll(){
  await action(async()=>{
   const [r,k,d]=await Promise.all([
    api<Report[]>(base+"/reports/"),
    api<Kpi[]>(base+"/kpis/"),
    api<Dashboard[]>(base+"/dashboards/")
   ]);
   setReports(r);setKpis(k);setDashboards(d);setNotice("فهرست گزارش‌ها، شاخص‌ها و داشبوردها دریافت شد.");
  });
 }
 async function selectReport(id:string){
  setSelectedReport(id);setVersions([]);setSelectedVersion("");setResult(null);setRun(null);
  if(!id)return;
  await action(async()=>{
   const v=await api<ReportVersion[]>(base+"/reports/"+id+"/versions");
   setVersions(v);const published=v.find(x=>x.status==="PUBLISHED");const chosen=published??v[0];
   setSelectedVersion(chosen?.id??"");
   if(chosen?.querySpec){try{const spec=JSON.parse(chosen.querySpec);if(spec.source==="inventory_movements"){setReportSource("inventory_movements");setKpiMeasure("inventory_value");}else if(spec.source==="payroll_summary"){setReportSource("payroll_summary");setKpiMeasure("net_pay");}else if(spec.source==="invoice_aging"){setReportSource("invoice_aging");setKpiMeasure("outstanding_amount");}else{setReportSource("general_ledger");setKpiMeasure("net");}}catch{}}
  });
 }
 async function createReport(){
  await action(async()=>{
   const r=await api<Report>(base+"/reports/",{method:"POST",body:JSON.stringify({code:reportCode,name:reportName,description:reportSource==="general_ledger"?"گزارش مدیریتی دفتر کل":reportSource==="inventory_movements"?"گزارش گردش و ارزش موجودی":reportSource==="payroll_summary"?"گزارش تجمیعی حقوق و دستمزد":"گزارش سنی مطالبات و بدهی‌ها",category:reportSource==="general_ledger"||reportSource==="invoice_aging"?"FINANCE":reportSource==="inventory_movements"?"INVENTORY":"HR",sensitivity:reportSource==="payroll_summary"?"CONFIDENTIAL":"INTERNAL"})});
   setReports(old=>[...old,r]);setSelectedReport(r.id);setVersions([]);setNotice("تعریف گزارش ثبت شد؛ اکنون نسخه نخست را ایجاد کنید.");
  });
 }
 async function createVersion(){
  if(!selectedReport)return;
  await action(async()=>{
   const v=await api<ReportVersion>(base+"/reports/"+selectedReport+"/versions",{method:"POST",body:JSON.stringify({
    querySpec:reportSource==="general_ledger"
     ?{source:"general_ledger",dimensions:["account"],measures:["debit","credit","net"]}
     :reportSource==="inventory_movements"
      ?{source:"inventory_movements",dimensions:["item","warehouse"],measures:["quantity","inventory_value"]}
      :reportSource==="payroll_summary"?{source:"payroll_summary",dimensions:["period","currency"],measures:["gross_earnings","employee_deductions","income_tax","employer_contributions","net_pay","employee_count"]}:{source:"invoice_aging",dimensions:["invoice_type","currency","aging_bucket"],measures:["invoice_count","invoiced_amount","settled_amount","outstanding_amount","overdue_amount"]},
    parameterSchema:reportSource==="invoice_aging"?{asOfDate:{type:"date",required:true},currencyCode:{type:"string",required:true}}:{asOfDate:{type:"date",required:true}},
    outputSchema:reportSource==="general_ledger"
     ?{columns:["accountCode","accountName","debit","credit","net"]}
     :reportSource==="inventory_movements"
      ?{columns:["itemCode","itemName","warehouseCode","warehouseName","quantity","inventory_value"]}
      :reportSource==="payroll_summary"?{columns:["periodCode","periodStart","periodEnd","currencyCode","gross_earnings","employee_deductions","income_tax","employer_contributions","net_pay","employee_count"]}:{columns:["invoiceType","currencyCode","agingBucket","invoice_count","invoiced_amount","settled_amount","outstanding_amount","overdue_amount"]}
   })});
   setVersions(old=>[v,...old]);setSelectedVersion(v.id);setNotice("نسخه پیش‌نویس ایجاد شد؛ برای استفاده باید منتشر شود.");
  });
 }
 async function publishVersion(){
  if(!selectedReport||!selectedVersion)return;
  await action(async()=>{
   await api(base+"/reports/"+selectedReport+"/versions/"+selectedVersion+"/publish",{method:"POST",body:"{}"});
   const v=await api<ReportVersion[]>(base+"/reports/"+selectedReport+"/versions");
   setVersions(v);setNotice("نسخه گزارش منتشر شد و قابل اجراست.");
  });
 }
 async function runReport(){
  if(!selectedReport)return;
  await action(async()=>{
   const r=await api<ReportRun>(base+"/reports/"+selectedReport+"/runs",{method:"POST",body:JSON.stringify({parameters:reportSource==="invoice_aging"?{asOfDate,currencyCode}:{asOfDate}})});
   setRun(r);setResult(null);
   if(r.status==="SUCCEEDED"){
    const rows=await api<Record<string,unknown>[]>(base+"/reports/runs/"+r.id+"/result");setResult(rows);
    setNotice("گزارش با موفقیت اجرا شد؛ تعداد ردیف: "+(r.rowCount??rows.length));
   }else setNotice("اجرای گزارش با وضعیت "+r.status+" خاتمه یافت.");
  });
 }
 async function downloadCsv(){
  if(!run)return;
  await action(async()=>{
   const response=await fetch(base+"/reports/runs/"+run.id+"/export.csv",{headers:{Authorization:"Bearer "+accessToken}});
   if(!response.ok)throw new Error("دریافت فایل CSV ناموفق بود.");
   const blob=await response.blob();const url=URL.createObjectURL(blob);const a=document.createElement("a");
   a.href=url;a.download="report-"+run.id+".csv";document.body.appendChild(a);a.click();a.remove();URL.revokeObjectURL(url);
   setNotice("خروجی CSV آماده شد.");
  });
 }
 async function downloadXlsx(){
  if(!run)return;
  await action(async()=>{
   const response=await fetch(base+"/reports/runs/"+run.id+"/export.xlsx",{headers:{Authorization:"Bearer "+accessToken}});
   if(!response.ok)throw new Error("دریافت فایل Excel ناموفق بود.");
   const blob=await response.blob();const url=URL.createObjectURL(blob);const a=document.createElement("a");
   a.href=url;a.download="report-"+run.id+".xlsx";document.body.appendChild(a);a.click();a.remove();URL.revokeObjectURL(url);
   setNotice("خروجی Excel آماده شد.");
  });
 }
 async function createKpi(){
  const version=versions.find(v=>v.id===selectedVersion&&v.status==="PUBLISHED");
  if(!selectedReport||!version)throw new Error("برای تعریف شاخص، نسخه منتشرشده گزارش را انتخاب کنید.");
  await action(async()=>{
   const k=await api<Kpi>(base+"/kpis/",{method:"POST",body:JSON.stringify({code:kpiCode,name:kpiName,description:"شاخص مشتق‌شده از گزارش منتخب",reportId:selectedReport,reportVersionId:version.id,measure:kpiMeasure,unit:kpiMeasure==="quantity"||kpiMeasure==="employee_count"||kpiMeasure==="invoice_count"?"COUNT":"CURRENCY",targetValue:kpiTarget?Number(kpiTarget):null})});
   setKpis(old=>[...old,k]);setKpiId(k.id);setNotice("تعریف شاخص کلیدی عملکرد ثبت شد.");
  });
 }
 async function evaluateKpi(){
  if(!kpiId||!run||run.status!=="SUCCEEDED")throw new Error("ابتدا یک اجرای موفق گزارش مرتبط را انتخاب کنید.");
  await action(async()=>{
   await api(base+"/kpis/"+kpiId+"/evaluate",{method:"POST",body:JSON.stringify({reportRunId:run.id,periodStart,periodEnd})});
   const rows=await api<Snapshot[]>(base+"/kpis/"+kpiId+"/snapshots");setSnapshots(rows);setNotice("مقدار شاخص محاسبه و به‌صورت snapshot ثبت شد.");
  });
 }
 async function loadSnapshots(id:string){
  setKpiId(id);if(!id)return;
  await action(async()=>setSnapshots(await api<Snapshot[]>(base+"/kpis/"+id+"/snapshots")));
 }
 async function loadTrend(){
  await action(async()=>{
   const params=new URLSearchParams({fromDate:trendFrom,toDate:trendTo});
   const data=await api<{rows:TrendRow[]}>(base+"/trends/general-ledger?"+params.toString());
   setTrendRows(data.rows);setNotice("روند ماهانه دفتر کل محاسبه شد.");
  });
 }
 async function createAlertRule(){
  if(!kpiId)throw new Error("ابتدا شاخص موردنظر را انتخاب کنید.");
  await action(async()=>{
   await api(base+"/kpi-alerts/rules/"+kpiId,{method:"POST",body:JSON.stringify({code:alertCode,name:"قاعده هشدار شاخص",operatorCode:alertOperator,thresholdValue:Number(alertThreshold),severity:"WARNING"})});
   setNotice("قاعده هشدار شاخص ثبت شد.");
  });
 }
 async function loadAlerts(){
  await action(async()=>setAlerts(await api<AlertEvent[]>(base+"/kpi-alerts/events")));
 }
 async function transitionAlert(id:string,target:"acknowledge"|"close"){
  await action(async()=>{
   await api(base+"/kpi-alerts/events/"+id+"/"+target,{method:"POST",body:JSON.stringify({note:"رسیدگی از محیط تحلیل مدیریتی"})});
   setAlerts(await api<AlertEvent[]>(base+"/kpi-alerts/events"));
   setNotice(target==="acknowledge"?"هشدار تأیید شد.":"هشدار بسته شد.");
  });
 }
 async function createDashboard(){
  await action(async()=>{
   const d=await api<Dashboard>(base+"/dashboards/",{method:"POST",body:JSON.stringify({code:dashboardCode,name:dashboardName,description:"داشبورد مدیریتی مالی",sensitivity:reportSource==="payroll_summary"?"CONFIDENTIAL":"INTERNAL"})});
   setDashboards(old=>[...old,d]);setSelectedDashboard(d.id);setNotice("داشبورد ایجاد شد؛ نسخه نخست را با ابزارک گزارش انتخابی بسازید.");
  });
 }
 async function publishDashboard(){
  if(!selectedDashboard||!selectedReport)return;
  await action(async()=>{
   const version=await api<{id:string;version:number}>(base+"/dashboards/"+selectedDashboard+"/versions",{method:"POST",body:JSON.stringify({layoutSpec:{columns:12},widgetSpec:[{type:"report",id:selectedReport,title:"گزارش دفتر کل"}]})});
   await api(base+"/dashboards/"+selectedDashboard+"/versions/"+version.id+"/publish",{method:"POST",body:"{}"});
   const current=await api<{version:number;widgets:unknown[]}>(base+"/dashboards/"+selectedDashboard+"/current");
   setNotice("داشبورد منتشر شد؛ نسخه "+current.version+" با "+current.widgets.length+" ابزارک.");
  });
 }
 async function renderDashboard(){
  if(!selectedDashboard)return;
  await action(async()=>{
   const current=await api<DashboardView>(base+"/dashboards/"+selectedDashboard+"/current");
   setDashboardView(current);setDashboardResult(null);
   const reportWidget=current.widgets.find(w=>w.type==="report");
   if(reportWidget){
    const reportVersions=await api<ReportVersion[]>(base+"/reports/"+reportWidget.id+"/versions");
    const published=reportVersions.find(v=>v.status==="PUBLISHED");
    const source=published?.querySpec?JSON.parse(published.querySpec).source:null;
    const parameters=source==="invoice_aging"?{asOfDate,currencyCode}:{asOfDate};
    const execution=await api<ReportRun>(base+"/reports/"+reportWidget.id+"/runs",{method:"POST",body:JSON.stringify({parameters})});
    if(execution.status!=="SUCCEEDED")throw new Error("اجرای ابزارک گزارش داشبورد موفق نبود.");
    setDashboardResult(await api<Record<string,unknown>[]>(base+"/reports/runs/"+execution.id+"/result"));
   }
   setNotice("داشبورد نسخه "+current.version+" بارگذاری شد.");
  });
 }
 return <section className="panel account-panel analytics-workspace">
  <div className="panel-head"><div><h3>گزارش‌گیری، هوش تجاری و تحلیل مدیریتی</h3><p>کاتالوگ گزارش، نسخه‌بندی، اجرای کنترل‌شده دفتر کل، شاخص‌های کلیدی و داشبوردهای نسخه‌دار.</p></div><span className="tag">متصل به API</span></div>
  <div className="analytics-toolbar"><label>شناسه شرکت<input value={companyId} onChange={e=>{setCompanyId(e.target.value);setReports([]);setVersions([]);setKpis([]);setDashboards([]);setRun(null);setResult(null);}} placeholder="UUID شرکت" dir="ltr"/></label><button className="primary-button" disabled={!configured||busy} onClick={loadAll}>دریافت اطلاعات تحلیلی</button></div>
  {error&&<div className="account-alert error" role="alert">{error}</div>}{notice&&<div className="account-alert success" role="status">{notice}</div>}
  <article className="analytics-card">
   <h4>تحلیل روند ماهانه دفتر کل</h4>
   <div className="analytics-fields"><label>از تاریخ<input type="date" value={trendFrom} onChange={e=>setTrendFrom(e.target.value)}/></label><label>تا تاریخ<input type="date" value={trendTo} onChange={e=>setTrendTo(e.target.value)}/></label></div>
   <button className="primary-button" disabled={!configured||busy} onClick={loadTrend}>محاسبه روند</button>
   {trendRows.length>0&&<div className="table-wrap"><table className="ledger-table"><thead><tr><th>ماه</th><th>بدهکار</th><th>بستانکار</th><th>خالص</th><th>تغییر بدهکار ٪</th><th>تغییر بستانکار ٪</th></tr></thead><tbody>{trendRows.map(row=><tr key={row.periodStart}><td>{new Date(row.periodStart).toLocaleDateString("fa-IR",{year:"numeric",month:"long"})}</td><td>{row.debit.toLocaleString("fa-IR")}</td><td>{row.credit.toLocaleString("fa-IR")}</td><td>{row.net.toLocaleString("fa-IR")}</td><td>{row.debitChangePercent===null?"—":row.debitChangePercent.toLocaleString("fa-IR")+"٪"}</td><td>{row.creditChangePercent===null?"—":row.creditChangePercent.toLocaleString("fa-IR")+"٪"}</td></tr>)}</tbody></table></div>}
   <p className="account-footnote">درصد تغییر نسبت به ماه قبل محاسبه می‌شود؛ در ماه مبنا یا وقتی مقدار ماه قبل صفر است، درصد تغییر نمایش داده نمی‌شود.</p>
  </article>
  <div className="analytics-grid">
   <article className="analytics-card">
    <h4>۱. کاتالوگ و اجرای گزارش</h4>
    <div className="analytics-fields"><label>منبع گزارش<select value={reportSource} onChange={e=>{const value=e.target.value as "general_ledger"|"inventory_movements"|"payroll_summary"|"invoice_aging";setReportSource(value);setReportCode(value==="general_ledger"?"GL_TRIAL_BALANCE":value==="inventory_movements"?"INVENTORY_MOVEMENT_VALUE":value==="payroll_summary"?"PAYROLL_PERIOD_SUMMARY":"INVOICE_AGING_SUMMARY");setReportName(value==="general_ledger"?"تراز دفتر کل":value==="inventory_movements"?"گردش و ارزش موجودی":value==="payroll_summary"?"خلاصه حقوق و دستمزد":"سنی مطالبات و بدهی‌ها");setKpiMeasure(value==="general_ledger"?"net":value==="inventory_movements"?"inventory_value":value==="payroll_summary"?"net_pay":"outstanding_amount");}}><option value="general_ledger">دفتر کل</option><option value="inventory_movements">گردش موجودی انبار</option><option value="payroll_summary">خلاصه محرمانه حقوق و دستمزد</option><option value="invoice_aging">سنی مطالبات و بدهی‌ها</option></select></label><label>کد گزارش<input value={reportCode} onChange={e=>setReportCode(e.target.value)} dir="ltr"/></label><label>عنوان گزارش<input value={reportName} onChange={e=>setReportName(e.target.value)}/></label></div>
    <div className="analytics-actions"><button className="secondary-button" disabled={!configured||busy} onClick={createReport}>تعریف گزارش</button><button className="secondary-button" disabled={!selectedReport||busy} onClick={createVersion}>ایجاد نسخه {reportSource==="general_ledger"?"دفتر کل":reportSource==="inventory_movements"?"موجودی انبار":reportSource==="payroll_summary"?"حقوق و دستمزد":"مطالبات و بدهی‌ها"}</button></div>
    <label>گزارش<select value={selectedReport} onChange={e=>void selectReport(e.target.value)}><option value="">انتخاب گزارش</option>{reports.map(r=><option key={r.id} value={r.id}>{r.code} · {r.name} · {r.status}</option>)}</select></label>
    <label>نسخه<select value={selectedVersion} onChange={e=>setSelectedVersion(e.target.value)}><option value="">انتخاب نسخه</option>{versions.map(v=><option key={v.id} value={v.id}>نسخه {v.version} · {v.status}</option>)}</select></label>
    <div className="analytics-actions"><button className="secondary-button" disabled={!selectedVersion||busy||versions.find(v=>v.id===selectedVersion)?.status!=="DRAFT"} onClick={publishVersion}>انتشار نسخه</button></div>
    <label>تاریخ مبنا<input type="date" value={asOfDate} onChange={e=>setAsOfDate(e.target.value)}/></label>
    {reportSource==="invoice_aging"&&<label>کد ارز گزارش<input value={currencyCode} onChange={e=>setCurrencyCode(e.target.value.toUpperCase().slice(0,3))} maxLength={3} dir="ltr" placeholder="IRR"/></label>}
    <div className="analytics-actions"><button className="primary-button" disabled={!selectedReport||!selectedVersion||busy||versions.find(v=>v.id===selectedVersion)?.status!=="PUBLISHED"} onClick={runReport}>اجرای گزارش</button><button className="secondary-button" disabled={!run||run.status!=="SUCCEEDED"||busy} onClick={downloadCsv}>خروجی CSV</button><button className="secondary-button" disabled={!run||run.status!=="SUCCEEDED"||busy} onClick={downloadXlsx}>خروجی Excel</button></div>
    {run&&<p className="account-footnote">آخرین اجرا: {run.status} · شناسه: <code>{run.id}</code></p>}
    {result&&<div className="table-wrap"><table className="ledger-table"><thead><tr>{Object.keys(result[0]??{}).map(k=><th key={k}>{k}</th>)}</tr></thead><tbody>{result.slice(0,100).map((row,i)=><tr key={i}>{Object.keys(result[0]??{}).map(k=><td key={k}>{String(row[k]??"—")}</td>)}</tr>)}</tbody></table>{result.length>100&&<p className="account-footnote">نمایش ۱۰۰ ردیف نخست؛ فایل CSV شامل کل نتیجه است.</p>}</div>}
   </article>
   <article className="analytics-card">
    <h4>۲. شاخص‌های کلیدی عملکرد (KPI)</h4>
    <div className="analytics-fields"><label>کد شاخص<input value={kpiCode} onChange={e=>setKpiCode(e.target.value)} dir="ltr"/></label><label>عنوان شاخص<input value={kpiName} onChange={e=>setKpiName(e.target.value)}/></label></div>
    <div className="analytics-fields"><label>سنجه<select value={kpiMeasure} onChange={e=>setKpiMeasure(e.target.value)}>{reportSource==="general_ledger"?<><option value="debit">بدهکار</option><option value="credit">بستانکار</option><option value="net">خالص</option></>:reportSource==="inventory_movements"?<><option value="quantity">مقدار خالص گردش</option><option value="inventory_value">ارزش خالص گردش</option></>:reportSource==="payroll_summary"?<><option value="gross_earnings">ناخالص حقوق و مزایا</option><option value="employee_deductions">کسورات کارکنان</option><option value="income_tax">مالیات حقوق</option><option value="employer_contributions">سهم کارفرما</option><option value="net_pay">خالص پرداختی</option><option value="employee_count">تعداد کارکنان</option></>:<><option value="invoice_count">تعداد فاکتور</option><option value="invoiced_amount">مبلغ فاکتور</option><option value="settled_amount">مبلغ تسویه‌شده</option><option value="outstanding_amount">مانده باز</option><option value="overdue_amount">مانده سررسیدگذشته</option></>}</select></label><label>مقدار هدف<input type="number" value={kpiTarget} onChange={e=>setKpiTarget(e.target.value)} dir="ltr"/></label></div>
    <button className="secondary-button" disabled={!selectedVersion||busy||versions.find(v=>v.id===selectedVersion)?.status!=="PUBLISHED"} onClick={createKpi}>تعریف شاخص بر مبنای نسخه منتشرشده</button>
    <label>شاخص<select value={kpiId} onChange={e=>void loadSnapshots(e.target.value)}><option value="">انتخاب شاخص</option>{kpis.map(k=><option key={k.id} value={k.id}>{k.code} · {k.name}</option>)}</select></label>
    <div className="analytics-fields"><label>شروع دوره<input type="date" value={periodStart} onChange={e=>setPeriodStart(e.target.value)}/></label><label>پایان دوره<input type="date" value={periodEnd} onChange={e=>setPeriodEnd(e.target.value)}/></label></div>
    <button className="primary-button" disabled={!kpiId||!run||run.status!=="SUCCEEDED"||busy} onClick={evaluateKpi}>ارزیابی شاخص با اجرای اخیر</button>
    {snapshots.length>0&&<div className="table-wrap"><table className="ledger-table"><thead><tr><th>پایان دوره</th><th>مقدار</th><th>هدف</th></tr></thead><tbody>{snapshots.map(s=><tr key={s.id}><td>{s.periodEnd}</td><td>{s.value.toLocaleString("fa-IR")}</td><td>{s.target?.toLocaleString("fa-IR")??"—"}</td></tr>)}</tbody></table></div>}
    <h4>قواعد هشدار شاخص</h4>
    <div className="analytics-fields"><label>کد قاعده<input value={alertCode} onChange={e=>setAlertCode(e.target.value)} dir="ltr"/></label><label>آستانه عددی<input type="number" value={alertThreshold} onChange={e=>setAlertThreshold(e.target.value)} dir="ltr"/></label></div>
    <label>شرط هشدار<select value={alertOperator} onChange={e=>setAlertOperator(e.target.value)}><option value="ABOVE">بیشتر از آستانه</option><option value="BELOW">کمتر از آستانه</option></select></label>
    <button className="secondary-button" disabled={!kpiId||busy} onClick={createAlertRule}>ثبت قاعده هشدار</button>
    <button className="secondary-button" disabled={!configured||busy} onClick={loadAlerts}>دریافت هشدارها</button>
    {alerts.length>0&&<div className="table-wrap"><table className="ledger-table"><thead><tr><th>شاخص</th><th>قاعده</th><th>مقدار</th><th>آستانه</th><th>وضعیت</th><th>رسیدگی</th></tr></thead><tbody>{alerts.map(a=><tr key={a.id}><td>{a.kpiCode}</td><td>{a.ruleCode}</td><td>{a.observedValue.toLocaleString("fa-IR")}</td><td>{a.thresholdValue.toLocaleString("fa-IR")}</td><td>{a.status}</td><td>{a.status==="OPEN"&&<button className="secondary-button" onClick={()=>void transitionAlert(a.id,"acknowledge")}>تأیید</button>}{a.status==="ACKNOWLEDGED"&&<button className="secondary-button" onClick={()=>void transitionAlert(a.id,"close")}>بستن</button>}</td></tr>)}</tbody></table></div>}
   </article>
   <article className="analytics-card">
    <h4>۳. داشبوردهای مدیریتی</h4>
    <div className="analytics-fields"><label>کد داشبورد<input value={dashboardCode} onChange={e=>setDashboardCode(e.target.value)} dir="ltr"/></label><label>عنوان داشبورد<input value={dashboardName} onChange={e=>setDashboardName(e.target.value)}/></label></div>
    <button className="secondary-button" disabled={!configured||busy} onClick={createDashboard}>ایجاد داشبورد</button>
    <label>داشبورد<select value={selectedDashboard} onChange={e=>setSelectedDashboard(e.target.value)}><option value="">انتخاب داشبورد</option>{dashboards.map(d=><option key={d.id} value={d.id}>{d.code} · {d.name}</option>)}</select></label>
    <p className="account-footnote">نسخه نخست، گزارش انتخاب‌شده در بخش اول را به‌عنوان ابزارک داشبورد ثبت می‌کند. انتشار نسخه، ساختار و ارجاع ابزارک را تثبیت می‌کند.</p>
    <div className="analytics-actions"><button className="primary-button" disabled={!selectedDashboard||!selectedReport||busy} onClick={publishDashboard}>ساخت و انتشار نسخه داشبورد</button><button className="secondary-button" disabled={!selectedDashboard||busy} onClick={renderDashboard}>نمایش داشبورد منتشرشده</button></div>
    {dashboardView&&<p className="account-footnote">نسخه منتشرشده: {dashboardView.version} · تعداد ابزارک‌ها: {dashboardView.widgets.length}</p>}
    {dashboardResult&&<div className="table-wrap"><table className="ledger-table"><thead><tr>{Object.keys(dashboardResult[0]??{}).map(k=><th key={k}>{k}</th>)}</tr></thead><tbody>{dashboardResult.slice(0,100).map((row,i)=><tr key={i}>{Object.keys(dashboardResult[0]??{}).map(k=><td key={k}>{String(row[k]??"—")}</td>)}</tr>)}</tbody></table></div>}
   </article>
  </div>
  <p className="account-security-note">منابع فعال این نسخه دفتر کل، گردش موجودی، خلاصه تجمیعی حقوق و دستمزد و سنی مطالبات/بدهی‌ها هستند. گزارش حقوق و دستمزد الزاماً محرمانه است و فقط مجموع‌های دوره‌ای را بدون ریز اطلاعات فردی ارائه می‌کند؛ فقط منابع، ابعاد و سنجه‌های مجاز اجرا می‌شوند و SQL دلخواه پذیرفته نمی‌شود. نتیجه هر اجرا به شرکت و مستأجر محدود است، حداکثر ۱۰۰۰ ردیف دارد و محدودیت زمانی پایگاه داده اعمال می‌شود.</p>
 </section>;
}
