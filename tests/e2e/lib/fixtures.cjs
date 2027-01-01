'use strict';
// Synthetic fixtures for the L1 fixture-driven E2E suite. Shapes mirror the DTOs used
// by web/src components (lifted from the existing tests/ui-*.cjs synthetic fixtures).
// No customer data, secrets, Telegram, Kimia or PostgreSQL is ever used.

const TOKEN = 'a'.repeat(64);
const CUSTOMER_TOKEN_1 = '1'.repeat(64);
const CUSTOMER_TOKEN_2 = '2'.repeat(64);
const TINY_PNG = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jX1cAAAAASUVORK5CYII=',
  'base64'
);

function baseState(overrides = {}) {
  return {
    owner: 101,
    groups: [],
    messages: [],
    receiveRequests: [],
    orders: [],
    entries: [],
    activity: [],
    bindings: [],
    ...overrides
  };
}

function message(overrides = {}) {
  return {
    id: 1,
    chatId: -1201,
    messageId: 51,
    customer: '12',
    kind: 'text',
    text: 'پیام آزمایشی',
    sentAt: '2026-01-15T14:25:00Z',
    mode: 'live',
    status: 'review',
    intent: 'account',
    hint: 'برداشت آزمایشی',
    ...overrides
  };
}

function order(overrides = {}) {
  return {
    id: 1,
    receiver: '12',
    payer: '21',
    payerChat: -2101,
    day: '2026-01-15',
    amount: 800000000,
    paid: 0,
    allocationToman: '800000000',
    receiveRequestId: null,
    accountVersion: 1,
    instructionStatus: 'queued',
    ...overrides
  };
}

function receiveRequest(overrides = {}) {
  return {
    id: 1,
    messageId: 1,
    introducingCustomer: '0012',
    status: 'draft',
    accounts: [{ version: 1, complete: true, mask: '••••0007' }],
    revisions: [{
      version: 1,
      totalIrr: '1231',
      totalToman: '123.1',
      due: '2026-01-15',
      limits: { split: true, minimumIrr: null, maximumIrr: null, count: null, method: 'روش نمونه' },
      fieldInputs: {}
    }],
    notifications: [],
    ...overrides
  };
}

function emptyDashboard(overrides = {}) {
  const rate = { percent: null, completed: 0, total: 0 };
  const delay = { samples: 0, unknown: 0, meanSeconds: null, medianSeconds: null };
  return {
    role: 'owner',
    codes: ['12', '21'],
    emergencyStopped: false,
    commandAvailable: false,
    completion: rate,
    completionValue: { creditedIrr: 0, assignedIrr: 0 },
    turnoverIrr: 0,
    outstandingIrr: 0,
    exposureIrr: 0,
    creditedPendingIrr: 0,
    independentlyCollectedIrr: 0,
    onTime: rate,
    customerDelay: delay,
    serverDelay: delay,
    operatorRechecks: { completed: 0, total: 0 },
    creditIrr: null,
    unknownDue: 0,
    limits: [],
    partial: 0,
    cancelled: 0,
    unknownTiming: 0,
    selectedExceptions: 0,
    selectedNonPayment: 0,
    selectedIncomplete: 0,
    delivery: {},
    operatorActions: {},
    duplicateSuspected: 0,
    overpaymentSurplus: 0,
    overpaymentSurplusIrr: '0',
    overdue: 0,
    overdueIrr: '0',
    metric: null,
    totalCases: 0,
    cases: [],
    page: 1,
    pageSize: 20,
    ...overrides
  };
}

const defaultSettlementDay = () => ({
  today: '2026-01-16',
  canClose: false,
  cases: [],
  closedDays: [],
  notices: [],
  extraLedger: []
});

const defaultBalances = () => ({
  source: 'کیمیای ماک',
  status: 'fresh',
  asOf: '2026-01-15T14:25:00Z',
  localAmountsSource: 'محاسبات محلی آزمایشی',
  cashIrr: '1231',
  reservedIrr: '100',
  availableIrr: '1131',
  receivableIrr: null,
  payableIrr: '1131',
  pendingIrr: '0',
  verifiedIrr: '0',
  correctedIrr: '0',
  extraIrr: '0'
});

