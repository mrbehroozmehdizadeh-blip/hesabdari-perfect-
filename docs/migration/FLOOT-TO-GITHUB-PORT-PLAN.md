# برنامه انتقال قابلیت‌های Floot به سامانه GitHub

## هدف و دامنه
این شاخه، محل کنترل‌شده انتقال قابلیت‌ها، قواعد کسب‌وکار، مدل داده، صفحات، APIها و آزمون‌های پروژه Floot به معماری مقصد سامانه است. مقصد اجرایی پروژه همچنان ASP.NET Core/.NET 10، React/TypeScript و PostgreSQL با معماری Modular Monolith است.

**منبع مرجع Floot:** پروژه «سامانه مالی و جامع هوشمند»  
**شناسه منبع:** `fb4e1b0d-1759-41e9-bd27-a1a2c2772791`  
**نسخه فایل‌های بررسی‌شده:** `1794475815129`  
**مخزن مقصد:** `mrbehroozmehdizadeh-blip/hesabdari-perfect-`  
**شاخه انتقال:** `migration/floot-integration`  
**مرجع شروع مقصد:** commit `d2131f8e715e5453f55072545e52d28eb9cb5e04`

## قواعد قطعی
1. Floot در این مرحله فقط‌خواندنی باقی می‌ماند؛ هیچ فایل، تنظیم، داده، انتشار یا اپلیکیشن موبایل آن تغییر نمی‌کند.
2. کپی TypeScript به‌تنهایی «انتقال عملیاتی» محسوب نمی‌شود. هر قابلیت باید در لایه Domain، API، persistence، UI و tests مقصد ادغام شود.
3. کد مقصد موجود، به‌خصوص هسته حسابداری و گردش اسناد، نباید با کد Floot جایگزین یا تضعیف شود.
4. مهاجرت داده از پایگاه داده Floot جدا از انتقال کد است و تا تهیه backup قابل‌بازیابی، آزمون restore، طراحی mapping و تأیید صریح نهایی انجام نمی‌شود.
5. هیچ رمز، hash رمز، session، token، secret، شناسه حساس یا داده شخصی کاربران به مخزن GitHub منتقل نمی‌شود.
6. قابلیت‌های موجود Floot باید backward-compatible بودن API اپلیکیشن Native آن را در طراحی مهاجرت لحاظ کنند؛ اما انتشار Native یا Production در این کار انجام نمی‌شود.
7. وضعیت هر قابلیت فقط با شواهد به‌روزرسانی می‌شود: INVENTORIED، PORTING، IMPLEMENTED، TESTED، ACCEPTED، PRODUCTION-READY. وجود فایل Floot به معنی تکمیل یا پذیرش نیست.
8. تمام مبالغ و مقادیر مالی در مقصد باید با decimal/Numeric دقیق پیاده شوند؛ از JavaScript Number یا double برای محاسبات مالی نهایی استفاده نشود.

## موجودی اولیه منبع
فهرست زنده Floot شامل 421 فایل متنی و 1,091,639 کاراکتر است: 114 فایل CSS، 186 فایل TSX، 108 فایل TS، 10 فایل Markdown و 3 فایل JSON. از این مجموعه فعلاً 121 فایل (627,307 بایت) در snapshot شاخه ثبت شده و 300 فایل برای استخراج باقی است. جزئیات در [وضعیت اجرایی انتقال](../../migration/floot-reference/TRANSFER-STATUS.md) آمده است.

### صفحات Floot
`_index`, `academy`, `accounts`, `banks`, `budget`, `control-tower`, `controls`, `cost`, `demo-scenario`, `fixed-assets`, `harvey`, `import-export`, `inventory`, `journal`, `login`, `modules`, `parties`, `payroll`, `period-close`, `production`, `reconciliation`, `reports`, `tax`, `trial-balance`, `vouchers`.

### جدول‌های Floot (46)
`accounts`, `agent_conversations`, `agent_memories`, `agent_message_queue`, `agent_messages`, `bank_accounts`, `bank_reconciliation_items`, `bank_reconciliations`, `bank_statement_lines`, `bank_transactions`, `budget_lines`, `budgets`, `cash_forecasts`, `companies`, `conversation_memory_reads`, `cost_allocation_rules`, `cost_allocations`, `cost_centers`, `cost_elements`, `cost_transactions`, `fx_rates`, `import_payments`, `import_shipment_lines`, `import_shipments`, `inventory_document_lines`, `inventory_documents`, `inventory_items`, `inventory_stock`, `inventory_warehouses`, `login_attempts`, `parties`, `production_costs`, `production_wip`, `sessions`, `standing_instructions`, `tax_payments`, `tax_periods`, `tax_rates`, `tax_transactions`, `treasury_cash_accounts`, `treasury_cash_transactions`, `treasury_checks`, `user_passwords`, `users`, `voucher_lines`, `vouchers`.

