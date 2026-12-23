-- Stage 6: dedicated permissions for currency configuration and FX quote management.
BEGIN;
INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('FX_READ','مشاهده ارزهای شرکت و نرخ‌های تبدیل'),
 ('FX_MANAGE','مدیریت ارزهای مجاز شرکت و ثبت نرخ تبدیل')
ON CONFLICT(permission_code) DO NOTHING;

INSERT INTO role_permissions(role_code,permission_code)
SELECT 'FINANCE_ADMIN',permission_code FROM authorization_permissions
WHERE permission_code IN ('FX_READ','FX_MANAGE')
ON CONFLICT DO NOTHING;

INSERT INTO role_permissions(role_code,permission_code) VALUES
 ('FINANCE_VIEWER','FX_READ'),
 ('FINANCE_ACCOUNTANT','FX_READ'),
 ('FINANCE_ACCOUNTANT','FX_MANAGE')
ON CONFLICT DO NOTHING;
COMMIT;
