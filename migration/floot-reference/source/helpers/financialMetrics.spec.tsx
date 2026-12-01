import {calculateFinancialMetrics} from "./financialMetrics";

describe("calculateFinancialMetrics",()=>{
 it("calculates core ratios from leaf accounts and Persian account types",()=>{
  const result=calculateFinancialMetrics([
   {isLeaf:true,accountType:"دارایی",balance:1000},
   {isLeaf:true,accountType:"بدهی",balance:400},
   {isLeaf:true,accountType:"حقوق صاحبان سهام",balance:500},
   {isLeaf:true,accountType:"درآمد",balance:300},
   {isLeaf:true,accountType:"هزینه",balance:200},
   {isLeaf:false,accountType:"دارایی",balance:9999},
  ]);
  expect(result.assets).toBe(1000);
  expect(result.profit).toBe(100);
  expect(result.balanceDifference).toBe(0);
  expect(result.ratios.debt).toBe(0.4);
  expect(result.ratios.equity).toBe(0.5);
  expect(result.ratios.debtToEquity).toBe(0.8);
  expect(result.ratios.profitMargin).toBeCloseTo(1/3,6);
  expect(result.ratios.roa).toBe(0.1);
  expect(result.ratios.roe).toBe(0.2);
 });
 it("supports English account types and returns null for zero denominators",()=>{
  const result=calculateFinancialMetrics([{isLeaf:true,accountType:"asset",balance:0},{isLeaf:true,accountType:"revenue",balance:0},{isLeaf:true,accountType:"liability",balance:20}]);
  expect(result.ratios.debt).toBeNull();
  expect(result.ratios.profitMargin).toBeNull();
  expect(result.classified).toBe(3);
 });
});
   30