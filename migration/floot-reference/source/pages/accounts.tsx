import {useMemo,useState} from "react";
import {useQuery,useQueryClient} from "@tanstack/react-query";
import {useNavigate} from "react-router-dom";
import {Button} from "../components/Button";
import {Input} from "../components/Input";
import {postAccount} from "../endpoints/financial/account_POST.schema";
import {getAccounts} from "../endpoints/financial/accounts_GET.schema";
import styles from "./accounts.module.css";
import {MAX_ACCOUNT_LEVEL,nextChildCode,levelLabel} from "../helpers/accountCoding";

const types={asset:"دارایی",liability:"بدهی",equity:"حقوق صاحبان سهام",revenue:"درآمد",expense:"هزینه"} as Record<string,string>;
const debitTypes=new Set(["asset","expense"]);

export default function Accounts(){
 const navigate=useNavigate(),qc=useQueryClient();
 const {data,isLoading,error}=useQuery({queryKey:["accounts"],queryFn:getAccounts});
 const rows=data?.accounts??[];
 const [selected,setSelected]=useState<any>(null),[expanded,setExpanded]=useState<Set<string>>(new Set()),[open,setOpen]=useState(false),[editing,setEditing]=useState<any>(null),[name,setName]=useState(""),[type,setType]=useState("asset"),[code,setCode]=useState(""),[message,setMessage]=useState("");
 const byParent=useMemo(()=>{const m=new Map<string,any[]>();for(const a of rows){const k=a.parentId?String(a.parentId):"root";if(!m.has(k))m.set(k,[]);m.get(k)!.push(a)}return m},[rows]);
 const children=(id:string)=>byParent.get(id)??[];
 const roots=byParent.get("root")??[];
 const toggle=(id:string)=>setExpanded(s=>{const n=new Set(s);n.has(id)?n.delete(id):n.add(id);return n});
 const levelName=(n:number)=>levelLabel(n);
 const nextCode=(parent:any)=>{if(!parent){const nums=roots.filter((x:any)=>x.isActive!==false).map((x:any)=>Number(x.code)).filter(Number.isFinite);return String(Math.max(0,...nums)+1)}return nextChildCode(String(parent.code),children(String(parent.id)).filter((x:any)=>x.isActive!==false).map((x:any)=>String(x.code)))};
 const openCreate=(parent:any)=>{if(Number(parent?.accountLevel)>=MAX_ACCOUNT_LEVEL){setMessage("حداکثر ۱۰ لایه تفصیلی مجاز است.");return}setSelected(parent);setEditing(null);setName("");setType(parent?.accountType||"asset");try{setCode(nextCode(parent));setOpen(true)}catch(e){setMessage(e instanceof Error?e.message:"ظرفیت کدینگ تکمیل شده است");return}if(parent)setExpanded(s=>new Set(s).add(String(parent.id)))};
 const edit=(a:any)=>{setSelected(a);setEditing(a);setName(a.name);setType(a.accountType);setCode(a.code);setOpen(true)};
 async function save(){try{const parent=editing?rows.find((a:any)=>String(a.id)===String(editing.parentId)):selected;const payload:any={action:editing?"update":"create",code,name:name.trim(),accountType:type,accountLevel:editing?Number(editing.accountLevel):(parent?Number(parent.accountLevel)+1:0)};if(editing)payload.id=String(editing.id);if(parent)payload.parentId=String(parent.id);await postAccount(payload);setMessage(editing?"ویرایش با موفقیت انجام شد.":"حساب جدید با موفقیت ایجاد شد.");setOpen(false);await Promise.all([qc.invalidateQueries({queryKey:["accounts"]}),qc.invalidateQueries({queryKey:["financial-dashboard"]})]);}catch(e){setMessage(e instanceof Error?e.message:"ذخیره ناموفق بود")}}
 async function remove(a:any){if(!confirm("حساب حذف شود؟ حساب دارای فرزند یا گردش قابل حذف فیزیکی نیست."))return;try{await postAccount({action:"delete",id:String(a.id),code:String(a.code),name:String(a.name),accountType:a.accountType,accountLevel:Number(a.accountLevel)});setMessage("عملیات حذف انجام شد.");setSelected(null);await qc.invalidateQueries({queryKey:["accounts"]})}catch(e){setMessage(e instanceof Error?e.message:"حذف ناموفق بود")}}
 const tree=(list:any[],depth=0):any=>list.map(a=><div key={a.id}><div className={styles.treeRow} style={{paddingRight:depth*24}} onClick={()=>setSelected(a)}><button className={styles.chevron} onClick={e=>{e.stopPropagation();children(String(a.id)).length&&toggle(String(a.id))}} disabled={!children(String(a.id)).length}>{children(String(a.id)).length?(expanded.has(String(a.id))?"▼":"◀"):"•"}</button><div className={styles.accountMain}><b>{a.code}</b><span>{a.name}</span><small>{levelName(Number(a.accountLevel))} · {types[a.accountType]||a.accountType}</small></div></div>{expanded.has(String(a.id))&&tree(children(String(a.id)),depth+1)}</div>);
 return <main className={styles.page} dir="rtl">
 <header className={styles.header}><div><span>حسابداری / سرفصل‌ها</span><h1 className={styles.title}>ساختار درختی سرفصل‌ها</h1><p>معین را انتخاب کنید و هر تعداد لایه تفصیلی مورد نیاز را زیر آن بسازید.</p></div><div><Button variant="secondary" onClick={()=>navigate("/vouchers")}>ثبت سند</Button></div></header>
 <section className={styles.workspace}>
  <div className={styles.card}><h3>حساب‌های معین</h3><p className={styles.muted}>با انتخاب هر معین، درخت کامل آن در سمت مقابل نمایش داده می‌شود.</p>{isLoading?<div className={styles.empty}>در حال دریافت...</div>:error?<div className={styles.empty}>خطا در دریافت سرفصل‌ها</div>:<div className={styles.tree}>{roots.filter((a:any)=>Number(a.accountLevel)===0).flatMap((a:any)=>children(String(a.id))).map((a:any)=><div key={a.id} className={styles.treeRow+" "+(selected?.id===a.id?styles.selected:"")} onClick={()=>setSelected(a)}><span>›</span><div className={styles.accountMain}><b>{a.code}</b><span>{a.name}</span><small>معین · {types[a.accountType]||a.accountType}</small></div></div>)}</div>}</div>
  <div className={styles.card}><div className={styles.detailHeader}><div>{selected?<><h3>{selected.code} — {selected.name}</h3><p>{levelName(Number(selected.accountLevel))} · {types[selected.accountType]||selected.accountType}</p></>:<h3>انتخاب یک حساب معین</h3>}</div>{selected&&<div><Button onClick={()=>openCreate(selected)}>＋ ایجاد زیرحساب</Button><Button variant="ghost" onClick={()=>edit(selected)}>ویرایش</Button><Button variant="ghost" onClick={()=>remove(selected)}>حذف</Button></div>}</div>{selected?<div className={styles.tree}>{tree(children(String(selected.id)))}</div>:<div className={styles.empty}>برای شروع یکی از حساب‌های معین را انتخاب کنید.</div>}</div>
 </section>
 {open&&<section className={styles.card}><h3>{editing?"ویرایش سرفصل":"ایجاد زیرحساب"}</h3>{!editing&&selected&&<div className={styles.parentBox}>والد: <b>{selected.code} — {selected.name}</b><span> → سطح بعدی: {levelName(Number(selected.accountLevel)+1)}</span></div>}<div className={styles.formRow}><label>کد سرفصل<Input value={code} readOnly/></label><label>عنوان سرفصل<Input value={name} onChange={e=>setName(e.target.value)}/></label></div><div><Button variant="secondary" onClick={()=>setOpen(false)}>انصراف</Button> <Button disabled={!name.trim()} onClick={save}>ذخیره</Button></div></section>}
 {!selected&&<section className={styles.card}><Button onClick={()=>openCreate(null)}>＋ ایجاد گروه اصلی حساب</Button></section>}
 {message&&<section className={styles.card}><strong>{message}</strong></section>}
 </main>
}
   41