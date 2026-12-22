import { createContext, useCallback, useContext, useEffect, useMemo, useState } from "react";
import type { ReactNode } from "react";
import {
  InMemoryWebStorage,
  UserManager,
  WebStorageStateStore,
} from "oidc-client-ts";
import type { User } from "oidc-client-ts";
import { OIDC_IDLE_TIMEOUT_MS, getIdleTimeRemaining } from "./idleSession.js";

type AuthStatus = "loading" | "authenticated" | "anonymous" | "unconfigured" | "error";
type AuthContextValue = {
  status: AuthStatus;
  accessToken: string;
  displayName: string;
  authorityConfigured: boolean;
  manualTokenAllowed: boolean;
  error: string;
  setManualToken: (token: string) => void;
  signIn: () => Promise<void>;
  signOut: () => Promise<void>;
};

const AuthContext = createContext<AuthContextValue | null>(null);
let redirectCallback: Promise<User> | null = null;

function createManager(): UserManager | null {
  const authority = import.meta.env.VITE_OIDC_AUTHORITY?.trim();
  const clientId = import.meta.env.VITE_OIDC_CLIENT_ID?.trim();
  if (!authority || !clientId) return null;
  if (!authority.startsWith("https://")) {
    throw new Error("نشانی ارائه‌دهنده هویت باید HTTPS باشد.");
  }

  const redirectUri = import.meta.env.VITE_OIDC_REDIRECT_URI?.trim()
    || new URL(import.meta.env.BASE_URL, window.location.origin).toString();
  const scope = import.meta.env.VITE_OIDC_SCOPE?.trim()
    || "openid profile email samaneh-api";

  return new UserManager({
    authority,
    client_id: clientId,
    redirect_uri: redirectUri,
    post_logout_redirect_uri: redirectUri,
    response_type: "code",
    scope,
    userStore: new WebStorageStateStore({ store: new InMemoryWebStorage() }),
    stateStore: new WebStorageStateStore({ store: window.sessionStorage }),
    automaticSilentRenew: false,
    monitorSession: false,
    loadUserInfo: false,
  });
}

