import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from "react";
import type { ReactNode } from "react";

type OidcMetadata = {
  issuer: string;
  authorization_endpoint: string;
  token_endpoint: string;
  jwks_uri: string;
  end_session_endpoint?: string;
};
type AuthContextValue = {
  accessToken: string;
  isAuthenticated: boolean;
  isLoading: boolean;
  error: string;
  configurationReady: boolean;
  login: () => Promise<void>;
  logout: () => void;
};
const AuthContext = createContext<AuthContextValue | null>(null);
const PREFIX = "samaneh.oidc.";
const authority = (import.meta.env.VITE_OIDC_AUTHORITY as string | undefined)?.replace(/\/+$/, "") ?? "";
const clientId = (import.meta.env.VITE_OIDC_CLIENT_ID as string | undefined)?.trim() ?? "";
const configuredScope = (import.meta.env.VITE_OIDC_SCOPE as string | undefined)?.trim() ?? "";
const configuredRedirect = (import.meta.env.VITE_OIDC_REDIRECT_URI as string | undefined)?.trim() ?? "";

function base64Url(bytes: Uint8Array): string {
  let binary = "";
  for (const byte of bytes) binary += String.fromCharCode(byte);
  return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/g, "");
}
function randomToken(size = 32): string {
  const bytes = crypto.getRandomValues(new Uint8Array(size));
  return base64Url(bytes);
}
function decodeBase64Url(value: string): Uint8Array {
  const normalized = value.replace(/-/g, "+").replace(/_/g, "/");
  const binary = atob(normalized + "=".repeat((4 - normalized.length % 4) % 4));
  return Uint8Array.from(binary, char => char.charCodeAt(0));
}
function decodeJwtPart(value: string): Record<string, unknown> {
  return JSON.parse(new TextDecoder().decode(decodeBase64Url(value))) as Record<string, unknown>;
}
function redirectUri(): string {
  return configuredRedirect || new URL(import.meta.env.BASE_URL || "/", window.location.origin).toString();
}
function isSecureEndpoint(value: string): boolean {
  try {
    const url = new URL(value);
    return url.protocol === "https:" || (url.protocol === "http:" && ["localhost", "127.0.0.1"].includes(url.hostname));
  } catch { return false; }
}
async function discover(): Promise<OidcMetadata> {
  if (!authority || !clientId || !configuredScope) {
    throw new Error("تنظیمات ورود سازمانی ناقص است؛ نشانی OIDC، شناسه کارخواه و دامنه دسترسی API باید در تنظیمات ساخت وب تعریف شوند.");
  }
  if (!isSecureEndpoint(authority)) throw new Error("نشانی ارائه‌دهنده هویت باید HTTPS باشد.");
  if (!configuredScope.split(/\\s+/).includes("openid")) throw new Error("دامنه دسترسی OIDC باید شامل openid باشد.");
  if (!isSecureEndpoint(redirectUri())) throw new Error("نشانی بازگشت ورود باید HTTPS باشد؛ فقط localhost در توسعه مجاز است.");
  const response = await fetch(authority + "/.well-known/openid-configuration", { headers: { Accept: "application/json" } });
  if (!response.ok) throw new Error("دریافت پیکربندی OIDC ناموفق بود.");
  const metadata = await response.json() as OidcMetadata;
  const normalizeIssuer = (value: string) => value.replace(/\/+$/, "");
  if (!metadata.issuer || normalizeIssuer(metadata.issuer) !== authority ||
      !isSecureEndpoint(metadata.authorization_endpoint) || !isSecureEndpoint(metadata.token_endpoint) ||
      !isSecureEndpoint(metadata.jwks_uri)) {
    throw new Error("پیکربندی کشف OIDC یا نشانی‌های امن آن معتبر نیست.");
  }
  return metadata;
}
async function verifyIdToken(idToken: string, metadata: OidcMetadata, nonce: string): Promise<void> {
  const parts = idToken.split(".");
  if (parts.length !== 3) throw new Error("شناسه هویتی صادرشده معتبر نیست.");
  const header = decodeJwtPart(parts[0]);
  const claims = decodeJwtPart(parts[1]);
  const alg = header.alg;
  const kid = header.kid;
  if (typeof kid !== "string" || (alg !== "RS256" && alg !== "ES256")) {
    throw new Error("الگوریتم امضای شناسه هویتی پشتیبانی یا معتبر نیست.");
  }
  const jwksResponse = await fetch(metadata.jwks_uri, { headers: { Accept: "application/json" } });
  if (!jwksResponse.ok) throw new Error("دریافت کلیدهای عمومی ارائه‌دهنده هویت ناموفق بود.");
  const jwks = await jwksResponse.json() as { keys?: JsonWebKey[] };
  const jwk = (jwks.keys ?? []).find(key => (key as JsonWebKey & { kid?: string }).kid === kid);
  if (!jwk) throw new Error("کلید امضای شناسه هویتی در فهرست کلیدهای ارائه‌دهنده یافت نشد.");
  const importAlgorithm: AlgorithmIdentifier | RsaHashedImportParams | EcKeyImportParams =
    alg === "RS256"
      ? { name: "RSASSA-PKCS1-v1_5", hash: "SHA-256" }
      : { name: "ECDSA", namedCurve: "P-256" };
  const key = await crypto.subtle.importKey("jwk", jwk, importAlgorithm, false, ["verify"]);
  const signatureAlgorithm: AlgorithmIdentifier | EcdsaParams =
    alg === "RS256" ? { name: "RSASSA-PKCS1-v1_5" } : { name: "ECDSA", hash: "SHA-256" };
  const valid = await crypto.subtle.verify(
    signatureAlgorithm,
    key,
    decodeBase64Url(parts[2]),
    new TextEncoder().encode(parts[0] + "." + parts[1])
  );
  const aud = claims.aud;
  const audiences = Array.isArray(aud) ? aud : [aud];
  const exp = Number(claims.exp);
  const iat = Number(claims.iat);
  const now = Math.floor(Date.now() / 1000);
  if (!valid || String(claims.iss ?? "").replace(/\/+$/, "") !== authority ||
      !audiences.includes(clientId) || typeof claims.sub !== "string" || !claims.sub ||
      (audiences.length > 1 && claims.azp !== clientId) ||
      claims.nonce !== nonce || !Number.isFinite(exp) || exp <= now ||
      !Number.isFinite(iat) || iat > now + 60) {
    throw new Error("اعتبارسنجی امضا یا ادعاهای شناسه هویتی ناموفق بود.");
  }
}

