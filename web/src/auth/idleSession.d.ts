export const OIDC_IDLE_TIMEOUT_MS: number;
export function getIdleTimeRemaining(
  lastActivityAt: number,
  now: number,
  timeoutMs?: number,
): number;
