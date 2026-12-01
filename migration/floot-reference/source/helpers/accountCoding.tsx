export const MAX_ACCOUNT_LEVEL = 11;
export const MAX_DETAIL_LAYERS = 10;

export function accountLevelFromCode(code:string){
  const c=String(code||"").trim();
  return c.length===1 ? 0 : Math.floor(c.length/2);
}

export function expectedCodeLength(level:number){
  return level===0 ? 1 : level*2;
}

export function levelLabel(level:number){
  return level===0 ? "کل" : level===1 ? "معین" : `تفصیلی ${level-1}`;
}

export function nextChildCode(parentCode:string,siblingCodes:string[]){
  const base=String(parentCode);
  const suffixes=siblingCodes
    .filter(c=>String(c).startsWith(base))
    .map(c=>String(c).slice(base.length))
    .filter(s=>/^\d{2}$/.test(s))
    .map(Number);
  const next=Math.max(0,...suffixes)+1;
  if(next>99) throw new Error("ظرفیت کدینگ این سطح تکمیل شده است؛ ساختار کدینگ را در تنظیمات اصلاح کنید.");
  return base+String(next).padStart(2,"0");
}

export function validateAccountCode(code:string,level:number,parentCode?:string){
  const c=String(code||"").trim();
  if(!/^\d+$/.test(c)) return "کدینگ باید فقط شامل ارقام باشد.";
  const len=expectedCodeLength(level);
  if(c.length!==len) return `کد سطح ${level} باید ${len} رقم باشد.`;
  if(level>0 && parentCode && !c.startsWith(parentCode)) return "کد حساب باید زیرمجموعه کد والد باشد.";
  return null;
}