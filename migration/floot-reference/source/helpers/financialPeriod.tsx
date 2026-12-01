import { financialDateToIso } from "./financialDate";

/** Returns the UTC half-open date range for a Jalali financial period. */
export function financialPeriodToIsoRange(periodYear: number, periodMonth: number): { start: string; endExclusive: string } {
  const year = Number(periodYear);
  const month = Number(periodMonth);
  if (!Number.isInteger(year) || year < 1300 || year > 1600 || !Number.isInteger(month) || month < 1 || month > 12) {
    throw new Error("سال یا ماه دوره مالی نامعتبر است");
  }
  const nextYear = month === 12 ? year + 1 : year;
  const nextMonth = month === 12 ? 1 : month + 1;
  const start = financialDateToIso(`${year}/${String(month).padStart(2, "0")}/01`);
  const endExclusive = financialDateToIso(`${nextYear}/${String(nextMonth).padStart(2, "0")}/01`);
  return { start, endExclusive };
}