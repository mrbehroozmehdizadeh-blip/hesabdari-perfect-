import test from "node:test";
import assert from "node:assert/strict";
import { OIDC_IDLE_TIMEOUT_MS, getIdleTimeRemaining } from "./idleSession.js";

test("uses a 15-minute default OIDC inactivity window", () => {
  assert.equal(OIDC_IDLE_TIMEOUT_MS, 900_000);
  assert.equal(getIdleTimeRemaining(1_000, 1_000), 900_000);
});

test("subtracts elapsed time without extending the configured window", () => {
  assert.equal(getIdleTimeRemaining(10_000, 250_000), 660_000);
});

test("expires at and after the inactivity boundary", () => {
  assert.equal(getIdleTimeRemaining(5_000, 905_000), 0);
  assert.equal(getIdleTimeRemaining(5_000, 1_005_000), 0);
});

test("does not treat a backwards clock adjustment as elapsed inactivity", () => {
  assert.equal(getIdleTimeRemaining(50_000, 40_000), 900_000);
});

test("fails closed for invalid timestamps or timeout values", () => {
  assert.equal(getIdleTimeRemaining(Number.NaN, 1_000), 0);
  assert.equal(getIdleTimeRemaining(1_000, Number.POSITIVE_INFINITY), 0);
  assert.equal(getIdleTimeRemaining(1_000, 2_000, -1), 0);
});