function createApi(options = {}) {
  const token = options.token ?? TOKEN;
  const tokens = options.tokens ?? [token];
  const state = options.state === null ? null : baseState(options.state);
  const config = {
    role: 'owner',
    telegram: 'متصل',
    receive: { readerState: 'healthy', backlogCount: 0, lastPoll: '2026-01-15T14:25:00Z' },
    model: 'synthetic-model',
    customerCodes: ['12', '21'],
    allocationEnabled: false,
    receiveApprovalsEnabled: false,
    instructionDispatchEnabled: false,
    proposalFilling: false,
    ...options.config
  };
  const calls = [];
  const handlers = options.handlers || {};
  const handleHook = options.handle || null;
  const fixture = {
    token,
    tokens,
    state,
    config,
    calls,
    handle: null
  };

  fixture.callsFor = (method, path) =>
    calls.filter(call => call.method === method && (path instanceof RegExp ? path.test(call.path) : call.path === path));
  fixture.lastCall = (method, path) => fixture.callsFor(method, path).at(-1);
  fixture.resetCalls = () => {
    calls.length = 0;
  };

  fixture.handle = async route => {
    const request = route.request();
    const url = new URL(request.url());
    const path = url.pathname;
    const method = request.method();
    let body = null;
    const raw = request.postData();
    if (raw) {
      try {
        body = JSON.parse(raw);
      } catch {
        body = raw;
      }
    }
    const headers = request.headers();
    const call = {
      method,
      path,
      query: Object.fromEntries(url.searchParams),
      body,
      headers,
      approval: headers['x-goldsettle-approval'] || null,
      auth: headers['authorization'] || ''
    };
    calls.push(call);
    const HANDLED = { handled: true };
    const ctx = {
      route,
      request,
      url,
      method,
      path,
      query: call.query,
      body,
      call,
      state,
      config,
      calls,
      fixture,
      json: async (value, status = 200) => { await route.fulfill({ status, json: value }); return HANDLED; },
      text: async (value, status = 200, contentType = 'text/plain; charset=utf-8') => {
        await route.fulfill({ status, contentType, body: value });
        return HANDLED;
      },
      empty: async (status = 204) => { await route.fulfill({ status, body: '' }); return HANDLED; },
      raw: async value => { await route.fulfill(value); return HANDLED; },
      png: async (buffer = TINY_PNG) => {
        await route.fulfill({ status: 200, contentType: 'image/png', body: buffer });
        return HANDLED;
      }
    };

    if (handleHook) {
      const produced = await handleHook(ctx);
      if (produced !== undefined) return produced;
    }

    const handler = handlers[`${method} ${path}`] ?? handlers[path];
    if (handler) {
      const produced = await handler(ctx);
      if (produced !== undefined) return produced;
    }

    if (method === 'GET' && path === '/api/state') {
      return ctx.json({ ...config, state });
    }
    if (method === 'GET' && path === '/api/settlement-day') {
      return ctx.json(config.settlementDay ?? defaultSettlementDay());
    }
    if (method === 'GET' && path === '/api/review/queue') {
      return ctx.json(config.reviewQueue ?? []);
    }
    // D09U — S-12 queue inactivity warning settings read model (fixture default: unconfigured; tests override handlers/config).
    if (method === 'GET' && path === '/api/review/queue/settings') {
      return ctx.json(config.reviewQueueSettings ?? {
        warningMinutes: null, version: 0, updatedBy: '', updatedAt: null, history: [], warnings: []
      });
    }
    if (method === 'GET' && path === '/api/dashboard') {
      return ctx.json(config.dashboard ?? emptyDashboard({ role: config.role }));
    }
    if (method === 'GET' && path === '/api/manager-reports') {
      return ctx.json({ reports: config.managerReports ?? [] });
    }
    // D06AU — S-09 non-collection report/reconciliation read model (fixture default: unknown
    // collection, no report, role-aware report flag false; tests override handlers/config).
    if (method === 'GET' && /^\/api\/payments\/[0-9a-f-]+\/collection$/.test(path)) {
      const id = path.split('/')[3];
      return ctx.json((config.collections && config.collections[id]) ?? {
        paymentId: id, bankStatus: 'unknown', collectionStatus: 'unknown', postingState: null,
        postingReason: null, postingRefA: null, postingRefB: null, correctionState: null,
        reconciliationStatus: null, reportedAt: null, dueAt: null, onTime: null, lateFlag: null,
        reconciliationNote: null, actorRole: null, anchorAmbiguous: null, canReport: false, version: 1,
        bankDay: null, bankTime: null, amountIrr: '0', bank: '', identifierLabel: '', identifier: '',
        report: null, correction: null, summary: null, audit: []
      });
    }
    // D07U — S-11 fixed six-field creditor copy preview read model (fixture default: no preview yet;
    // tests override handlers/config). No interactive control is added to the panel.
    if (method === 'GET' && path === '/api/creditor-copy/preview') {
      return ctx.json(config.creditorCopyPreview ?? { preview: null });
    }
    if (method === 'GET' && path === '/api/creditor-copy/preview') {
      return ctx.json(config.creditorCopyPreview ?? { preview: null });
    }
    // C11U2 — S-16 staff directory read model (fixture default; tests may override handlers).
    if (method === 'GET' && path === '/api/staff') {
      return ctx.json({ items: config.staff ?? [] });
    }
    // C11U3 — S-14 groups inventory read model (fixture default: empty inventory; tests override handlers/config).
    if (method === 'GET' && path === '/api/groups/inventory') {
      return ctx.json(config.groupInventory ?? {
        botUsername: null, addToGroupUrl: null, connected: [], discovered: [], conflicts: [], pendingChallenges: []
      });
    }
    if (method === 'GET' && /^\/api\/groups\/-?\d+\/members$/.test(path)) {
      const chatId = Number(path.split('/')[3]);
      return ctx.json(config.members ?? {
        chatId, refreshedAt: null, items: [], total: 0,
        note: 'ربات فقط اعضایی را می‌بیند که پیام فرستاده‌اند یا رویداد عضویتشان دریافت شده است؛ فهرست کامل نیست. اعضای ساکت از طریق /member ثبت‌نام می‌کنند.'
      });
    }
    if (method === 'GET' && path === '/api/member-events') {
      const onlyUnacknowledged = call.query.unacknowledged === 'true';
      const items = (config.memberEvents ?? []).filter(event => !onlyUnacknowledged || event.acknowledgedAt == null);
      return ctx.json({ items, total: items.length });
    }
    if (method === 'GET' && path === '/api/trades/customers') {
      return ctx.json(config.tradeCustomers ?? { total: 0, items: [] });
    }
    if (method === 'GET' && path === '/api/trades') {
      return ctx.json(config.trades ?? { total: 0, items: [], reviews: [] });
    }
    if (method === 'GET' && /^\/api\/trades\/[0-9a-f-]+$/.test(path)) {
      const id = path.split('/')[3];
      const item = (config.trades?.items ?? []).find(trade => trade.id === id);
      return item ? ctx.json(item) : ctx.json({ error: 'دسترسی مجاز نیست.' }, 403);
    }
    if (method === 'GET' && path === '/api/customers') {
      return ctx.json(config.customers ?? { items: [], total: 0, page: 1, pageSize: 15 });
    }
    if (method === 'GET' && path.startsWith('/api/customers/')) {
      return customerDefault(ctx, config);
    }
    if (method === 'GET' && /^\/api\/file\/[^/]+$/.test(path)) {
      return ctx.raw({
        status: 200,
        contentType: 'application/octet-stream',
        headers: { 'Content-Disposition': 'attachment; filename="synthetic.bin"' },
        body: Buffer.from('synthetic attachment')
      });
    }
    if (method === 'GET' && /^\/api\/review\/queue\/\d+\/crop$/.test(path)) {
      return ctx.png();
    }
    if (config.customerApp) {
      const customerResult = await customerAppDefault(ctx, config.customerApp);
      if (customerResult !== undefined) return customerResult;
    }
    return null;
  };

  return fixture;
}