export function AuthProvider({ children }: { children: ReactNode }) {
  const [accessToken, setAccessToken] = useState("");
  const [isLoading, setIsLoading] = useState(false);
  const [error, setError] = useState("");
  const callbackStarted = useRef(false);
  const timer = useRef<number | null>(null);
  const configurationReady = Boolean(authority && clientId && configuredScope);

  const clearSession = useCallback(() => {
    setAccessToken("");
    if (timer.current !== null) window.clearTimeout(timer.current);
    timer.current = null;
  }, []);

  const logout = useCallback(() => {
    clearSession();
    setError("");
  }, [clearSession]);

  const login = useCallback(async () => {
    setError("");
    try {
      const metadata = await discover();
      const state = randomToken();
      const nonce = randomToken();
      const verifier = randomToken(48);
      const challenge = base64Url(new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(verifier))));
      sessionStorage.setItem(PREFIX + "state", state);
      sessionStorage.setItem(PREFIX + "nonce", nonce);
      sessionStorage.setItem(PREFIX + "verifier", verifier);
      sessionStorage.setItem(PREFIX + "issuer", metadata.issuer);
      const url = new URL(metadata.authorization_endpoint);
      url.search = new URLSearchParams({
        response_type: "code",
        client_id: clientId,
        redirect_uri: redirectUri(),
        scope: configuredScope,
        state,
        nonce,
        code_challenge: challenge,
        code_challenge_method: "S256"
      }).toString();
      window.location.assign(url.toString());
    } catch (e) {
      setError(e instanceof Error ? e.message : "آغاز ورود سازمانی ناموفق بود.");
    }
  }, []);

  useEffect(() => {
    if (callbackStarted.current) return;
    const params = new URLSearchParams(window.location.search);
    const code = params.get("code");
    const returnedState = params.get("state");
    const providerError = params.get("error");
    if (!code && !providerError) return;
    callbackStarted.current = true;
    setIsLoading(true);
    void (async () => {
      try {
        if (providerError) throw new Error(params.get("error_description") || "ارائه‌دهنده هویت ورود را نپذیرفت.");
        const expectedState = sessionStorage.getItem(PREFIX + "state");
        const nonce = sessionStorage.getItem(PREFIX + "nonce");
        const verifier = sessionStorage.getItem(PREFIX + "verifier");
        if (!expectedState || !returnedState || returnedState !== expectedState || !nonce || !verifier) {
          throw new Error("وضعیت امنیتی ورود معتبر نیست یا نشست ورود منقضی شده است.");
        }
        const metadata = await discover();
        const response = await fetch(metadata.token_endpoint, {
          method: "POST",
          headers: { "Content-Type": "application/x-www-form-urlencoded", Accept: "application/json" },
          body: new URLSearchParams({
            grant_type: "authorization_code",
            client_id: clientId,
            code: code!,
            redirect_uri: redirectUri(),
            code_verifier: verifier
          })
        });
        if (!response.ok) throw new Error("تبادل کد ورود با ارائه‌دهنده هویت ناموفق بود؛ تنظیم CORS و URI بازگشت را بررسی کنید.");
        const tokens = await response.json() as { access_token?: string; id_token?: string; token_type?: string; expires_in?: number };
        if (tokens.token_type?.toLowerCase() !== "bearer" || !tokens.access_token || !tokens.id_token || !Number.isFinite(Number(tokens.expires_in)) || Number(tokens.expires_in) <= 0) {
          throw new Error("پاسخ ارائه‌دهنده هویت فاقد توکن‌های لازم OIDC است.");
        }
        await verifyIdToken(tokens.id_token, metadata, nonce);
        setAccessToken(tokens.access_token);
        const expiresIn = Number(tokens.expires_in);
        if (Number.isFinite(expiresIn) && expiresIn > 0) {
          timer.current = window.setTimeout(clearSession, Math.max(1, expiresIn - 15) * 1000);
        }
        setError("");
      } catch (e) {
        clearSession();
        setError(e instanceof Error ? e.message : "تکمیل ورود سازمانی ناموفق بود.");
      } finally {
        sessionStorage.removeItem(PREFIX + "state");
        sessionStorage.removeItem(PREFIX + "nonce");
        sessionStorage.removeItem(PREFIX + "verifier");
        sessionStorage.removeItem(PREFIX + "issuer");
        window.history.replaceState({}, document.title, window.location.pathname + window.location.hash);
        setIsLoading(false);
      }
    })();
  }, [clearSession]);

  useEffect(() => () => {
    if (timer.current !== null) window.clearTimeout(timer.current);
  }, []);

  const value = useMemo<AuthContextValue>(() => ({
    accessToken,
    isAuthenticated: Boolean(accessToken),
    isLoading,
    error,
    configurationReady,
    login,
    logout
  }), [accessToken, isLoading, error, configurationReady, login, logout]);

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthContextValue {
  const context = useContext(AuthContext);
  if (!context) throw new Error("useAuth must be used within AuthProvider.");
  return context;
}
