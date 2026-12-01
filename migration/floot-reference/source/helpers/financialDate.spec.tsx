import { financialDateToIso, formatFinancialDate } from "./financialDate";

describe("financialDateToIso", () => {
  it("converts Jalali dates to Gregorian ISO dates", () => {
    expect(financialDateToIso("1405/07/09")).toBe("2026-10-01T00:00:00Z");
  });

  it("accepts hyphenated Jalali dates instead of treating them as Gregorian", () => {
    expect(financialDateToIso("1405-07-09")).toBe("2026-10-01T00:00:00Z");
    expect(financialDateToIso("۱۴۰۵-۰۷-۰۹")).toBe("2026-10-01T00:00:00Z");
  });

  it("accepts Persian digits and end-of-day boundaries", () => {
    expect(financialDateToIso("۱۴۰۵/۰۷/۰۹", true)).toBe("2026-10-01T23:59:59.999Z");
  });

  it("formats a date in the selected calendar without timezone drift", () => {
    expect(formatFinancialDate("2026-10-01", "gregorian")).toBe("2026-10-01");
    expect(formatFinancialDate("2026-10-01", "jalali")).toBe("۱۴۰۵/۰۷/۰۹");
  });

  it("rejects impossible Gregorian dates", () => {
    expect(() => financialDateToIso("2026-02-30")).toThrow();
  });

  it("rejects invalid month and day values", () => {
    expect(() => financialDateToIso("1405/13/01")).toThrow();
    expect(() => financialDateToIso("1405/07/32")).toThrow();
    expect(() => financialDateToIso("1403/12/30")).not.toThrow();
    expect(() => financialDateToIso("1404/12/30")).toThrow();
  });
});