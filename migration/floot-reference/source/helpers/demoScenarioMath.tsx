export type PayrollScenarioRow = {
  base: number; benefits: number; insuredBase: number; employeeInsurance: number;
  employerInsurance: number; gross: number; tax: number; net: number; totalCost: number;
};
export function allocateProportionally(total: number, weights: number[]): number[] {
  if (!weights.length || weights.some(x => !Number.isFinite(x) || x < 0)) throw new Error("وزن تخصیص نامعتبر است");
  const sum = weights.reduce((s, x) => s + x, 0);
  if (sum <= 0) throw new Error("مجموع وزن تخصیص باید مثبت باشد");
  const values = weights.map(x => Math.round(total * x / sum));
  values[values.length - 1] += total - values.reduce((s, x) => s + x, 0);
  return values;
}
export function calculateImportLandedCost(input: {foreignGoods:number;freightForeign:number;insuranceForeign:number;exchangeRate:number;customsLocal:number;clearanceLocal?:number;otherLocal?:number}): number {
  const values=[input.foreignGoods,input.freightForeign,input.insuranceForeign,input.exchangeRate,input.customsLocal,input.clearanceLocal??0,input.otherLocal??0];
  if(values.some(x=>!Number.isFinite(x)||x<0)||input.exchangeRate<=0)throw new Error("پارامتر بهای تمام‌شده واردات نامعتبر است");
  return (input.foreignGoods+input.freightForeign+input.insuranceForeign)*input.exchangeRate+input.customsLocal+(input.clearanceLocal??0)+(input.otherLocal??0);
}
export function calculatePayrollScenario(baseSalaries:number[]) {
  const baseTotal=baseSalaries.reduce((s,x)=>s+x,0);
  if(!baseSalaries.length||baseSalaries.some(x=>!Number.isFinite(x)||x<=0))throw new Error("فهرست حقوق پایه نامعتبر است");
  const benefitTotal=195_000_000,insuredBaseTotal=1_250_000_000;
  const benefits=allocateProportionally(benefitTotal,baseSalaries),insuredBases=allocateProportionally(insuredBaseTotal,baseSalaries);
  const employeeInsurance=allocateProportionally(87_500_000,insuredBases),employerInsurance=allocateProportionally(287_500_000,insuredBases);
  const gross=baseSalaries.map((base,i)=>base+benefits[i]),taxes=allocateProportionally(65_000_000,gross);
  const rows:PayrollScenarioRow[]=baseSalaries.map((base,i)=>({base,benefits:benefits[i],insuredBase:insuredBases[i],employeeInsurance:employeeInsurance[i],employerInsurance:employerInsurance[i],gross:gross[i],tax:taxes[i],net:gross[i]-employeeInsurance[i]-taxes[i],totalCost:gross[i]+employerInsurance[i]}));
  return {rows,summary:{headcount:rows.length,baseTotal,benefitTotal,grossTotal:rows.reduce((s,x)=>s+x.gross,0),employeeInsuranceTotal:rows.reduce((s,x)=>s+x.employeeInsurance,0),employerInsuranceTotal:rows.reduce((s,x)=>s+x.employerInsurance,0),taxTotal:rows.reduce((s,x)=>s+x.tax,0),netTotal:rows.reduce((s,x)=>s+x.net,0),totalEmployerCost:rows.reduce((s,x)=>s+x.totalCost,0)}};
}
