-- Stage 8: enforce sensitivity-based access for governed report definitions and results.
BEGIN;

INSERT INTO authorization_permissions(permission_code,description) VALUES
 ('REPORT_CONFIDENTIAL_READ','مشاهده و اجرای گزارش‌های دارای سطح محرمانه'),
 ('REPORT_RESTRICTED_READ','مشاهده و اجرای گزارش‌های دارای سطح خیلی محرمانه')
ON CONFLICT(permission_code) DO NOTHING;

-- Finance administrators may access every classification. Accountants may access
-- confidential reports; viewer roles remain limited to PUBLIC and INTERNAL.
INSERT INTO role_permissions(role_code,permission_code)
SELECT 'FINANCE_ADMIN',permission_code
  FROM authorization_permissions
 WHERE permission_code IN('REPORT_CONFIDENTIAL_READ','REPORT_RESTRICTED_READ')
ON CONFLICT DO NOTHING;

INSERT INTO role_permissions(role_code,permission_code)
VALUES('FINANCE_ACCOUNTANT','REPORT_CONFIDENTIAL_READ')
ON CONFLICT DO NOTHING;

COMMIT;
