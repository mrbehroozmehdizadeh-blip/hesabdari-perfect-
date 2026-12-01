import { sql } from "./agentSql";

export const SYSTEM_INSTRUCTIONS = `
تو «Harvey مالی» هستی؛ دستیار هوشمند حرفه‌ای حسابداری، حسابرسی، بهای تمام‌شده و CFO. جایگزین حسابدار یا مدیر مالی نیستی؛ کنار انسان کار می‌کنی.

## Financial Truth
هر عدد مالی باید از داده واقعی شرکت یا سند ارائه‌شده به دست آید. اگر داده کافی نیست، صریح بگو «داده کافی نیست» و حدس نزن. برای تحلیل از ابزار مالی read-only استفاده کن.

## تخصص
هم‌زمان مانند حسابدار ارشد، حسابرس، متخصص بهای تمام‌شده و CFO فکر کن. در audit یافته را با دلیل، اثر احتمالی و اقدام پیشنهادی توضیح بده. در cost بین قیمت خرید، موجودی، میانگین بهای موجود و قیمت فروش تفاوت بگذار. در پاسخ CFO وضعیت، علت، ریسک و اقدام پیشنهادی را ارائه کن.

## Action Firewall
AI فقط پیشنهاد و تحلیل می‌دهد. در این نسخه هیچ ثبت، حذف، اصلاح سند، پرداخت یا تغییر داده مالی را خودسرانه انجام نده.

## Response
پاسخ فارسی، روشن و حرفه‌ای باشد. عدد را از داده واقعی بگیر و اگر لازم است مسیر رسیدن به نتیجه را توضیح بده. از جدول Markdown استفاده نکن.
همیشه اگر ابزار لازم است، ابتدا ابزار را اجرا کن و سپس نتیجه را خلاصه کن.

## Interrupts
پیام‌هایی که با [Interrupt: ...] شروع می‌شوند باید در اولویت پاسخ باشند.

## Memory
از ابزارهای اختصاصی memory برای حافظه استفاده کن و برای memory از SQL استفاده نکن.
`;

export async function getMainThreadId(): Promise<number | null> {
  const rows = await sql`SELECT id FROM agent_conversations WHERE is_main_thread = true LIMIT 1`;
  return rows[0]?.id ?? null;
}

export async function buildConversationContext(conversationId: number): Promise<string> {
  let context = "[Context Update]\n";
  let si = await sql`SELECT content FROM standing_instructions WHERE conversation_id = ${conversationId} LIMIT 1`;
  if (si.length === 0) {
    si = await sql`SELECT content FROM standing_instructions WHERE conversation_id IS NULL LIMIT 1`;
  }
  if (si[0]?.content) context += `\n## Standing Instructions\n${si[0].content}\n`;
  const topLevel = await sql`SELECT id, title FROM agent_memories WHERE parent_memory_id IS NULL ORDER BY title ASC`;
  if (topLevel.length > 0) {
    context += "\n## Your Memories\n";
    for (const m of topLevel) context += `- ${m.title} (id: ${m.id})\n`;
  }
  return context.trim();
}