import {useMutation,useQuery,useQueryClient} from "@tanstack/react-query";
import {Button} from "../components/Button";
import {getDemoScenario} from "../endpoints/financial/demoScenario_GET.schema";
import {postDemoScenario} from "../endpoints/financial/demoScenario_POST.schema";
import {useAuth} from "../helpers/useAuth";
import {useNavigate} from "react-router-dom";

const money=(n:number|undefined)=>n==null?"—":n.toLocaleString("fa-IR")+" تومان";

export default function DemoScenario(){
  const qc=useQueryClient();
  const navigate=useNavigate();
  const {authState}=useAuth();
  const authenticated=authState.type==="authenticated";
  const q=useQuery({queryKey:["demo-scenario"],queryFn:getDemoScenario,enabled:authenticated,retry:false});
  const run=useMutation({mutationFn:()=>postDemoScenario({action:"seed"}),onSuccess:()=>qc.invalidateQueries({queryKey:["demo-scenario"]})});
  const reset=useMutation({mutationFn:()=>postDemoScenario({action:"reset"}),onSuccess:()=>qc.invalidateQueries({queryKey:["demo-scenario"]})});
  const d=q.data?.checks;
  const c=d?.control;
  const ok=(v:boolean|undefined)=>v?"✓":"⚠";
  const statusLabel=(s:string)=>s==="passed"?"قبول":s==="failed"?"رد":"هنوز آزمون نشده";
  const statusColor=(s:string)=>s==="passed"?"var(--success, #16845b)":s==="failed"?"var(--danger, #c43d3d)":"var(--muted-foreground, #777)";
  const previewModules=[{key:"accounting",label:"حسابداری و اسناد"},{key:"inventory",label:"انبار و موجودی"},{key:"treasury",label:"خزانه و بانک"},{key:"tax",label:"مالیات"},{key:"costing",label:"بهای تمام‌شده"},{key:"production",label:"تولید"},{key:"import_export",label:"واردات و صادرات"},{key:"budget",label:"بودجه"},{key:"fixed_assets",label:"دارایی ثابت"},{key:"payroll",label:"حقوق و دستمزد"},{key:"audit_controls",label:"حسابرسی و کنترل داخلی"},{key:"holding_consolidation",label:"هلدینگ و تلفیق"},{key:"period_close",label:"بستن دوره"},{key:"harvey_ai",label:"Harvey مالی"},{key:"offline_sync",label:"همگام‌سازی آفلاین"},{key:"international_comms",label:"روابط بین‌الملل"}].map(m=>({...m,status:"not_run",evidence:{message:"برای این بخش هنوز آزمون واقعی ثبت نشده است."}}));
  return <main dir="rtl" style={{padding:"28px",maxWidth:1100,margin:"auto"}}>
    <header>
      <div style={{fontSize:13,opacity:.65}}>ماژول مستقل / کنترل کیفیت</div>
      <h1>سناریوی تست</h1>
      <p>محیط کنترل کیفیت برای اجرای سناریوهای تجهیزات پزشکی، ثبت شواهد، بررسی نتایج مورد انتظار و تفکیک آزمون‌های قبول، رد و اجرا‌نشده. این ماژول پس از نهایی‌سازی قابل غیرفعال‌سازی و پنهان‌سازی است.</p>
    </header>
    {authState.type!=="authenticated"&&<section role="status" style={{border:"1px solid var(--border)",borderRadius:14,padding:16,marginTop:18,background:"var(--card)"}}>
      <strong>{authState.type==="loading"?"در حال بررسی نشست":"پیش‌نمایش امن — اجرای داده و عملیات مالی غیرفعال است"}</strong>
      <p style={{margin:"6px 0 10px"}}>می‌توانید ساختار سناریو، معیارهای پذیرش و دامنه آزمون را مرور کنید. برای جلوگیری از دسترسی ناخواسته به داده‌های مالی، تا زمان احراز هویت هیچ داده‌ای خوانده، ساخته یا حذف نمی‌شود؛ این پیش‌نمایش از شرکت اصلی جداست.</p>
      {authState.type==="unauthenticated"&&<Button variant="secondary" onClick={()=>navigate("/login")}>ورود برای اجرای آزمون واقعی</Button>}
    </section>}
    <section style={{border:"1px solid var(--border)",borderRadius:16,padding:20,marginTop:20}}>
      <h2>اجرای داده‌های آزمایشی پایه</h2>
      <p>داده‌های سناریو در شرکت مستقل «محیط مستقل سناریوی تست - DEMO-1405» ساخته می‌شوند و شرکت اصلی مالی دست‌نخورده می‌ماند. پاک‌سازی نیز فقط رکوردهای دارای شناسه/پیشوند سناریو را در همین محیط جداگانه هدف می‌گیرد. نتیجه فقط بر اساس کنترل‌های داده‌محور اعلام می‌شود و بخش‌های آزمون‌نشده موفق محسوب نمی‌شوند.</p>
      <div style={{display:"flex",gap:10,flexWrap:"wrap"}}>
        <Button onClick={()=>run.mutate()} disabled={authState.type!=="authenticated"||run.isPending||reset.isPending}>{run.isPending?"در حال ساخت…":"ساخت / اجرای سناریوی تست"}</Button>
        <Button variant="secondary" onClick={()=>{if(window.confirm("فقط رکوردهای شناسایی‌شده به‌عنوان داده آزمایشی پاک شوند؟ این کار برگشت‌پذیر نیست."))reset.mutate()}} disabled={authState.type!=="authenticated"||run.isPending||reset.isPending}>{reset.isPending?"در حال پاک‌سازی…":"حذف داده‌های آزمایشی"}</Button>
      </div>
      {(run.error||reset.error)&&<p style={{color:"var(--danger)"}}>{((run.error||reset.error) as Error).message}</p>}
    </section>
    <section style={{display:"grid",gridTemplateColumns:"repeat(auto-fit,minmax(210px,1fr))",gap:12,marginTop:18}}>
      {[["واردات ۱۰۰ مانیتور","۶٫۸۵ میلیارد تومان","۶۰٬۰۰۰ دلار + حمل، بیمه، گمرک و هزینه داخلی"],["تولید ۵۰ محصول","۷۳۰ میلیون تومان","مواد ۵۳۰ + دستمزد ۱۲۰ + سربار ۸۰ میلیون"],["صادرات ۱۰ محصول","۹۴۵ میلیون تومان فروش","بهای فروش ۱۴۶ میلیون؛ سود ناخالص ۷۹۹ میلیون"],["حقوق ۳۰ نفر","۱٫۵۷۹ میلیارد ناخالص","حقوق پایه ۱٫۳۸۴ میلیارد؛ ارقام کسورات صرفاً فرضی"]].map(([title,value,note])=><div key={title} style={{border:"1px solid var(--border)",borderRadius:14,padding:16}}><small style={{opacity:.7}}>{title}</small><strong style={{display:"block",fontSize:20,marginTop:8}}>{value}</strong><p style={{fontSize:12,opacity:.75,marginBottom:0}}>{note}</p></div>)}
    </section>
    <section style={{display:"grid",gridTemplateColumns:"repeat(auto-fit,minmax(180px,1fr))",gap:12,marginTop:18}}>
      {[
        ["اسناد حسابداری",d?.vouchers],["ردیف سند حسابداری",d?.voucherLines],["اسناد انبار",d?.inventoryDocuments],
        ["ردیف اسناد انبار",d?.inventoryDocumentLines],["اقلام",d?.items],["طرف‌حساب",d?.parties],
        ["حساب بانکی",d?.bankAccounts],["صندوق",d?.cashAccounts],["چک",d?.checks],["صورت‌حساب بانکی",d?.statementLines]
      ].map(([a,b])=><div key={String(a)} style={{border:"1px solid var(--border)",borderRadius:14,padding:16}}><small>{a}</small><strong style={{display:"block",fontSize:26,marginTop:6}}>{b??"—"}</strong></div>)}
    </section>
    <section style={{border:"1px solid var(--border)",borderRadius:16,padding:20,marginTop:18}}>
      <h2>کنترل‌های مالی مرجع</h2>
      <div style={{display:"grid",gap:10}}>
        <p>{ok(d?.voucherBalanced)} تراز بدهکار و بستانکار: {d?.voucherBalanced?"متعادل":"مغایر"}</p>
        <p>{ok(c?.inventoryAccountingMatch)} انبار ↔ حساب موجودی: {c?.inventoryAccountingMatch?"مطابق":"مغایر"}</p>
        <p>{ok(c?.balanceSheetBalanced)} ترازنامه: {c?.balanceSheetBalanced?"متوازن":"نامتوازن"}</p>
        <p>{ok(d?.bankMatch)} کنترل تطبیق بانکی: {d?.bankMatch?"تمام ردیف‌های موجود تطبیق خورده‌اند":"مغایرت یا ردیف تطبیق‌نیافته وجود دارد"}</p>
        <p>ردیف‌های صورت‌حسابِ تطبیق‌یافته: <b>{d?.matchedStatementLines??"—"}</b> از <b>{d?.statementLines??"—"}</b></p>
        <p>مانده بانک: <b>{money(d?.bankBalance)}</b> — انتظار: <b>{money(c?.bankExpected)}</b></p>
        <p>مانده صندوق: <b>{money(d?.cashBalance)}</b> — انتظار: <b>{money(c?.cashExpected)}</b></p>
        <p>موجودی حسابداری: <b>{money(c?.inventoryLedger)}</b> — موجودی انبار: <b>{money(c?.inventoryStockValue)}</b></p>
        <p>سود عملیاتی سناریو: <b>{money(c?.profit)}</b> — انتظار: <b>{money(c?.profitExpected)}</b></p>
        <p>دارایی‌ها: <b>{money(c?.assets)}</b> — بدهی + حقوق مالکانه: <b>{money(c?.liabilitiesAndEquity)}</b></p>
      </div>
    </section>
    <section style={{border:"1px solid var(--border)",borderRadius:16,padding:20,marginTop:18}}>
      <h2>ماتریس آزمون یکپارچه ماژول‌ها</h2>
      <p>ماژول‌های آزمون‌شده، ردشده و هنوز فاقد سناریوی پذیرش از هم جدا شده‌اند. با ساخت هر ماژول جدید، باید سناریو و معیار پذیرش آن به همین ماتریس اضافه شود؛ «آزمون نشده» به معنی موفقیت نیست.</p>
      <div style={{display:"grid",gridTemplateColumns:"repeat(auto-fit,minmax(230px,1fr))",gap:10}}>
        {((q.data?.moduleCoverage?.length?q.data.moduleCoverage:previewModules) as any[]).map((m:any)=><div key={m.key} style={{border:"1px solid var(--border)",borderRadius:12,padding:12}}>
          <div style={{display:"flex",justifyContent:"space-between",gap:8,alignItems:"start"}}>
            <strong>{m.label}</strong><span style={{fontSize:12,color:statusColor(m.status),whiteSpace:"nowrap"}}>{statusLabel(m.status)}</span>
          </div>
          <small style={{display:"block",opacity:.7,marginTop:6}}>شناسه آزمون: {m.key}</small>
          <pre style={{fontSize:11,whiteSpace:"pre-wrap",overflowWrap:"anywhere",marginBottom:0}}>{JSON.stringify(m.evidence,null,2)}</pre>
        </div>)}
      </div>
      {q.data&&<p style={{fontWeight:700,marginTop:14}}>وضعیت کنترل‌های پایه: {q.data.allCorePassed?"همه کنترل‌های پایه قبول شده‌اند":"حداقل یک کنترل پایه رد شده یا داده آزمون کافی نیست"}</p>}
    </section>
    <section style={{border:"1px solid var(--border)",borderRadius:16,padding:20,marginTop:18}}>
      <h2>دامنه سناریوی جامع تجهیزات پزشکی</h2>
      <ol>
        <li>افتتاحیه، کدینگ حساب‌ها، تراز آزمایشی و کنترل توازن اسناد</li>
        <li>انبار تجهیزات پزشکی: مانیتور علائم حیاتی، پمپ تزریق، یونیت دندان‌پزشکی، آنالایزر، اقلام مصرفی و قطعات</li>
        <li>واردات ۱۰۰ مانیتور با فاکتور ۶۰٬۰۰۰ دلار، نرخ آزمایشی ۱۰۰٬۰۰۰ تومان و هزینه‌های حمل، بیمه و ترخیص؛ بهای کل مورد انتظار ۶٫۸۵ میلیارد تومان</li>
        <li>تولید آزمایشی ۵۰ محصول؛ مواد ۵۳۰، دستمزد ۱۲۰ و سربار ۸۰ میلیون تومان؛ کل بهای ساخت ۷۳۰ میلیون تومان</li>
        <li>فروش داخلی، دریافتنی‌ها، تخفیف، برگشت از فروش، صادرات و تسعیر ارز</li>
        <li>حقوق ۳۰ نفر با جمع حقوق پایه ۱٫۳۸۴ میلیارد تومان در ماه؛ مزایا و کسورات به‌عنوان پارامتر آزمایشی و نه نرخ قانونی قطعی</li>
        <li>خزانه، چک، صورت‌حساب بانکی، تطبیق بانک و صندوق</li>
        <li>دارایی ثابت، استهلاک، بودجه، مالیات و ارزش افزوده</li>
        <li>هلدینگ، معاملات درون‌گروهی، حذف سود تحقق‌نیافته و سهم اقلیت</li>
        <li>کنترل‌های حسابرسی: سند نامتوازن، حساب غیرفعال، موجودی منفی، فاکتور تکراری، تطبیق تکراری بانک، تغییر سند قطعی و دسترسی غیرمجاز</li>
      </ol>
    </section>
    <p style={{marginTop:18,opacity:.65}}>پس از تکمیل آزمون‌ها: ابتدا داده‌های آزمایشی را حذف کنید؛ سپس از «شخصی‌سازی منو» گزینه پنهان‌سازی را فعال کنید یا در «ماژول‌های مالی» ماژول سناریوی تست را غیرفعال سازید. تا وقتی آزمون‌های هر بخش اجرا و ثبت نشده‌اند، وضعیت آن بخش «آزمون‌نشده» باقی می‌ماند.</p>
  </main>;
}