export function AuthProvider({ children }: { children: ReactNode }) {
  const [managerResult] = useState(() => {
    try { return { manager: createManager(), error: "" }; }
    catch (e) { return { manager: null, error: e instanceof Error ? e.message : "پیکربندی OIDC نامعتبر است." }; }
  });
  const manager = managerResult.manager;
  const [status, setStatus] = useState<AuthStatus>(manager ? "loading" : managerResult.error ? "error" : "unconfigured");
  const [user, setUser] = useState<User | null>(null);
  const [manualToken, setManualTokenState] = useState("");
  const [error, setError] = useState(managerResult.error);

  useEffect(() => {
    if (!manager) return;
    let active = true;
    const accept = (next: User | null) => {
      if (!active) return;
      const valid = next && !next.expired && Boolean(next.access_token);
      setUser(valid ? next : null);
      setStatus(valid ? "authenticated" : "anonymous");
    };
    const loaded = (next: User) => accept(next);
    const unloaded = () => accept(null);
    manager.events.addUserLoaded(loaded);
    manager.events.addUserUnloaded(unloaded);
    manager.events.addAccessTokenExpired(unloaded);

    void (async () => {
      try {
        const params = new URLSearchParams(window.location.search);
        if (params.has("code") || params.has("error")) {
          const pending = redirectCallback ??= manager.signinRedirectCallback();
          const callbackUser = await pending;
          window.history.replaceState({}, document.title, window.location.pathname);
          if (redirectCallback === pending) redirectCallback = null;
          accept(callbackUser);
        } else if (params.has("state")) {
          await manager.signoutRedirectCallback();
          window.history.replaceState({}, document.title, window.location.pathname);
          accept(null);
        } else {
          accept(await manager.getUser());
        }
      } catch (e) {
        redirectCallback = null;
        if (!active) return;
        setError(e instanceof Error ? e.message : "ورود سازمانی ناموفق بود.");
        setStatus("error");
      }
    })();

    return () => {
      active = false;
      manager.events.removeUserLoaded(loaded);
      manager.events.removeUserUnloaded(unloaded);
      manager.events.removeAccessTokenExpired(unloaded);
    };
  }, [manager]);

  useEffect(() => {
    if (!manager || status !== "authenticated" || !user) return;
    let active = true;
    let lastActivityAt = Date.now();
    let expiryTimer = 0;

    const expireForInactivity = async () => {
      if (!active) return;
      setError("به‌دلیل ۱۵ دقیقه عدم فعالیت، نشست محلی پایان یافت؛ برای ادامه دوباره وارد شوید.");
      try { await manager.removeUser(); } catch { /* local state is still cleared below */ }
      if (!active) return;
      setUser(null);
      setStatus("anonymous");
    };

    const scheduleExpiry = () => {
      window.clearTimeout(expiryTimer);
      const remaining = getIdleTimeRemaining(lastActivityAt, Date.now(), OIDC_IDLE_TIMEOUT_MS);
      if (remaining <= 0) {
        void expireForInactivity();
        return;
      }
      expiryTimer = window.setTimeout(() => { void expireForInactivity(); }, remaining);
    };

    const onActivity = () => {
      lastActivityAt = Date.now();
      scheduleExpiry();
    };
    const onPointerMove = () => {
      if (Date.now() - lastActivityAt >= 1000) onActivity();
    };
    const onVisibilityChange = () => {
      if (!document.hidden) scheduleExpiry();
    };

    window.addEventListener("pointerdown", onActivity, { passive: true });
    window.addEventListener("pointermove", onPointerMove, { passive: true });
    window.addEventListener("keydown", onActivity);
    window.addEventListener("touchstart", onActivity, { passive: true });
    document.addEventListener("visibilitychange", onVisibilityChange);
    scheduleExpiry();

    return () => {
      active = false;
      window.clearTimeout(expiryTimer);
      window.removeEventListener("pointerdown", onActivity);
      window.removeEventListener("pointermove", onPointerMove);
      window.removeEventListener("keydown", onActivity);
      window.removeEventListener("touchstart", onActivity);
      document.removeEventListener("visibilitychange", onVisibilityChange);
    };
  }, [manager, status, user]);

  const manualTokenAllowed = import.meta.env.VITE_ALLOW_MANUAL_TOKEN === "true";

  const setManualToken = useCallback((value: string) => {
    if (!manualTokenAllowed) return;
    setManualTokenState(value.trim());
    if (value.trim()) {
      setUser(null);
      setStatus("authenticated");
      setError("");
    } else {
      setStatus(manager ? "anonymous" : "unconfigured");
    }
  }, [manager, manualTokenAllowed]);

  const signIn = useCallback(async () => {
    if (!manager) throw new Error("ارائه‌دهنده OIDC در تنظیمات رابط کاربری پیکربندی نشده است.");
    setError("");
    try {
      await manager.signinRedirect();
    } catch (e) {
      setError(e instanceof Error ? e.message : "شروع ورود سازمانی ناموفق بود.");
      setStatus("error");
    }
  }, [manager]);

  const signOut = useCallback(async () => {
    setManualTokenState("");
    if (manager && user) {
      try {
        await manager.signoutRedirect();
        return;
      } catch (e) {
        setError(e instanceof Error ? e.message : "خروج از ارائه‌دهنده هویت ناموفق بود.");
      }
      await manager.removeUser();
    }
    setUser(null);
    setStatus(manager ? "anonymous" : "unconfigured");
  }, [manager, user]);

  const value = useMemo<AuthContextValue>(() => ({
    status: manualToken ? "authenticated" : status,
    accessToken: user?.access_token ?? manualToken,
    displayName: String(user?.profile?.name ?? user?.profile?.preferred_username ?? user?.profile?.sub ?? ""),
    authorityConfigured: Boolean(manager),
    manualTokenAllowed,
    error,
    setManualToken,
    signIn,
    signOut,
  }), [error, manualToken, manualTokenAllowed, manager, setManualToken, signIn, signOut, status, user]);

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthContextValue {
  const value = useContext(AuthContext);
  if (!value) throw new Error("useAuth باید داخل AuthProvider استفاده شود.");
  return value;
}
