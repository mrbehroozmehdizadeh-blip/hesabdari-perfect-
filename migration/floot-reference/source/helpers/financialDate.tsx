/** Converts Gregorian ISO dates or Jalali dates (1405/07/09) to an ISO timestamp. */
export function formatFinancialDate(value: string | Date, calendar: "jalali" | "gregorian" = "jalali"): string {
  const date = value instanceof Date ? value : new Date(value + (value.length === 10 ? "T00:00:00Z" : ""));
  if (!Number.isFinite(date.getTime())) throw new Error("تاریخ نامعتبر است");
  if (calendar === "gregorian") {
    const parts = new Intl.DateTimeFormat("en-US-u-ca-gregory", { timeZone: "UTC", year: "numeric", month: "2-digit", day: "2-digit" }).formatToParts(date);
    const part = (key: string) => parts.find(x => x.type === key)?.value ?? "00";
    return part("year") + "-" + part("month") + "-" + part("day");
  }
  return new Intl.DateTimeFormat("fa-IR-u-ca-persian", { timeZone: "UTC", year: "numeric", month: "2-digit", day: "2-digit" }).format(date).replace(/-/g, "/");
}
function jalaliYearStartDays(year: number): number {
  const jy = year - 979;
  return 365 * jy + Math.floor(jy / 33) * 8 + Math.floor(((jy % 33) + 3) / 4);
}
function isJalaliLeapYear(year: number): boolean {
  return jalaliYearStartDays(year + 1) - jalaliYearStartDays(year) === 366;
}

export function financialDateToIso(value: string, endOfDay = false): string {
  const raw = String(value || "").trim().replace(/[۰-۹]/g, d => String("۰۱۲۳۴۵۶۷۸۹".indexOf(d)));
  const iso = raw.match(/^(\d{4})-(\d{2})-(\d{2})$/);
  if (iso && Number(iso[1]) >= 1700) {
    const y = Number(iso[1]), m = Number(iso[2]), d = Number(iso[3]);
    const date = new Date(Date.UTC(y, m - 1, d));
    if (date.getUTCFullYear() !== y || date.getUTCMonth() !== m - 1 || date.getUTCDate() !== d) throw new Error("تاریخ نامعتبر است");
    return `${raw}T${endOfDay ? "23:59:59.999" : "00:00:00"}Z`;
  }
  const parts = raw.split(/[\/-]/).map(Number);
  if (parts.length !== 3 || !parts.every(Number.isInteger)) throw new Error("تاریخ نامعتبر است؛ نمونه: 1405/07/09");
  const [jy, jm, jd] = parts;
  if (jy < 1300 || jy > 1600 || jm < 1 || jm > 12 || jd < 1 || jd > (jm <= 6 ? 31 : jm <= 11 ? 30 : 30)) throw new Error("تاریخ شمسی نامعتبر است");
  if (jm === 12 && jd === 30 && !isJalaliLeapYear(jy)) throw new Error("روز ۳۰ اسفند در این سال معتبر نیست");
  let days = 365 * (jy - 979) + Math.floor((jy - 979) / 33) * 8 + Math.floor(((jy - 979) % 33 + 3) / 4);
  for (let i = 1; i < jm; i++) days += i <= 6 ? 31 : 30;
  days += jd - 1;
  let g = days + 79;
  let gy = 1600 + 400 * Math.floor(g / 146097); g %= 146097;
  let leap = true;
  if (g >= 36525) { g--; gy += 100 * Math.floor(g / 36524); g %= 36524; if (g >= 365) g++; else leap = false; }
  gy += 4 * Math.floor(g / 1461); g %= 1461;
  if (g >= 366) { leap = false; g--; gy += Math.floor(g / 365); g %= 365; }
  const months = [31, leap ? 29 : 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31];
  let gm = 0; while (gm < 11 && g >= months[gm]) g -= months[gm++];
  const date = new Date(Date.UTC(gy, gm, g + 1));
  if (!Number.isFinite(date.getTime())) throw new Error("تاریخ شمسی نامعتبر است");
  const stamp = date.toISOString().slice(0, 10);
  return `${stamp}T${endOfDay ? "23:59:59.999" : "00:00:00"}Z`;
}