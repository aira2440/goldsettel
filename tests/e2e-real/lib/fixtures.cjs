'use strict';
// AUTH-07 — additive synthetic auth-matrix fixtures and real-API helpers for
// tests/e2e-real/57-auth-role-negative.cjs (real browser -> compiled panel -> real API ->
// disposable PostgreSQL). Synthetic values only (never real staff/customer data or production
// credentials); every mutation goes through the real exact-intent in-panel Manager approval
// channel (second actor session, no Passkey), never a backdoor or a mocked/intercepted API.
const assert = require('node:assert/strict');

// Exact 13-key AccountView contract (AUTH-04/06): no password, hash, salt, session token,
// Telegram numeric id, access key or config source is ever listed.
const ACCOUNT_VIEW_KEYS = Object.freeze([
  'active', 'additionalRoles', 'createdAt', 'customerScope', 'displayName', 'groupScope',
  'hasCredential', 'id', 'mustChangePassword', 'primaryRole', 'updatedAt', 'username', 'version'
]);

// Additive synthetic account created through the real Owner + independent Manager approval flow
// (no fixture seed; exercises the real create/edit/credential lifecycle on disposable PostgreSQL).
const CREATED_ACCOUNT = Object.freeze({
  username: 'matrix.created',
  displayName: 'حساب ماتریس منفی',
  primaryRole: 'manager',
  additionalRoles: ['operator'],
  customerScope: ['12'],
  groupScope: [-1201],
  password: 'AUTH07-Synthetic-New-Pass-9k',
  resetPassword: 'AUTH07-Synthetic-Reset-Pass-0m',
  changedDisplayName: 'حساب ماتریس منفی ویرایش‌شده',
  wrongBodyDisplayName: 'نام بدنهٔ نادرست',
  rejectedDisplayName: 'نام درخواست ردشده',
  restartDisplayName: 'نام در انتظار راه‌اندازی'
});

// Synthetic fixture account seeded by tests/GoldSettle.Tests/RealE2EFixture.cs only when
// GOLDSETTLE_REAL_E2E_AUTH07=1 (primary Operator, additional Manager + Accountant, explicit
// customer scope 12 and group scope -1201, no Telegram numeric id).
const MATRIX_FIXTURE = Object.freeze({
  username: 'matrix.roles',
  primaryRole: 'operator',
  additionalRoles: ['manager', 'accountant'],
  customerScope: ['12'],
  groupScope: [-1201]
});

const APPROVAL_CHALLENGE_KEYS = Object.freeze(['approval', 'approvalRequired', 'error']);
const APPROVAL_OBJECT_KEYS = Object.freeze(['action', 'expires', 'id']);
const INBOX_ITEM_KEYS = Object.freeze(['expiresAt', 'id', 'operation', 'requestedAt', 'requestedBy', 'status']);

// Asserts the exact in-panel challenge envelope: no Telegram command, no Passkey/WebAuthn or
// password field, a parsed UUID id and a real expiry timestamp.
function assertInPanelChallenge(result, label) {
  assert.equal(result.status, 403, `${label}: in-panel challenge is 403 (saw ${result.status} ${result.text.slice(0, 200)})`);
  assert.ok(result.json, `${label}: challenge carries a JSON body`);
  assert.deepEqual(Object.keys(result.json).sort(), [...APPROVAL_CHALLENGE_KEYS].sort(), `${label}: exact challenge envelope keys`);
  assert.equal(result.json.approvalRequired, true, `${label}: approvalRequired flag`);
  assert.deepEqual(Object.keys(result.json.approval).sort(), [...APPROVAL_OBJECT_KEYS].sort(), `${label}: exact approval keys`);
  assert.match(result.json.approval.id, /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/, `${label}: approval id is a UUID`);
  assert.equal(Number.isFinite(Date.parse(result.json.approval.expires)), true, `${label}: approval expiry is a timestamp`);
  assert.equal(typeof result.json.approval.action, 'string', `${label}: operation label present`);
  assert.ok(result.json.approval.action.length > 0, `${label}: operation label non-empty`);
  const text = JSON.stringify(result.json);
  assert.equal(/command|passkey|webauthn|password|temp/i.test(text), false,
    `${label}: in-panel challenge carries no Telegram command, Passkey/WebAuthn or password field`);
  return result.json.approval;
}

// Exact-shape assertion for an in-panel inbox item (six keys; no command/digest/secret).
function assertInboxItem(item, label) {
  assert.deepEqual(Object.keys(item).sort(), [...INBOX_ITEM_KEYS].sort(), `${label}: exact inbox item keys`);
  assert.deepEqual(Object.keys(item.requestedBy).sort(), ['accountId', 'displayName', 'role'], `${label}: requester view keys`);
  assert.equal(item.status, 'pending', `${label}: pending`);
  assert.equal(Number.isFinite(Date.parse(item.requestedAt)), true, `${label}: requestedAt timestamp`);
  assert.equal(Number.isFinite(Date.parse(item.expiresAt)), true, `${label}: expiresAt timestamp`);
  const text = JSON.stringify(item);
  assert.equal(/command|digest|sha256|password|passkey|webauthn|token/i.test(text), false, `${label}: no secret/digest/Passkey field`);
}

