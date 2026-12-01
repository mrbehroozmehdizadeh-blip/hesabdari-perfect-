import { db } from "../../helpers/db";
import { getServerUserSession } from "../../helpers/getServerUserSession";
import { flootAi, FlootAiOutOfCreditsError } from "@floot/ai";
import { schema } from "./voucher_suggest_POST.schema";
import superjson from "superjson";

export async function handle(request: Request) {
  try {
    const { user } = await getServerUserSession(request);
    const input = schema.parse(superjson.parse(await request.text()));
    const company = await db.selectFrom("companies").selectAll().where("ownerUserId", "=", String(user.id)).orderBy("id", "asc").executeTakeFirst();
    if (!company) return new Response(superjson.stringify({ error: "شرکت مالی برای کاربر پیدا نشد" }), { status: 400 });
    const accounts = await db.selectFrom("accounts").select(["id", "code", "name", "accountType","accountLevel","parentId"]).where("companyId", "=", company.id).where("isActive", "=", true).where("accountLevel", ">=", 2).orderBy("code", "asc").execute();
    const childIds=new Set((await db.selectFrom("accounts").select("parentId").where("companyId","=",company.id).where("isActive","=",true).where("parentId","is not",null).execute()).map(a=>String(a.parentId)));
    const postableAccounts=accounts.filter(a=>!childIds.has(String(a.id)));
    const accountCatalog = postableAccounts.map(a => ({ id: String(a.id), code: a.code, name: a.name, type: a.accountType, level:Number(a.accountLevel), parentId:a.parentId?String(a.parentId):null }));
    const today = new Date().toISOString().slice(0, 10);
    const instructions = "تو دستیار حرفه‌ای ثبت سند حسابداری ایران هستی. ساختار حساب‌ها سلسله‌مراتبی است: کل، معین، سپس تفصیلی. فقط از حساب‌های موجود استفاده کن و هرگز شناسه یا کد اختراعی نساز. قانون قطعی ماهیت: دارایی و هزینه ذاتاً بدهکارند؛ بدهی، حقوق صاحبان سهام و درآمد ذاتاً بستانکارند. در سند عادی هر حساب فقط در ستون ماهیت خودش قرار می‌گیرد و نباید برای دارایی/هزینه بستانکار یا برای بدهی/حقوق/درآمد بدهکار پیشنهاد شود. اگر متن صراحتاً اصلاح، برگشت یا معکوس یک ثبت قبلی را بیان کند، می‌توان ماهیت را معکوس کرد؛ در غیر این صورت معکوس نکن. جمع بدهکار و بستانکار باید برابر باشد. اگر اطلاعات کافی نیست needsReview را true کن. تاریخ امروز " + today + " است. واحد پول شرکت " + company.currency + ". فهرست حساب‌ها: " + JSON.stringify(accountCatalog);
    const r = await flootAi.chat({
      model: "gpt-6-luna",
      reasoning: { effort: "low" },
      instructions,
      input: input.text,
      tools: [{
        type: "function",
        name: "propose_voucher",
        description: "Return a balanced draft accounting voucher.",
        parameters: {
          type: "object",
          properties: {
            description: { type: "string" },
            voucherDate: { type: "string" },
            explanation: { type: "string" },
            needsReview: { type: "boolean" },
            lines: {
              type: "array",
              items: {
                type: "object",
                properties: {
                  accountId: { type: ["string", "null"] },
                  accountName: { type: "string" },
                  debit: { type: "number" },
                  credit: { type: "number" },
                  description: { type: ["string", "null"] },
                },
                required: ["accountId", "accountName", "debit", "credit", "description"],
                additionalProperties: false,
              },
            },
          },
          required: ["description", "voucherDate", "explanation", "needsReview", "lines"],
          additionalProperties: false,
        },
        strict: true,
      }],
    });
    const call = r.output.find((item: any) => item.type === "function_call" && item.name === "propose_voucher");
    if (!call) return new Response(superjson.stringify({ error: "هوش مصنوعی نتوانست پیش‌نویس سند تولید کند" }), { status: 422 });
    const proposal = JSON.parse((call as any).arguments);
    const validIds = new Set(postableAccounts.map(a => String(a.id)));
    const lines = Array.isArray(proposal.lines) ? proposal.lines.map((l: any) => ({
      accountId: l.accountId && validIds.has(String(l.accountId)) ? String(l.accountId) : null,
      accountName: String(l.accountName ?? ""),
      debit: Number(l.debit) || 0,
      credit: Number(l.credit) || 0,
      description: l.description == null ? null : String(l.description),
    })) : [];
    const debit = lines.reduce((s: number, l: any) => s + l.debit, 0);
    const credit = lines.reduce((s: number, l: any) => s + l.credit, 0);
    const balanced = Math.abs(debit - credit) < 0.005 && debit > 0;
    return new Response(superjson.stringify({
      description: String(proposal.description ?? input.text),
      voucherDate: /^\d{4}-\d{2}-\d{2}$/.test(String(proposal.voucherDate)) ? String(proposal.voucherDate) : today,
      lines,
      explanation: String(proposal.explanation ?? ""),
      needsReview: Boolean(proposal.needsReview) || !balanced || lines.some((l: any) => !l.accountId),
    }), { headers: { "Content-Type": "application/json" } });
  } catch (error) {
    if (error instanceof FlootAiOutOfCreditsError) {
      return new Response(superjson.stringify({ error: "قابلیت هوش مصنوعی موقتاً در دسترس نیست", code: "OUT_OF_CREDITS" }), { status: 503 });
    }
    const message = error instanceof Error ? error.message : "خطای نامشخص در ساخت سند هوشمند";
    return new Response(superjson.stringify({ error: message }), { status: 400 });
  }
}