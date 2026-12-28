-- Rollback-only verification of report sensitivity permission separation.
BEGIN;
DO $$
DECLARE
 confidential_admin boolean;
 restricted_admin boolean;
 confidential_accountant boolean;
 restricted_accountant boolean;
 confidential_viewer boolean;
 restricted_viewer boolean;
BEGIN
 SELECT EXISTS(SELECT 1 FROM role_permissions WHERE role_code='FINANCE_ADMIN' AND permission_code='REPORT_CONFIDENTIAL_READ'),
        EXISTS(SELECT 1 FROM role_permissions WHERE role_code='FINANCE_ADMIN' AND permission_code='REPORT_RESTRICTED_READ'),
        EXISTS(SELECT 1 FROM role_permissions WHERE role_code='FINANCE_ACCOUNTANT' AND permission_code='REPORT_CONFIDENTIAL_READ'),
        EXISTS(SELECT 1 FROM role_permissions WHERE role_code='FINANCE_ACCOUNTANT' AND permission_code='REPORT_RESTRICTED_READ'),
        EXISTS(SELECT 1 FROM role_permissions WHERE role_code='FINANCE_VIEWER' AND permission_code='REPORT_CONFIDENTIAL_READ'),
        EXISTS(SELECT 1 FROM role_permissions WHERE role_code='FINANCE_VIEWER' AND permission_code='REPORT_RESTRICTED_READ')
 INTO confidential_admin,restricted_admin,confidential_accountant,restricted_accountant,confidential_viewer,restricted_viewer;
 IF NOT confidential_admin OR NOT restricted_admin THEN
  RAISE EXCEPTION 'Finance administrator must have both report sensitivity permissions';
 END IF;
 IF NOT confidential_accountant OR restricted_accountant THEN
  RAISE EXCEPTION 'Finance accountant sensitivity permissions are not least-privilege';
 END IF;
 IF confidential_viewer OR restricted_viewer THEN
  RAISE EXCEPTION 'Finance viewer must not have confidential or restricted report access';
 END IF;
END $$;
ROLLBACK;
