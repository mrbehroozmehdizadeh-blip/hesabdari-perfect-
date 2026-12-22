import { useAuth } from "./auth/AuthContext";
import { useCallback, useEffect, useState } from "react";
import type { FormEvent } from "react";

type Membership = { userId: string; roleCode: string; roleName: string; isActive: boolean; createdAt: string };
type Role = { code: string; name: string; description: string };
type Invitation = { id: string; email: string; roleCode: string; status: "PENDING" | "ACCEPTED" | "REVOKED" | "EXPIRED"; expiresAt: string };
type ChangeRequest = {
  id: string; targetUserId: string; requestedRoleCode: string; requestedBy: string;
  status: "PENDING" | "APPROVED" | "REJECTED"; reviewedBy: string | null;
  reviewedAt: string | null; reason: string; reviewReason: string | null; createdAt: string;
};

const statusLabel: Record<ChangeRequest["status"], string> = {
  PENDING: "در انتظار بررسی", APPROVED: "تأییدشده", REJECTED: "ردشده"
};
const shortId = (id: string) => id ? `${id.slice(0, 8)}…${id.slice(-4)}` : "—";

export default function MembershipWorkspace() {
  const [companyId, setCompanyId] = useState("");
  const { accessToken: token } = useAuth();
  const [memberships, setMemberships] = useState<Membership[]>([]);
  const [roles, setRoles] = useState<Role[]>([]);
  const [requests, setRequests] = useState<ChangeRequest[]>([]);
  const [targetUserId, setTargetUserId] = useState("");
  const [roleCode, setRoleCode] = useState("");
  const [reason, setReason] = useState("");
  const [rejectReasons, setRejectReasons] = useState<Record<string, string>>({});
  const [loading, setLoading] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const [invitations, setInvitations] = useState<Invitation[]>([]);
  const [inviteEmail, setInviteEmail] = useState("");
  const [inviteRole, setInviteRole] = useState("");
  const [invitationToken, setInvitationToken] = useState("");
  const [acceptToken, setAcceptToken] = useState("");

  const configured = Boolean(companyId.trim() && token.trim());
  const request = useCallback(async (path: string, init: RequestInit = {}) => {
    const headers = new Headers(init.headers);
    headers.set("Accept", "application/json");
    headers.set("Authorization", `Bearer ${token.trim()}`);
    if (init.body) headers.set("Content-Type", "application/json");
    const response = await fetch(path, { ...init, headers });
    if (!response.ok) {
      let message = `خطای سرویس (HTTP ${response.status})`;
      try {
        const body = await response.json();
        message = body?.error ?? body?.title ??
          body?.errors?.targetUserId?.[0] ?? body?.errors?.requestedRoleCode?.[0] ??
          body?.errors?.reason?.[0] ?? message;
      } catch { /* retain HTTP status */ }
      throw new Error(message);
    }
    if (response.status === 204) return null;
    return response.json();
  }, [token]);

  const base = `/api/companies/${encodeURIComponent(companyId.trim())}`;
  const load = useCallback(async () => {
    if (!configured) return;
    setLoading(true); setError(""); setNotice("");
    try {
      const [memberRows, roleRows, requestRows, invitationRows] = await Promise.all([
        request(`${base}/memberships/`),
        request(`${base}/memberships/roles`),
        request(`${base}/membership-changes/`),
        request(`${base}/memberships/invitations`)
      ]);
      setMemberships(Array.isArray(memberRows) ? memberRows as Membership[] : []);
      setRoles(Array.isArray(roleRows) ? roleRows as Role[] : []);
      setRequests(Array.isArray(requestRows) ? requestRows as ChangeRequest[] : []);
      setInvitations(Array.isArray(invitationRows) ? invitationRows as Invitation[] : []);
      setNotice("فهرست عضویت‌ها، نقش‌ها و گردش درخواست‌ها از پایگاه داده دریافت شد.");
    } catch (e) {
      setError(e instanceof Error ? e.message : "دریافت اطلاعات مدیریت دسترسی ناموفق بود.");
      setMemberships([]); setRoles([]); setRequests([]); setInvitations([]);
    } finally { setLoading(false); }
  }, [base, configured, request]);

  useEffect(() => {
    setMemberships([]); setRoles([]); setRequests([]); setInvitations([]);
    setInvitationToken(""); setAcceptToken("");
    setError(""); setNotice("");
  }, [companyId, token]);

  async function submitChange(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setSaving(true); setError(""); setNotice("");
    try {
      await request(`${base}/membership-changes/`, {
        method: "POST",
        body: JSON.stringify({ targetUserId: targetUserId.trim(), requestedRoleCode: roleCode, reason: reason.trim() })
      });
      setTargetUserId(""); setReason("");
      setNotice("درخواست تغییر نقش ثبت شد و برای تصمیم مستقل در صف بررسی قرار گرفت.");
      await load();
    } catch (e) {
      setError(e instanceof Error ? e.message : "ثبت درخواست ناموفق بود.");
    } finally { setSaving(false); }
  }

  async function review(item: ChangeRequest, approve: boolean) {
    const reviewReason = rejectReasons[item.id]?.trim() ?? "";
    if (!approve && !reviewReason) {
      setError("برای رد درخواست، درج علت رد الزامی است.");
      return;
    }
    setSaving(true); setError(""); setNotice("");
    try {
      await request(`${base}/membership-changes/${item.id}/${approve ? "approve" : "reject"}`, {
        method: "POST", ...(approve ? {} : { body: JSON.stringify({ reason: reviewReason }) })
      });
      setNotice(approve ? "درخواست تأیید شد و نقش عضویت به‌روزرسانی شد." : "درخواست با ثبت علت رد شد.");
      setRejectReasons(current => { const next = { ...current }; delete next[item.id]; return next; });
      await load();
    } catch (e) {
      setError(e instanceof Error ? e.message : "بررسی درخواست ناموفق بود.");
    } finally { setSaving(false); }
  }

  async function createInvitation(event: FormEvent<HTMLFormElement>) {
    event.preventDefault(); setSaving(true); setError(""); setNotice(""); setInvitationToken("");
    try {
      const result = await request(`${base}/memberships/invitations`, {
        method: "POST", body: JSON.stringify({ email: inviteEmail.trim(), roleCode: inviteRole })
      });
      setInvitationToken(String(result?.token ?? ""));
      setInviteEmail(""); setInviteRole("");
      setNotice("دعوت‌نامه ایجاد شد؛ توکن فقط همین یک‌بار نمایش داده می‌شود. آن را از کانال امن ارسال کنید.");
      await load();
    } catch (e) { setError(e instanceof Error ? e.message : "ایجاد دعوت‌نامه ناموفق بود."); }
    finally { setSaving(false); }
  }

  async function revokeInvitation(item: Invitation) {
    setSaving(true); setError(""); setNotice("");
    try {
      await request(`${base}/memberships/invitations/${item.id}/revoke`, { method: "POST" });
      setNotice("دعوت‌نامه لغو شد."); await load();
    } catch (e) { setError(e instanceof Error ? e.message : "لغو دعوت‌نامه ناموفق بود."); }
    finally { setSaving(false); }
  }

  async function acceptInvitation() {
    setSaving(true); setError(""); setNotice("");
    try {
      await request(`/api/membership-invitations/accept`, {
        method: "POST", body: JSON.stringify({ token: acceptToken.trim() })
      });
      setAcceptToken(""); setNotice("دعوت‌نامه پذیرفته شد و عضویت شرکت ایجاد گردید. برای مشاهده دسترسی‌ها شرکت را انتخاب کنید.");
    } catch (e) { setError(e instanceof Error ? e.message : "پذیرش دعوت‌نامه ناموفق بود."); }
    finally { setSaving(false); }
  }

  const pending = requests.filter(item => item.status === "PENDING");
  return <section className="panel membership-workspace">
    <div className="panel-head">
      <div><h3>مدیریت عضویت و دسترسی شرکت</h3><p>فهرست اعضا، نقش‌های مجاز و گردش مستقل درخواست تغییر نقش</p></div>
      <span className="tag">کنترل دسترسی سمت سرور</span>
    </div>

    <div className="account-connection">
      <label>شناسه شرکت (Company ID)
        <input value={companyId} onChange={e => setCompanyId(e.target.value)} placeholder="شناسه GUID شرکت" dir="ltr" />
      </label>
      <button className="primary-action" type="button" disabled={!configured || loading} onClick={() => void load()}>
        {loading ? "در حال دریافت…" : "دریافت اطلاعات"}
      </button>
    </div>

    {error && <div className="workspace-alert error" role="alert">{error}</div>}
    {notice && <div className="workspace-alert success" role="status">{notice}</div>}
    {!configured && <p className="workspace-hint">برای مشاهده اطلاعات، شناسه شرکت و توکن معتبر را وارد کنید. توکن فقط در حافظه همین صفحه نگهداری می‌شود.</p>}

    <div className="membership-stats">
      <div><strong>{memberships.length.toLocaleString("fa-IR")}</strong><span>عضویت ثبت‌شده</span></div>
      <div><strong>{memberships.filter(x => x.isActive).length.toLocaleString("fa-IR")}</strong><span>عضویت فعال</span></div>
      <div><strong>{pending.length.toLocaleString("fa-IR")}</strong><span>درخواست در انتظار</span></div>
    </div>

    <div className="membership-section">
      <div className="panel-head"><div><h3>دعوت کاربر جدید به شرکت</h3><p>دعوت هفت‌روزه با ایمیل تأییدشده؛ نقش مدیر کل از این مسیر قابل واگذاری نیست.</p></div></div>
      <form className="membership-form" onSubmit={createInvitation}>
        <label>ایمیل کاربر
          <input type="email" required maxLength={320} value={inviteEmail} onChange={e => setInviteEmail(e.target.value)} placeholder="user@example.com" dir="ltr" />
        </label>
        <label>نقش عضویت
          <select required value={inviteRole} onChange={e => setInviteRole(e.target.value)}>
            <option value="">انتخاب نقش</option>
            {roles.map(role => <option key={role.code} value={role.code}>{role.name} ({role.code})</option>)}
          </select>
        </label>
        <button className="primary-action" type="submit" disabled={!configured || saving || !inviteRole}>ایجاد دعوت‌نامه</button>
      </form>
      {invitationToken && <div className="workspace-alert success">
        توکن یک‌بارمصرف؛ فقط به ایمیل تأییدشده گیرنده ارسال شود و در گزارش یا فضای ذخیره‌سازی عمومی قرار نگیرد.
        <p className="code" dir="ltr">{invitationToken}</p>
      </div>}
      <div className="table-wrap">
        <table><thead><tr><th>ایمیل</th><th>نقش</th><th>وضعیت</th><th>انقضا</th><th>عملیات</th></tr></thead>
          <tbody>{invitations.map(item => <tr key={item.id}>
            <td dir="ltr">{item.email}</td><td>{item.roleCode}</td><td>{item.status}</td>
            <td>{new Date(item.expiresAt).toLocaleDateString("fa-IR")}</td>
            <td>{item.status === "PENDING" && <button type="button" className="secondary-action" disabled={saving} onClick={() => void revokeInvitation(item)}>لغو</button>}</td>
          </tr>)}
          {!invitations.length && <tr><td colSpan={5} className="empty-row">دعوت‌نامه‌ای برای نمایش وجود ندارد.</td></tr>}</tbody>
        </table>
      </div>
    </div>

    <div className="membership-section">
      <div className="panel-head"><div><h3>پذیرش دعوت‌نامه</h3><p>پس از ورود با حساب دارای ایمیل تأییدشده، توکن دریافتی را وارد کنید.</p></div></div>
      <div className="membership-form">
        <label className="wide-field">توکن دعوت‌نامه
          <input value={acceptToken} onChange={e => setAcceptToken(e.target.value)} maxLength={64} placeholder="توکن ۶۴ نویسه‌ای" dir="ltr" />
        </label>
        <button type="button" className="primary-action" disabled={!token || saving || acceptToken.trim().length !== 64} onClick={() => void acceptInvitation()}>پذیرش دعوت‌نامه</button>
      </div>
    </div>

    <div className="membership-section">
      <div className="panel-head"><div><h3>اعضای شرکت</h3><p>شناسه هویتی و نقش مؤثر؛ بدون افشای اطلاعات شخصی غیرضروری</p></div></div>
      <div className="table-wrap">
        <table><thead><tr><th>شناسه کاربر</th><th>نقش</th><th>وضعیت</th><th>تاریخ عضویت</th></tr></thead>
          <tbody>{memberships.map(item => <tr key={item.userId}>
            <td className="code" title={item.userId}>{shortId(item.userId)}</td>
            <td>{item.roleName} <small className="muted-code">{item.roleCode}</small></td>
            <td><span className={item.isActive ? "membership-status active" : "membership-status inactive"}>{item.isActive ? "فعال" : "غیرفعال"}</span></td>
            <td>{new Date(item.createdAt).toLocaleDateString("fa-IR")}</td>
          </tr>)}
          {!memberships.length && <tr><td colSpan={4} className="empty-row">پس از دریافت اطلاعات، اعضای شرکت در این قسمت نمایش داده می‌شوند.</td></tr>}</tbody>
        </table>
      </div>
    </div>

    <div className="membership-section">
      <div className="panel-head"><div><h3>ثبت درخواست تغییر نقش</h3><p>فقط برای عضو فعال همین شرکت؛ تأیید نهایی توسط کاربر مستقل انجام می‌شود.</p></div></div>
      <form className="membership-form" onSubmit={submitChange}>
        <label>شناسه کاربر هدف
          <input required value={targetUserId} onChange={e => setTargetUserId(e.target.value)} placeholder="GUID کاربر عضو شرکت" dir="ltr" />
        </label>
        <label>نقش درخواستی
          <select required value={roleCode} onChange={e => setRoleCode(e.target.value)}>
            <option value="">انتخاب نقش</option>
            {roles.map(role => <option key={role.code} value={role.code}>{role.name} ({role.code})</option>)}
          </select>
        </label>
        <label className="wide-field">علت و مستند درخواست
          <textarea required maxLength={1000} rows={2} value={reason} onChange={e => setReason(e.target.value)} placeholder="شرح ضرورت تغییر دسترسی، مسئولیت شغلی یا مجوز موردنیاز" />
        </label>
        <button className="primary-action" type="submit" disabled={!configured || saving || !roleCode}>ثبت درخواست برای بررسی</button>
      </form>
    </div>

    <div className="membership-section">
      <div className="panel-head"><div><h3>کارتابل درخواست‌های تغییر نقش</h3><p>ایجادکننده و کاربر هدف مجاز به بررسی درخواست خود نیستند.</p></div></div>
      <div className="membership-requests">
        {requests.map(item => <article className="membership-request" key={item.id}>
          <div className="membership-request-head">
            <strong>{roles.find(role => role.code === item.requestedRoleCode)?.name ?? item.requestedRoleCode}</strong>
            <span className={`membership-status ${item.status.toLowerCase()}`}>{statusLabel[item.status]}</span>
          </div>
          <div className="request-meta">کاربر هدف: <bdi dir="ltr">{shortId(item.targetUserId)}</bdi> · درخواست‌دهنده: <bdi dir="ltr">{shortId(item.requestedBy)}</bdi></div>
          <p>{item.reason}</p>
          {item.reviewReason && <small className="request-review-reason">علت تصمیم: {item.reviewReason}</small>}
          {item.status === "PENDING" && <div className="request-actions">
            <button type="button" className="primary-action" disabled={saving} onClick={() => void review(item, true)}>تأیید مستقل</button>
            <input aria-label="علت رد درخواست" value={rejectReasons[item.id] ?? ""} onChange={e => setRejectReasons(current => ({ ...current, [item.id]: e.target.value }))} placeholder="علت رد (الزامی)" maxLength={1000} />
            <button type="button" className="secondary-action" disabled={saving} onClick={() => void review(item, false)}>رد درخواست</button>
          </div>}
        </article>)}
        {!requests.length && <p className="empty-row">درخواستی برای نمایش وجود ندارد.</p>}
      </div>
    </div>
  </section>;
}
