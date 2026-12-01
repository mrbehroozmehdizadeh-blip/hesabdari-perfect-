import { financialPeriodToIsoRange } from "./financialPeriod";

describe("financialPeriodToIsoRange", () => {
  it("converts a Jalali month to its exact Gregorian half-open range", () => {
    expect(financialPeriodToIsoRange(1405, 7)).toEqual({
      start: "2026-09-23T00:00:00Z",
      endExclusive: "2026-10-23T00:00:00Z",
    });
  });

  it("crosses the Jalali year boundary", () => {
    const range = financialPeriodToIsoRange(1405, 12);
    expect(range.start).toBe("2027-02-20T00:00:00Z");
    expect(new Date(range.endExclusive).getTime()).toBeGreaterThan(new Date(range.start).getTime());
  });

  it("rejects invalid periods", () => {
    expect(() => financialPeriodToIsoRange(1405, 0)).toThrow();
    expect(() => financialPeriodToIsoRange(1405, 13)).toThrow();
  });
});