import { calculateImportLandedCost, calculatePayrollScenario } from "./demoScenarioMath";
describe("medical equipment scenario math", () => {
  it("adds foreign goods, freight, insurance, customs, and local costs", () => {
    expect(calculateImportLandedCost({foreignGoods:60000,freightForeign:3000,insuranceForeign:500,exchangeRate:100000,customsLocal:450000000,otherLocal:50000000})).toBe(6850000000);
  });
  it("reconciles the 30-person payroll fixture", () => {
    const bases=[120,85,90,70,65,70,60,55,60,55,45,35,35,32,40,40,30,22,22,22,35,38,38,30,30,30,42,30,30,28].map(x=>x*1000000);
    const s=calculatePayrollScenario(bases).summary;
    expect(s.headcount).toBe(30);expect(s.baseTotal).toBe(1384000000);expect(s.grossTotal).toBe(1579000000);
    expect(s.employeeInsuranceTotal).toBe(87500000);expect(s.employerInsuranceTotal).toBe(287500000);expect(s.taxTotal).toBe(65000000);
    expect(s.netTotal).toBe(1426500000);expect(s.totalEmployerCost).toBe(1866500000);
  });
});
