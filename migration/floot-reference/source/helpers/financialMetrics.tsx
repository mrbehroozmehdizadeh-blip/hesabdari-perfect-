export type FinancialMetricRow = { isLeaf?: boolean; accountType?: string; balance?: number | string };
const kindOf=(value:unknown):string=>{const x=String(value||"").trim().toLowerCase();if(["asset","دارایی"].includes(x))return"asset";if(["liability","بدهی"].includes(x))return"liability";if(["equity","حقوق صاحبان سهام"].includes(x))return"equity";if(["revenue","درآمد"].includes(x))return"revenue";if(["expense","هزینه"].includes(x))return"expense";return"other"};
const ratio=(numerator:number,denominator:number):number|null=>denominator>0?numerator/denominator:null;
export function calculateFinancialMetrics(rows:FinancialMetricRow[]){
 const leaves=rows.filter(row=>row.isLeaf===true);
 const total=(kind:string)=>leaves.filter(row=>kindOf(row.accountType)===kind).reduce((sum,row)=>sum+(Number(row.balance)||0),0);
 const assets=total("asset"),liabilities=total("liability"),equity=total("equity"),revenue=total("revenue"),expenses=total("expense"),profit=revenue-expenses;
 return{assets,liabilities,equity,revenue,expenses,profit,balanceDifference:assets-liabilities-equity-profit,ratios:{debt:ratio(liabilities,assets),equity:ratio(equity,assets),debtToEquity:ratio(liabilities,equity),profitMargin:ratio(profit,revenue),roa:ratio(profit,assets),roe:ratio(profit,equity)},classified:leaves.filter(row=>kindOf(row.accountType)!=="other").length,leafCount:leaves.length};
}
