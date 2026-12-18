# اتصال ورود سازمانی OIDC برای برنامه وب

## وضعیت و محدوده

رابط وب از جریان Authorization Code با PKCE (S256) استفاده می‌کند. مرورگر یک کارخواه عمومی است و هیچ client secret در بسته وب قرار نمی‌گیرد. پارامترهای state و nonce و code verifier فقط برای تکمیل رفت‌وبرگشت ورود در sessionStorage نگهداری و پس از callback پاک می‌شوند. access token و refresh token در localStorage یا sessionStorage ذخیره نمی‌شوند؛ access token فقط در حافظه برنامه نگهداری می‌شود. در نتیجه بارگذاری مجدد صفحه نشست برنامه را پاک می‌کند و کاربر باید دوباره وارد شود.

پیاده‌سازی، امضای ID token را با کلیدهای JWKS ارائه‌دهنده (RS256 یا ES256) بررسی می‌کند و issuer، audience، azp در حالت چندمخاطبی، nonce، exp و iat را کنترل می‌کند. API نیز مستقل از مرورگر، امضا، issuer، audience، عمر و الگوریتم access token را بررسی می‌کند.

## تنظیمات ارائه‌دهنده هویت

در ارائه‌دهنده هویت یک OIDC client از نوع **Public SPA** بسازید:
- جریان مجاز: Authorization Code.
- PKCE: اجباری با روش S256.
- Implicit Flow و صدور client secret برای SPA: غیرفعال.
- Redirect URI: دقیقاً برابر `VITE_OIDC_REDIRECT_URI` (در Docker محلی: `http://localhost:8081/`).
- CORS: مبدأ وب برنامه باید برای token endpoint مجاز باشد.
- Scope: شامل `openid` و scope اختصاصی API سامانه باشد.
- access token باید JWT قابل اعتبارسنجی برای API باشد، نه توکن opaque.

## پیکربندی

مقادیر زیر در زمان ساخت وب به‌صورت عمومی در فایل‌های JavaScript قرار می‌گیرند؛ هیچ‌گاه secret یا کلید خصوصی در متغیرهای `VITE_*` قرار ندهید:
- `VITE_OIDC_AUTHORITY`: مقدار issuer/authority دقیق و HTTPS که discovery در `/.well-known/openid-configuration` از آن دریافت می‌شود.
- `VITE_OIDC_CLIENT_ID`: شناسه کارخواه عمومی SPA.
- `VITE_OIDC_SCOPE`: `openid` به‌علاوه scope دسترسی API.
- `VITE_OIDC_REDIRECT_URI`: نشانی بازگشت دقیق ثبت‌شده در ارائه‌دهنده. اگر خالی باشد، پایه وب‌سایت استفاده می‌شود.

برای API:
- `ASPNETCORE_ENVIRONMENT=Production`.
- `AUTHENTICATION_AUTHORITY`: همان issuer HTTPS مورد اعتماد.
- `AUTHENTICATION_AUDIENCE`: دقیقاً همان audience که در access token صادر می‌شود.
- `AUTHENTICATION_SIGNING_KEY`: خالی؛ کلید HS256 محلی نباید در Production استفاده شود.
- `CORS_ALLOWED_ORIGIN`: مبدأ HTTPS واقعی وب‌سایت، نه localhost.

API علاوه بر اعتبارسنجی JWT به claimهای `tenant_id` و `sub` نیاز دارد که هر دو باید GUID معتبر باشند. نگاشت این claimها و audience باید در ارائه‌دهنده هویت با سیاست هویت چندشرکتی سامانه هماهنگ شود.

## ساخت و استقرار

برای Docker، متغیرهای `VITE_OIDC_*` در زمان `docker compose build` به image وب منتقل می‌شوند؛ تغییر آن‌ها پس از build اثر ندارد و نیازمند ساخت مجدد image است. متغیرهای `AUTHENTICATION_*` و `ASPNETCORE_ENVIRONMENT` در زمان اجرای API خوانده می‌شوند.

Compose در حالت پیش‌فرض برای توسعه محلی با HS256 تنظیم شده است. این پیش‌فرض، استقرار تولیدی نیست. برای Production باید محیط را صریحاً Production قرار داد، authority و audience واقعی را تنظیم کرد، کلید محلی را خالی گذاشت، مبدأ CORS را به HTTPS تغییر داد و TLS را در reverse proxy یا لایه ورودی مورد اعتماد فعال کرد. پیکربندی Production بدون OIDC معتبر، عمداً هنگام startup متوقف می‌شود.

## محدودیت‌های فعلی

- چرخهٔ ورود و اعتبارسنجی توکن پیاده‌سازی شده؛ provisioning کاربر، دعوت ایمیلی و MFA به تنظیمات/قابلیت‌های خود ارائه‌دهنده هویت وابسته‌اند و در این PR ساخته نشده‌اند.
- refresh token عمداً نگهداری نمی‌شود؛ با پایان عمر access token یا بارگذاری مجدد صفحه، ورود مجدد لازم است.
- نقش و عضویت شرکت از claim توکن به‌تنهایی اعطا نمی‌شود؛ API همچنان مجوز و عضویت هر شرکت را از پایگاه داده بررسی می‌کند.
- تا زمانی که OIDC واقعی با tenant، audience و claimهای صحیح در محیط پذیرش پیکربندی و آزمون انتها‌به‌انتها نشود، سامانه production-ready محسوب نمی‌شود.
