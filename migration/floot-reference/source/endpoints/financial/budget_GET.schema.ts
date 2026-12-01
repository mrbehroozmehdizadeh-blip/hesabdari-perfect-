import superjson from "superjson";
export type OutputType=any;
export const getBudgeting=async(init?:RequestInit):Promise<OutputType>=>{const r=await fetch("/_api/financial/budget",{...init});const raw=await r.text();const data=superjson.parse<any>(raw);if(!r.ok)throw new Error(data?.error||"دریافت بودجه ناموفق بود");return data};