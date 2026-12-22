export const OIDC_IDLE_TIMEOUT_MS = 15 * 60 * 1000;

export function getIdleTimeRemaining(lastActivityAt, now, timeoutMs = OIDC_IDLE_TIMEOUT_MS) {
  if (!Number.isFinite(lastActivityAt) || !Number.isFinite(now) ||
      !Number.isFinite(timeoutMs) || timeoutMs < 0) {
    return 0;
  }

  const elapsed = Math.max(0, now - lastActivityAt);
  return Math.max(0, timeoutMs - elapsed);
}
