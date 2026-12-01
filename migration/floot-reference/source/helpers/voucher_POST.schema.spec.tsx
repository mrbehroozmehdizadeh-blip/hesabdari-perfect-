import { schema } from "../endpoints/financial/voucher_POST.schema";

describe("voucher schema", () => {
  it("accepts the manual date format", () => {
    const result = schema.safeParse({
      description: "خرید تجهیزات",
      voucherDate: "2026-09-29",
      lines: [
        { accountId: "1", debit: 100, credit: 0 },
        { accountId: "2", debit: 0, credit: 100 },
      ],
    });
    expect(result.success).toBeTrue();
  });

  it("accepts a Persian date string at the API boundary", () => {
    const result = schema.safeParse({
      description: "آزمایش",
      voucherDate: "1405/07/07",
      lines: [
        { accountId: "1", debit: 100, credit: 0 },
        { accountId: "2", debit: 0, credit: 100 },
      ],
    });
    expect(result.success).toBeTrue();
  });
});