// Starts a real sensitive mutation: the first call must return the in-panel challenge (403
// approvalRequired, no command). Never approves by itself.
async function challengePanelMutation(h, baseUrl, requesterToken, method, path, body, label) {
  const first = await h.apiRequest(baseUrl, path, { token: requesterToken, method, body });
  const approval = assertInPanelChallenge(first, label || `${method} ${path}`);
  return { first, approval };
}

// Retries the original sensitive mutation with the exact body and X-GoldSettle-Approval.
async function retryPanelMutation(h, baseUrl, requesterToken, method, path, body, approvalId) {
  return h.apiRequest(baseUrl, path, { token: requesterToken, method, body, headers: { 'X-GoldSettle-Approval': approvalId } });
}

// Full approved mutation: challenge -> independent Manager second-actor approval ({} only, no
// Passkey) -> identical-body retry with X-GoldSettle-Approval. Returns every intermediate result.
async function approvedPanelMutation(h, { baseUrl, requesterToken, approverToken, method, path, body, label }) {
  const { first, approval } = await challengePanelMutation(h, baseUrl, requesterToken, method, path, body, label);
  const approve = await h.apiApproveInPanel(baseUrl, approverToken, approval.id, {});
  assert.equal(approve.status, 204, `${label || path}: independent Manager approval accepted without Passkey (saw ${approve.status} ${approve.text})`);
  const retry = await retryPanelMutation(h, baseUrl, requesterToken, method, path, body, approval.id);
  return { first, approval, approve, retry };
}

// Captures every console message on a panel page for secret-leak assertions.
function watchConsole(page) {
  const entries = [];
  page.on('console', message => entries.push({ type: message.type(), text: message.text() }));
  return entries;
}

// Captures POST/PUT request bodies and responses on the S-16 panel-account routes.
function trackPanelAccountTraffic(page) {
  const requests = [];
  const responses = [];
  page.on('request', request => {
    const url = new URL(request.url());
    if (!url.pathname.startsWith('/api/panel-accounts')) return;
    requests.push({
      method: request.method(), path: url.pathname,
      approval: request.headers()['x-goldsettle-approval'] || null,
      postData: request.postData()
    });
  });
  page.on('response', response => {
    const url = new URL(response.url());
    if (!url.pathname.startsWith('/api/panel-accounts')) return;
    const entry = { method: response.request().method(), path: url.pathname, status: response.status(), body: null };
    responses.push(entry);
    response.json().then(body => { entry.body = body; }).catch(() => { entry.body = null; });
  });
  return { requests, responses };
}

// DOM/text/web-storage snapshot used by every secret-leak assertion (never prints secrets).
async function snapshotPage(page) {
  return page.evaluate(() => {
    const storage = [];
    try {
      for (let i = 0; i < localStorage.length; i++) {
        const key = localStorage.key(i);
        storage.push(`local:${key}=${localStorage.getItem(key)}`);
      }
    } catch { /* storage unavailable */ }
    try {
      for (let i = 0; i < sessionStorage.length; i++) {
        const key = sessionStorage.key(i);
        storage.push(`session:${key}=${sessionStorage.getItem(key)}`);
      }
    } catch { /* storage unavailable */ }
    return { html: document.documentElement.outerHTML, text: document.body ? document.body.innerText : '', storage };
  });
}

// Asserts a secret never appears in the DOM HTML/text, web storage or console.
function assertNoSecretsInPage(snapshot, secrets, label, consoleEntries = []) {
  for (const raw of secrets) {
    const secret = String(raw || '');
    if (!secret) continue;
    assert.equal(snapshot.html.includes(secret), false, `${label}: DOM HTML must not contain a secret`);
    assert.equal(snapshot.text.includes(secret), false, `${label}: DOM text must not contain a secret`);
    assert.equal(snapshot.storage.some(entry => entry.includes(secret)), false, `${label}: web storage must not contain a secret`);
    assert.equal(consoleEntries.some(entry => entry.text.includes(secret)), false, `${label}: console must not contain a secret`);
  }
}

module.exports = {
  ACCOUNT_VIEW_KEYS,
  CREATED_ACCOUNT,
  MATRIX_FIXTURE,
  APPROVAL_CHALLENGE_KEYS,
  APPROVAL_OBJECT_KEYS,
  INBOX_ITEM_KEYS,
  assertInPanelChallenge,
  assertInboxItem,
  challengePanelMutation,
  retryPanelMutation,
  approvedPanelMutation,
  watchConsole,
  trackPanelAccountTraffic,
  snapshotPage,
  assertNoSecretsInPage
};
