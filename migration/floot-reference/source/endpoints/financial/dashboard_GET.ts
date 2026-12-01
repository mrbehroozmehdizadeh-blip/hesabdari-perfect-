import { db } from "../../helpers/db";
import { getServerUserSession } from "../../helpers/getServerUserSession";
import { NotAuthenticatedError } from "../../helpers/getSetServerSession";
import superjson from "superjson";
import { ensureDefaultAccounts } from "../../helpers/ensureDefaultAccounts";
import { classifyCashFlow } from "../../helpers/cashFlowClassification";

export async function handle(request: Request) {
  let user: Awaited<ReturnType<typeof getServerUserSession>>["user"];
  try {
    ({ user } = await getServerUserSession(request));
  } catch (error) {
    if (error instanceof NotAuthenticatedError) {
      return new Response(superjson.stringify({ error: "Not authenticated" }), {
        status: 401,
        headers: { "Content-Type": "application/json" },
      });
    }
    throw error;
  }
  let company = await db.selectFrom("companies").selectAll().where("ownerUserId", "=", String(user.id)).orderBy("id", "asc").executeTakeFirst();
  if (!company) company = await db.insertInto("companies").values({ ownerUserId: String(user.id), name: "شرکت نمونه تجهیزات پزشکی", fiscalYear: 1405 }).returningAll().executeTakeFirstOrThrow();
  await ensureDefaultAccounts(String(company.id));

  const [accounts, vouchers, lines, bankTransactions, cashTransactions] = await Promise.all([
    db.selectFrom("accounts").select(["id", "code", "name", "accountType", "accountLevel", "parentId"]).where("companyId", "=", company.id).where("isActive", "=", true).orderBy("code", "asc").execute(),
    db.selectFrom("vouchers").selectAll().where("companyId", "=", company.id).orderBy("voucherDate", "desc").limit(10).execute(),
    db.selectFrom("voucherLines").innerJoin("vouchers", "vouchers.id", "voucherLines.voucherId").innerJoin("accounts", "accounts.id", "voucherLines.accountId").select(["voucherLines.voucherId", "voucherLines.accountId", "voucherLines.debit", "voucherLines.credit", "accounts.code"]).where("vouchers.companyId", "=", company.id).where("vouchers.status", "=", "posted").execute(),
    db.selectFrom("bankTransactions").select(["transactionDate", "transactionType", "amount"]).where("companyId", "=", company.id).execute(),
    db.selectFrom("treasuryCashTransactions").select(["transactionDate", "transactionType", "amount"]).where("companyId", "=", company.id).execute(),
  ]);

  const voucherSums = new Map<string, { debit: number; credit: number }>();
  let assets = 0, receivable = 0, payable = 0, revenue = 0, expense = 0;
  for (const line of lines) {
    const debit = Number(line.debit || 0), credit = Number(line.credit || 0), code = String(line.code);
    const sum = voucherSums.get(String(line.voucherId)) ?? { debit: 0, credit: 0 };
    sum.debit += debit; sum.credit += credit; voucherSums.set(String(line.voucherId), sum);
    // Account types are localized in this project; use the stable chart-code families.
    if (code.startsWith("1")) assets += debit - credit;
    if (code.startsWith("1103")) receivable += debit - credit;
    if (code.startsWith("2101")) payable += credit - debit;
    if (code.startsWith("4")) revenue += credit - debit;
    if (code.startsWith("5")) expense += debit - credit;
  }

  const now = new Date();
  const months = Array.from({ length: 6 }, (_, index) => {
    const date = new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth() - (5 - index), 1));
    return { key: `${date.getUTCFullYear()}-${String(date.getUTCMonth() + 1).padStart(2, "0")}`, label: date.toLocaleDateString("fa-IR", { month: "short", timeZone: "UTC" }) };
  });
  const treasuryTransactions = [...bankTransactions, ...cashTransactions];
  const cashFlow = months.map(month => {
    let inflow = 0, outflow = 0;
    for (const transaction of treasuryTransactions) {
      const date = new Date(transaction.transactionDate);
      if (!Number.isFinite(date.getTime())) continue;
      const key = `${date.getUTCFullYear()}-${String(date.getUTCMonth() + 1).padStart(2, "0")}`;
      if (key !== month.key) continue;
      const direction = classifyCashFlow(String(transaction.transactionType));
      if (direction === "internal") continue;
      if (direction === "inflow") inflow += Number(transaction.amount || 0);
      else outflow += Number(transaction.amount || 0);
    }
    return { month: month.label, inflow, outflow };
  });

  return new Response(superjson.stringify({
    company: { id: String(company.id), name: company.name, fiscalYear: company.fiscalYear },
    kpis: { assets: assets.toLocaleString("fa-IR"), receivable: receivable.toLocaleString("fa-IR"), payable: payable.toLocaleString("fa-IR"), profit: (revenue - expense).toLocaleString("fa-IR") },
    cashFlow,
    accounts: accounts.map(account => ({ id: String(account.id), code: account.code, name: account.name, accountType: account.accountType, accountLevel: Number(account.accountLevel), parentId: account.parentId ? String(account.parentId) : null })),
    vouchers: vouchers.map(voucher => ({ id: String(voucher.id), no: voucher.voucherNo, date: new Date(voucher.voucherDate).toLocaleDateString("fa-IR"), desc: voucher.description, debit: (voucherSums.get(String(voucher.id))?.debit ?? 0).toLocaleString("fa-IR"), credit: (voucherSums.get(String(voucher.id))?.credit ?? 0).toLocaleString("fa-IR"), status: voucher.status })),
  }), { headers: { "Content-Type": "application/json" } });
}