function customerDefault(ctx, config) {
  const { method, path, json } = ctx;
  const rest = path.slice('/api/customers/'.length);
  const [id, ...segments] = rest.split('/');
  if (method === 'GET' && segments.length === 0 && config.customerProfile) return json(config.customerProfile);
  if (method === 'GET' && segments[0] === 'groups' && segments.length === 1) return json(config.customerGroups ?? []);
  if (method === 'GET' && segments[0] === 'representatives' && segments.length === 1) return json(config.representatives ?? []);
  if (method === 'GET' && segments[0] === 'balances' && segments.length === 1) return json(config.balances ?? defaultBalances());
  if (method === 'GET' && segments[0] === 'history' && segments.length === 1) {
    return json(config.history ?? { items: [], total: 0, page: 1, pageSize: 20 });
  }
  if (method === 'GET' && segments[0] === 'dossier' && segments.length === 1) {
    return json(config.dossier ?? { items: [], total: 0, page: 1, pageSize: 20, exportsEnabled: true });
  }
  if (method === 'GET' && segments[0] === 'dossier' && segments[1] === 'export') {
    return ctx.raw({
      status: 200,
      contentType: 'application/octet-stream',
      headers: { 'Content-Disposition': 'attachment; filename="partner-dossier.xlsx"' },
      body: Buffer.from('synthetic export')
    });
  }
  if (id === undefined) return null;
  return null;
}