## وضعیت مقصد
- هسته حسابداری جدید در GitHub شامل کدینگ حساب‌ها، دفترکل، دوره مالی، چرخه سند، افتتاحیه/بستن سال و حاکمیت عضویت‌ها است.
- UI حساب‌ها و دفتر روزنامه در مقصد وجود دارد.
- ماژول‌های عملیاتی Floot هنوز به‌عنوان پورت کامل و عملیاتی در مقصد تأیید نشده‌اند.
- 23 migration موجود مقصد، schema جدید مقصد هستند و معادل انتقال schema چهل‌وشش‌جدولی Floot نیستند.
- تاکنون انتقال تأییدشده‌ای از رکوردهای عملیاتی Floot به دیتابیس مقصد انجام نشده است.

## ترتیب انتقال
### بسته A — خط مبنا، مدل مشترک و قابلیت‌های پایه
tenant/company scope، دسترسی‌ها، طرف حساب‌ها، دریافتنی/پرداختنی، بانک، صورت‌حساب، مغایرت، خزانه، صندوق، چک، پیش‌بینی جریان نقد، قراردادهای API، خطاها، audit و idempotency.

### بسته B — عملیات و زنجیره تأمین
کالا، انبار، موجودی، اسناد ورود/خروج/انتقال، ارزش‌گذاری، خرید/فروش، واردات/صادرات، ارز، نرخ تسعیر و بهای تمام‌شده واردات.

### بسته C — عملیات سازمانی
بودجه، کنترل انحراف، مراکز و عناصر هزینه، تخصیص، برنامه و سفارش تولید، WIP، بهای تمام‌شده، دارایی ثابت، استهلاک، حقوق و دستمزد و مالیات.

### بسته D — مدیریت، گزارش و هوش مصنوعی
گزارش‌ساز، کنترل مالی، مرکز کنترل، تطبیق، Harvey/Agent، حافظه، ابزارها، پیوست، Action Firewall، آکادمی، آموزش و اتاق فرمان مدیرعامل/مدیر مالی.

### بسته E — آزمون جامع و پذیرش
سناریوی انتهابه‌انتها: شرکت بازرگانی/تولیدی تجهیزات پزشکی، واردات، خرید، انبارها، تولید، فروش، 30 کارمند، حقوق، مالیات، چندارزی، بهای تمام‌شده، خزانه، تلفیق و حسابرسی. تمام رویدادها باید تا سند، دفترکل، تراز و گزارش قابل ردیابی باشند.

## معیار پذیرش هر ماژول
- نیازمندی و رفتار Floot خوانده و ثبت شده باشد.
- مدل داده مقصد و migration قابل rollback باشد.
- Domain rules و API با مجوز و tenant isolation پیاده شده باشد.
- UI به API واقعی مقصد متصل باشد.
- آزمون واحد، integration و سناریوی منفی/امنیتی وجود داشته باشد.
- جمع‌های مالی و تعداد رکوردها در سناریوی آزمون reconcile شوند.
- مستندات و ماتریس ردیابی به‌روزرسانی شود.
- فقط پس از شواهد، وضعیت به TESTED یا ACCEPTED ارتقا یابد.

## گام‌های بعدی
1. تکمیل snapshot تمام 421 فایل منبع Floot.
2. تطبیق صفحه/endpoint/helper/schema/test با قابلیت‌های موجود در GitHub.
3. طراحی مدل داده مقصد و mapping؛ عدم انتقال credential/session/password hashes.
4. پیاده‌سازی قابلیت‌ها به‌صورت vertical slice و اجرای CI.
5. تکمیل انتقال و پذیرش قابلیت‌ها؛ سپس تطبیق جامع با MASTER PROMPT نهایی (4.8/4.9 و تصمیمات تکمیلی بازیابی‌شده).

## تصمیم‌های خارج از محدوده
- تغییر یا حذف پروژه Floot
- انتقال داده واقعی یا اطلاعات ورود
- انتشار Production یا Native mobile
- ایجاد سرویس پولی یا زیرساخت هزینه‌زا
- ادعای Production-ready بدون آزمون و شواهد