function customerAppDefault(ctx, customerApp) {
  const { method, path, query, url, json, call } = ctx;
  if (!path.startsWith('/api/customer-app/')) return undefined;
  const credential = call.auth.startsWith('Bearer ') ? call.auth.slice(7) : '';
  const profileFor = token => (customerApp.profiles ? customerApp.profiles[token] : undefined);
  if (method === 'GET' && path === '/api/customer-app/me') {
    if (customerApp.invalidCredentials?.includes(credential)) return json({ error: 'دسترسی اپ آزمایشی فعال نیست یا کلید معتبر نیست.' }, 401);
    const profile = profileFor(credential);
    if (!profile) return json({ error: 'دسترسی اپ آزمایشی فعال نیست یا کلید معتبر نیست.' }, 401);
    return json({
      customer: profile.customer,
      orders: profile.orders ?? [],
      requests: profile.requests ?? []
    });
  }
  const assistant = path === '/api/customer-app/assistant';
  if (method === 'GET' && assistant) {
    if (customerApp.invalidCredentials?.includes(credential)) return json({ error: 'دسترسی اپ آزمایشی فعال نیست یا کلید معتبر نیست.' }, 401);
    if (query.topic === 'obligations') {
      const profile = profileFor(credential);
      if (!profile) return json({ error: 'دسترسی اپ آزمایشی فعال نیست یا کلید معتبر نیست.' }, 401);
      return json({ customer: profile.customer, orders: profile.orders ?? [], requests: profile.requests ?? [] });
    }
    if (query.topic === 'status') {
      const order = customerApp.orderDetails?.[query.id];
      if (!order) return json({ error: 'دستور در دسترس نیست.' }, 404);
      if (order.credential && order.credential !== credential) return json({ error: 'دستور در دسترس نیست.' }, 404);
      return json(order);
    }
  }
  if (method === 'GET' && /^\/api\/customer-app\/orders\/[^/]+$/.test(path)) {
    const id = path.split('/')[4];
    const order = customerApp.orderDetails?.[id];
    if (!order || (order.credential && order.credential !== credential)) return json({ error: 'دستور در دسترس نیست.' }, 404);
    return json(order);
  }
  if (method === 'GET' && /^\/api\/customer-app\/orders\/[^/]+\/instruction$/.test(path)) {
    return json({ text: customerApp.instructionText ?? 'GS-1 · دستور پرداخت آزمایشی' });
  }
  if (method === 'GET' && path === '/api/customer-app/balance') {
    return json(customerApp.balance ?? {
      source: 'کیمیای ماک',
      cashIrr: '1231',
      availableIrr: '1131',
      reservedIrr: '1231'
    });
  }
  if (method === 'POST' && /^\/api\/customer-app\/orders\/[^/]+\/(receipts|actions)$/.test(path)) {
    return json({ ok: true });
  }
  if (method === 'POST' && path === '/api/customer-app/requests') {
    if (customerApp.requestError) return json({ error: customerApp.requestError }, 400);
    return json({ id: 1, status: 'draft' });
  }
  return undefined;
}

module.exports = {
  TOKEN,
  CUSTOMER_TOKEN_1,
  CUSTOMER_TOKEN_2,
  TINY_PNG,
  baseState,
  message,
  order,
  receiveRequest,
  emptyDashboard,
  defaultSettlementDay,
  defaultBalances,
  createApi
};
