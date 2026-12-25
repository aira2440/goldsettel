'use strict';
// UXC4 — E2E-UXC4-1..3 typography, page container, base elements and reduced motion
// (L3-real): real Chromium → real compiled panel (loopback) → real API host →
// disposable PostgreSQL. Zero /api/** interception.
//
// Fixture: default RealE2EFixture.cs plus the env-gated synthetic Accountant token
// (GOLDSETTLE_REAL_E2E_ACCOUNTANT=1, 'e'*64, id 105) so the overflow sweep covers
// owner, operator, accountant and manager. The flag is off by default, so every
// other fixture/test keeps its exact staff/member counts.
//
// E2E-UXC4-1: computed h1/h2 font-weight 800 (hero + ManagerDashboard), sizes and
//             line-heights unchanged, light/dark palette tokens unchanged.
// E2E-UXC4-2: content container max-width 1320px and padding 26px 24px 84px
//             (mobile 16px 14px 96px) + overflow sweep across all visible
//             tabs/roles at 1440/1024/768/390.
// E2E-UXC4-3: .empty centered/muted per base.css, list normalization verified on
//             real list screens (customer app obligations + manager report list),
//             and prefers-reduced-motion: reduce disables transitions/animations.
//
// Run:
//   GOLDSETTLE_TEST_PG=<disposable server> NODE_PATH=<playwright folder> \
//   CHROMIUM_PATH=<chrome/chromium> node tests/e2e-real/33-visual-tokens.cjs
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const h = require('./lib/harness.cjs');
const manifest = require('../e2e/manifest.cjs');

const NAME = '33-visual-tokens';
const CUSTOMERS_TITLE = 'مدیریت مشتریان';
const EMPTY_QUERY = 'NO_MATCH_UXC4';
const LIGHT_TOKENS = {
  '--accent': '#1e3155', '--ink': '#1e2430', '--bg': '#f4f1ea', '--gold': '#b9903f',
  '--surface': '#fffdf9', '--muted': '#6b7383', '--line': '#e2dccf'
};
const DARK_TOKENS = {
  '--accent': '#8fb0e0', '--ink': '#ece8dd', '--bg': '#0f131a', '--gold': '#d8b16a',
  '--surface': '#171c26', '--muted': '#a3acba', '--line': '#2c3442'
};
const LIGHT_INK = 'rgb(30, 36, 48)';
const DARK_INK = 'rgb(236, 232, 221)';
const LIGHT_MUTED = 'rgb(107, 115, 131)';
const DARK_MUTED = 'rgb(163, 172, 186)';
const WIDTHS = [1440, 1024, 768, 390];

const results = [];
async function step(name, fn) {
  try {
    const value = await fn();
    results.push({ name, status: 'pass' });
    console.log(`PASS ${name}`);
    return value;
  } catch (error) {
    results.push({ name, status: 'fail', error: error.message });
    console.error(`FAIL ${name}: ${error.message}`);
    throw error;
  }
}

function heightFor(width) {
  return width <= 480 ? 844 : 900;
}

function parsePx(value) {
  const parsed = parseFloat(value);
  return Number.isFinite(parsed) ? parsed : NaN;
}

function allDurationsZero(value) {
  if (!value) return false;
  return value.split(',').map(part => parseFloat(part.trim())).every(seconds => Number.isFinite(seconds) && seconds === 0);
}

async function screenshot(panel, name) {
  if (process.env.GOLDSETTLE_UXC4_SCREENSHOTS !== '1') return null;
  const dir = path.join(os.tmpdir(), 'gs-uxc4');
  fs.mkdirSync(dir, { recursive: true });
  const target = path.join(dir, `${name}.png`);
  await panel.page.screenshot({ path: target, fullPage: true });
  return target;
}

async function openStaffPanel(browser, baseUrl, token, options = {}) {
  const width = options.width || 1440;
  const panel = await h.openPanel(browser, baseUrl, {
    width, height: heightFor(width), colorScheme: options.colorScheme || 'light'
  });
  await panel.page.goto(baseUrl + '/');
  await h.waitForLogin(panel.page);
  await h.login(panel.page, token);
  return panel;
}

async function waitOwnerShell(page) {
  await page.getByRole('heading', { name: 'صف پیام‌ها', level: 2, exact: true }).waitFor();
}

async function waitManagerShell(page) {
  await page.getByRole('heading', { name: 'داشبورد تسویه', level: 2, exact: true }).waitFor();
  await page.locator('.metrics.metrics-7').waitFor();
  await page.getByRole('heading', { name: 'بستن روز و موارد زمانی', level: 2, exact: true }).waitFor();
}

async function goTab(page, tab, width) {
  if (width <= 960) {
    const burger = page.locator('.nav-burger');
    await burger.waitFor({ state: 'visible' });
    if ((await burger.getAttribute('aria-expanded')) !== 'true') {
      await burger.click();
      await page.locator('.rail-open').waitFor();
    }
    await page.locator('.rail').waitFor({ state: 'visible' });
  }
  await page.locator('.rail-nav .rail-link').filter({ hasText: tab }).click();
  await page.waitForFunction(label => document.querySelector('.topbar-crumb strong')?.textContent.trim() === label, tab);
  // The trades screen (S-02) uses a page-head h1 matching its rail label; every other tab uses an h2 panel heading.
  await page.getByRole('heading', { name: tab, exact: true }).first().waitFor();
  if (tab === 'داشبورد تسویه') await page.locator('.metrics.metrics-7').waitFor();
  if (tab === CUSTOMERS_TITLE) await page.getByText('صفحه 1 · 2 مشتری', { exact: true }).waitFor();
  await page.waitForTimeout(200);
}

function measureHeading(selector) {
  const element = document.querySelector(selector);
  if (!element) return null;
  const style = getComputedStyle(element);
  const box = element.getBoundingClientRect();
  return {
    tag: element.tagName.toLowerCase(),
    text: element.textContent.trim(),
    fontWeight: style.fontWeight,
    fontSize: style.fontSize,
    lineHeight: style.lineHeight,
    letterSpacing: style.letterSpacing,
    color: style.color,
    rect: { x: box.x, y: box.y, width: box.width, height: box.height }
  };
}

function measureTokens(names) {
  const style = getComputedStyle(document.documentElement);
  const tokens = {};
  for (const name of names) tokens[name] = style.getPropertyValue(name).trim();
  tokens['--font-body'] = style.getPropertyValue('--font-body').trim();
  return tokens;
}

const TOKEN_NAMES = Object.keys(LIGHT_TOKENS);

function measureLayout() {
  const doc = document.documentElement;
  const main = document.querySelector('.main-col > main');
  const style = main ? getComputedStyle(main) : null;
  const box = main ? main.getBoundingClientRect() : null;
  const clipped = [...document.querySelectorAll('main .panel, main .hero, main .metrics, main .table')]
    .filter(element => {
      const rect = element.getBoundingClientRect();
      return rect.width > 0 && (rect.left < -0.5 || rect.right > innerWidth + 0.5);
    })
    .map(element => {
      const rect = element.getBoundingClientRect();
      return {
        tag: element.tagName.toLowerCase(),
        className: typeof element.className === 'string' ? element.className : '',
        left: Math.round(rect.left), right: Math.round(rect.right), width: Math.round(rect.width)
      };
    });
  const headings = [...document.querySelectorAll('main h1, main h2')].map(element => {
    const headingStyle = getComputedStyle(element);
    return {
      tag: element.tagName.toLowerCase(),
      text: element.textContent.trim(),
      fontWeight: headingStyle.fontWeight,
      fontSize: headingStyle.fontSize
    };
  });
  return {
    viewport: { width: innerWidth, height: innerHeight },
    scroll: { document: doc.scrollWidth, body: document.body.scrollWidth, inner: innerWidth },
    overflow: doc.scrollWidth > innerWidth + 0.5 || document.body.scrollWidth > innerWidth + 0.5,
    clipped,
    main: main ? {
      maxWidth: style.maxWidth,
      minWidth: style.minWidth,
      width: style.width,
      paddingTop: style.paddingTop,
      paddingRight: style.paddingRight,
      paddingBottom: style.paddingBottom,
      paddingLeft: style.paddingLeft,
      marginLeft: style.marginLeft,
      marginRight: style.marginRight,
      rect: { x: box.x, y: box.y, width: box.width, height: box.height, right: box.right, bottom: box.bottom }
    } : null,
    headings
  };
}

function assertLayout(layout, { width, context, atWide = false }) {
  assert.ok(layout.main, `${context}: main container present`);
  const mobile = width <= 960;
  assert.equal(layout.overflow, false,
    `${context}: no horizontal page overflow (scrollWidth ${layout.scroll.document}/${layout.scroll.body} > ${layout.scroll.inner})`);
  assert.deepEqual(layout.clipped, [], `${context}: no panel/hero/metrics/table outside viewport`);
  assert.equal(layout.main.maxWidth, '1320px', `${context}: container max-width 1320px`);
  assert.equal(layout.main.minWidth, '0px', `${context}: container min-width 0 preserved`);
  assert.equal(parsePx(layout.main.paddingTop), mobile ? 16 : 26, `${context}: container top padding`);
  assert.equal(parsePx(layout.main.paddingRight), mobile ? 14 : 24, `${context}: container inline-start padding`);
  assert.equal(parsePx(layout.main.paddingLeft), mobile ? 14 : 24, `${context}: container inline-end padding`);
  assert.equal(parsePx(layout.main.paddingBottom), mobile ? 96 : 84, `${context}: container bottom padding`);
  assert.ok(layout.main.rect.x >= -0.5 && layout.main.rect.right <= width + 0.5,
    `${context}: main stays inside viewport (${layout.main.rect.x}..${layout.main.rect.right})`);
  assert.ok(layout.main.rect.width > 0 && layout.main.rect.width <= Math.min(width, 1320) + 0.5,
    `${context}: main width ${layout.main.rect.width} within ${Math.min(width, 1320)}`);
  if (atWide) {
    assert.ok(Math.abs(layout.main.rect.width - 1320) <= 0.5,
      `${context}: main width capped at 1320px (observed ${layout.main.rect.width})`);
  }
  assert.ok(layout.headings.length > 0, `${context}: headings rendered`);
  for (const heading of layout.headings) {
    assert.equal(heading.fontWeight, '800', `${context}: ${heading.tag} «${heading.text}» weight 800`);
  }
}

async function sweepStaffRole(browser, env, role, token) {
  const panel = await openStaffPanel(browser, env.baseUrl, token, { width: 1440, height: 900, colorScheme: 'light' });
  const { page } = panel;
  await waitOwnerShell(page);
  const roleChip = (await page.locator('.role-chip').first().textContent()).trim();
  const roleLabels = { owner: 'مالک', operator: 'اپراتور', accountant: 'حسابدار' };
  assert.equal(roleChip, roleLabels[role], `${role}: role chip shows ${roleLabels[role]}`);
  const tabs = manifest.ROLE_TABS[role];
  assert.ok(Array.isArray(tabs) && tabs.length > 0, `${role}: visible tabs known`);
  const matrix = [];

  for (const width of WIDTHS) {
    await page.setViewportSize({ width, height: heightFor(width) });
    await page.waitForTimeout(180);
    for (const tab of tabs) {
      await goTab(page, tab, width);
      const layout = await page.evaluate(measureLayout);
      const context = `${role} ${tab} @${width}x${heightFor(width)}`;
      assertLayout(layout, { width, context });
      assert.equal(layout.viewport.height, heightFor(width));
      if (width <= 960) {
        assert.equal(await page.locator('.rail-open').count(), 0, `${context}: mobile drawer closes after nav`);
      }
      matrix.push({
        width, height: heightFor(width), tab,
        main: { maxWidth: layout.main.maxWidth, width: Math.round(layout.main.rect.width) },
        scroll: layout.scroll
      });
    }
  }

  // 1600px: max-width actually caps the container at 1320px and centers it.
  await page.setViewportSize({ width: 1600, height: 900 });
  await page.waitForTimeout(180);
  const wide = await page.evaluate(measureLayout);
  assertLayout(wide, { width: 1600, context: `${role} wide @1600x900`, atWide: true });
  const result = {
    role, chip: roleChip, tabs, matrix,
    wide: { width: Math.round(wide.main.rect.width), x: Math.round(wide.main.rect.x), maxWidth: wide.main.maxWidth }
  };
  h.assertClean(panel);
  await panel.context.close();
  return result;
}

async function sweepManagerRole(browser, env, token) {
  const panel = await openStaffPanel(browser, env.baseUrl, token, { width: 1440, height: 900, colorScheme: 'light' });
  const { page } = panel;
  await waitManagerShell(page);
  const roleChip = (await page.locator('.role-chip').first().textContent()).trim();
  assert.equal(roleChip, 'مدیر', 'manager: role chip shows مدیر');
  assert.equal(await page.locator('.rail-shell').count(), 0, 'manager: simple shell without rail');
  const matrix = [];
  for (const width of WIDTHS) {
    await page.setViewportSize({ width, height: heightFor(width) });
    await page.waitForTimeout(220);
    const layout = await page.evaluate(measureLayout);
    const context = `manager داشبورد/بستن روز @${width}x${heightFor(width)}`;
    assertLayout(layout, { width, context });
    matrix.push({
      width, height: heightFor(width), tab: 'manager shell',
      main: { maxWidth: layout.main.maxWidth, width: Math.round(layout.main.rect.width) },
      scroll: layout.scroll
    });
  }
  await page.setViewportSize({ width: 1600, height: 900 });
  await page.waitForTimeout(220);
  const wide = await page.evaluate(measureLayout);
  assertLayout(wide, { width: 1600, context: 'manager wide @1600x900', atWide: true });
  const result = {
    role: 'manager', chip: roleChip, tabs: ['manager shell'], matrix,
    wide: { width: Math.round(wide.main.rect.width), x: Math.round(wide.main.rect.x), maxWidth: wide.main.maxWidth }
  };
  h.assertClean(panel);
  await panel.context.close();
  return result;
}

function assertEmptyState(metrics, { expectedColor, context }) {
  assert.ok(metrics, `${context}: empty state present`);
  assert.equal(metrics.text, 'مشتری یافت نشد.', `${context}: real API empty text`);
  assert.equal(metrics.textAlign, 'center', `${context}: text-align center`);
  assert.equal(metrics.fontSize, '13px', `${context}: font-size 13px`);
  assert.equal(parsePx(metrics.paddingTop), 14, `${context}: padding-top 14px`);
  assert.equal(parsePx(metrics.paddingBottom), 14, `${context}: padding-bottom 14px`);
  assert.equal(parsePx(metrics.paddingLeft), 2, `${context}: padding-left 2px`);
  assert.equal(parsePx(metrics.paddingRight), 2, `${context}: padding-right 2px`);
  assert.equal(metrics.color, expectedColor, `${context}: muted color token`);
  assert.ok(metrics.rect.width > 0 && metrics.rect.height > 0, `${context}: empty box visible`);
  assert.ok(Math.abs((metrics.rect.x + metrics.rect.width / 2) - metrics.parentCenter) <= 2,
    `${context}: empty box centered in its parent`);
}

(async () => {
  let env;
  let server;
  let browser;
  const record = { scenario: 'E2E-UXC4-1..3', task: 'UXC4', steps: [] };
  try {
    // Request the optional synthetic accountant token from the fixture generator
    // (fresh fixture created below; test-only, never production code or data).
    process.env.GOLDSETTLE_REAL_E2E_ACCOUNTANT = '1';
    env = await h.createEnvironment();
    browser = await h.launch();
    const ownerToken = env.manifest.ownerToken;
    const operatorToken = env.manifest.operatorToken;
    const managerToken = env.manifest.managerToken;
    const accountantToken = env.manifest.accountantToken;
    const appToken = env.manifest.appToken;
    assert.ok(typeof accountantToken === 'string' && /^e{64}$/.test(accountantToken),
      'fixture must expose the env-gated synthetic accountant token');
    record.fixture = {
      panelPort: env.manifest.panelPort,
      database: env.manifest.database,
      accountantId: env.manifest.accountantId,
      appOrderId: env.manifest.appOrderId
    };

    await step('static-zero-api-interception', async () => {
      const hits = h.scanForApiRouteInterception();
      assert.deepEqual(hits, [], `tests/e2e-real must not register page.route for /api/: ${hits.join('; ')}`);
      record.staticInterceptionHits = hits.length;
    });

    await step('start-real-panel-against-disposable-postgresql', async () => {
      server = await env.startServer();
      assert.equal(server.ready, true, `panel not ready: ${server.output.stderr || server.output.stdout}`);
      assert.match(server.output.stdout, new RegExp(`GoldSettle panel: http://127\\.0\\.0\\.1:${env.port}`));
      const roles = { owner: ownerToken, operator: operatorToken, accountant: accountantToken, manager: managerToken };
      const states = {};
      for (const [role, token] of Object.entries(roles)) {
        const state = await h.apiRequest(server.baseUrl, '/api/state', { token });
        assert.equal(state.status, 200, `${role} /api/state 200`);
        assert.equal(state.json.role, role, `${role} role from real API`);
        if (role === 'manager') {
          assert.equal(state.json.state, undefined, 'manager branch keeps state null');
        } else {
          assert.ok(state.json.state && Array.isArray(state.json.state.groups), `${role} sees real PG state`);
        }
        states[role] = { status: state.status, role: state.json.role };
      }
      const health = await fetch(server.baseUrl + '/health/live');
      assert.equal(health.status, 204, 'real panel health/live 204');
      record.apiBaseline = states;
    });

    await step('e2e-uxc4-1-headings-and-tokens-light', async () => {
      const panel = await openStaffPanel(browser, env.baseUrl, ownerToken, { width: 1440, height: 900, colorScheme: 'light' });
      const { page } = panel;
      await waitOwnerShell(page);
      const hero = await page.evaluate(measureHeading, '.hero h1');
      const tokens = await page.evaluate(measureTokens, TOKEN_NAMES);
      const bodyColor = await page.evaluate(() => getComputedStyle(document.body).color);
      assert.ok(hero, 'hero h1 rendered');
      assert.equal(hero.tag, 'h1');
      assert.equal(hero.text, 'مرکز عملیات GoldSettle');
      assert.equal(hero.fontWeight, '800', 'hero h1 computed weight 800');
      assert.equal(hero.fontSize, '30px', 'hero h1 desktop font-size unchanged (clamp max 30px)');
      assert.ok(Math.abs(parsePx(hero.lineHeight) - 30 * 1.3) <= 0.1, `hero h1 line-height unchanged (${hero.lineHeight})`);
      assert.equal(hero.color, LIGHT_INK, 'hero h1 uses ink token color');
      for (const [name, expected] of Object.entries(LIGHT_TOKENS)) {
        assert.equal(tokens[name], expected, `light token ${name} unchanged`);
      }
      assert.ok(tokens['--font-body'].includes('Vazirmatn'), 'light font token uses Vazirmatn');
      assert.equal(bodyColor, LIGHT_INK, 'body ink token color unchanged');
      await screenshot(panel, 'owner-hero-1440-light');

      await goTab(page, 'داشبورد تسویه', 1440);
      const dashboard = await page.evaluate(measureHeading, 'main section.panel h2');
      const allH2 = await page.evaluate(() => [...document.querySelectorAll('main h2')].map(element => {
        const style = getComputedStyle(element);
        return { text: element.textContent.trim(), weight: style.fontWeight, size: style.fontSize, lineHeight: style.lineHeight, color: style.color };
      }));
      const dashboardH2 = allH2.find(item => item.text === 'داشبورد تسویه');
      assert.ok(dashboardH2, 'ManagerDashboard h2 rendered');
      assert.equal(dashboardH2.weight, '800', 'ManagerDashboard h2 weight 800');
      assert.equal(dashboardH2.size, '17px', 'ManagerDashboard h2 size unchanged');
      assert.ok(Math.abs(parsePx(dashboardH2.lineHeight) - 17 * 1.45) <= 0.1,
        `ManagerDashboard h2 line-height unchanged (${dashboardH2.lineHeight})`);
      assert.equal(dashboardH2.color, LIGHT_INK, 'ManagerDashboard h2 uses ink token color');
      assert.ok(dashboard && dashboard.fontWeight === '800', 'first panel heading also weight 800');
      await screenshot(panel, 'owner-dashboard-1440-light');
      h.assertClean(panel);
      record.light = { hero, dashboardH2, tokens, bodyColor };
      await panel.context.close();
    });

    await step('e2e-uxc4-1-headings-and-tokens-dark', async () => {
      const panel = await openStaffPanel(browser, env.baseUrl, ownerToken, { width: 1440, height: 900, colorScheme: 'dark' });
      const { page } = panel;
      await waitOwnerShell(page);
      const hero = await page.evaluate(measureHeading, '.hero h1');
      const tokens = await page.evaluate(measureTokens, TOKEN_NAMES);
      const bodyColor = await page.evaluate(() => getComputedStyle(document.body).color);
      assert.equal(hero.fontWeight, '800', 'dark hero h1 weight 800');
      assert.equal(hero.color, DARK_INK, 'dark hero h1 uses dark ink token');
      for (const [name, expected] of Object.entries(DARK_TOKENS)) {
        assert.equal(tokens[name], expected, `dark token ${name} unchanged`);
      }
      assert.equal(tokens['--accent'], '#8fb0e0', 'dark accent token unchanged');
      assert.equal(bodyColor, DARK_INK, 'dark body ink token color unchanged');
      await goTab(page, 'داشبورد تسویه', 1440);
      const allH2 = await page.evaluate(() => [...document.querySelectorAll('main h2')].map(element => {
        const style = getComputedStyle(element);
        return { text: element.textContent.trim(), weight: style.fontWeight, size: style.fontSize, color: style.color };
      }));
      const dashboardH2 = allH2.find(item => item.text === 'داشبورد تسویه');
      assert.ok(dashboardH2, 'dark ManagerDashboard h2 rendered');
      assert.equal(dashboardH2.weight, '800', 'dark ManagerDashboard h2 weight 800');
      assert.equal(dashboardH2.size, '17px', 'dark ManagerDashboard h2 size unchanged');
      assert.equal(dashboardH2.color, DARK_INK, 'dark ManagerDashboard h2 uses dark ink token');
      await screenshot(panel, 'owner-dashboard-1440-dark');
      h.assertClean(panel);
      record.dark = { hero, dashboardH2, tokens, bodyColor };
      await panel.context.close();
    });

    await step('e2e-uxc4-2-container-and-overflow-owner', async () => {
      record.sweep = record.sweep || {};
      record.sweep.owner = await sweepStaffRole(browser, env, 'owner', ownerToken);
    });

    await step('e2e-uxc4-2-container-and-overflow-operator', async () => {
      record.sweep.operator = await sweepStaffRole(browser, env, 'operator', operatorToken);
    });

    await step('e2e-uxc4-2-container-and-overflow-accountant', async () => {
      record.sweep.accountant = await sweepStaffRole(browser, env, 'accountant', accountantToken);
    });

    await step('e2e-uxc4-2-container-and-overflow-manager', async () => {
      record.sweep.manager = await sweepManagerRole(browser, env, managerToken);
    });

    await step('e2e-uxc4-3-empty-state-centered-light-dark', async () => {
      const panel = await openStaffPanel(browser, env.baseUrl, ownerToken, { width: 1440, height: 900, colorScheme: 'light' });
      const { page } = panel;
      await waitOwnerShell(page);
      await goTab(page, CUSTOMERS_TITLE, 1440);
      const search = page.locator('.cm-filters > label').first().locator('input');
      const responsePromise = page.waitForResponse(response => {
        const url = new URL(response.url());
        return url.pathname === '/api/customers' && url.searchParams.get('search') === EMPTY_QUERY;
      });
      await search.fill(EMPTY_QUERY);
      const response = await responsePromise;
      assert.equal(response.status(), 200, 'real empty customer search 200');
      const body = await response.json();
      assert.equal(body.total, 0, 'real empty customer search returns zero rows');
      await page.getByText('مشتری یافت نشد.', { exact: true }).waitFor();
      const measureEmpty = () => {
        const element = document.querySelector('p.empty');
        if (!element) return null;
        const style = getComputedStyle(element);
        const box = element.getBoundingClientRect();
        const parent = element.parentElement.getBoundingClientRect();
        return {
          text: element.textContent.trim(),
          textAlign: style.textAlign,
          fontSize: style.fontSize,
          color: style.color,
          paddingTop: style.paddingTop,
          paddingBottom: style.paddingBottom,
          paddingLeft: style.paddingLeft,
          paddingRight: style.paddingRight,
          rect: { x: box.x, y: box.y, width: box.width, height: box.height },
          parentCenter: parent.x + parent.width / 2
        };
      };
      const light = await page.evaluate(measureEmpty);
      assertEmptyState(light, { expectedColor: LIGHT_MUTED, context: 'empty light' });
      await screenshot(panel, 'owners-customers-empty-1440-light');

      await page.locator('button[aria-label="تغییر روشنایی"]').click();
      await page.locator('html[data-theme="dark"]').waitFor();
      await page.waitForTimeout(120);
      const dark = await page.evaluate(measureEmpty);
      assertEmptyState(dark, { expectedColor: DARK_MUTED, context: 'empty dark' });
      const darkAccent = await page.evaluate(() => getComputedStyle(document.documentElement).getPropertyValue('--accent').trim());
      assert.equal(darkAccent, '#8fb0e0', 'dark toggle keeps approved accent token');
      await screenshot(panel, 'owners-customers-empty-1440-dark');
      h.assertClean(panel);
      record.empty = { light, dark, query: EMPTY_QUERY, responseTotal: body.total };
      await panel.context.close();
    });

    await step('e2e-uxc4-3-list-styles-real-list-screens', async () => {
      const measureLists = () => [...document.querySelectorAll('ul')].map((list, index) => {
        const style = getComputedStyle(list);
        const box = list.getBoundingClientRect();
        const items = [...list.children].filter(child => child.tagName === 'LI').map(item => {
          const itemStyle = getComputedStyle(item);
          const itemBox = item.getBoundingClientRect();
          return {
            text: item.textContent.trim(),
            marginTop: itemStyle.marginTop,
            marginBottom: itemStyle.marginBottom,
            display: itemStyle.display,
            rect: { x: itemBox.x, y: itemBox.y, width: itemBox.width, height: itemBox.height }
          };
        });
        return {
          index,
          parentClass: typeof list.parentElement?.className === 'string' ? list.parentElement.className : '',
          ariaLabel: list.getAttribute('aria-label'),
          listStyleType: style.listStyleType,
          marginTop: style.marginTop,
          marginBottom: style.marginBottom,
          paddingTop: style.paddingTop,
          paddingBottom: style.paddingBottom,
          paddingLeft: style.paddingLeft,
          paddingRight: style.paddingRight,
          display: style.display,
          rect: { x: box.x, y: box.y, width: box.width, height: box.height },
          items
        };
      });

      // 1) Customer app obligations list (real list screen from real API + PostgreSQL).
      const appPanel = await h.openPanel(browser, env.baseUrl, { width: 1440, height: 900, colorScheme: 'light' });
      const appPage = appPanel.page;
      await appPage.goto(env.baseUrl + '/?customer-app');
      await appPage.getByRole('heading', { name: 'اپ مشتری آزمایشی', level: 1, exact: true }).waitFor();
      assert.equal(await appPage.locator('main.customer-app').getAttribute('dir'), 'rtl');
      await appPage.getByLabel('کلید اپ آزمایشی', { exact: true }).fill(appToken);
      await appPage.getByRole('button', { name: 'ورود', exact: true }).click();
      await appPage.getByRole('heading', { name: 'تعهدات من', level: 2, exact: true }).waitFor();
      await appPage.getByRole('button', { name: /GS-1/ }).waitFor();
      const appLists = await appPage.evaluate(measureLists);
      const obligations = appLists.find(list => list.items.length >= 1 &&
        list.items.some(item => item.text.includes('GS-1')));
      assert.ok(obligations, 'customer app obligations <ul> rendered');
      assert.equal(obligations.listStyleType, 'none', 'customer app list has no default bullet sprawl');
      assert.equal(obligations.marginTop, '0px', 'customer app list margin reset');
      assert.equal(obligations.marginBottom, '0px', 'customer app list bottom margin reset');
      assert.equal(obligations.paddingLeft, '0px', 'customer app list left padding reset');
      assert.equal(obligations.paddingRight, '0px', 'customer app list right padding reset');
      assert.ok(parsePx(obligations.items[0].marginTop) > 0, 'customer app list items keep intentional spacing');
      assert.ok(obligations.items.every(item => item.rect.width > 0 && item.rect.height > 0 && item.text.length > 0),
        'customer app list items visible and non-empty');
      assert.equal(await appPage.locator('main.customer-app ul').count(), appLists.length);
      const appOverflow = await appPage.evaluate(() => ({
        doc: document.documentElement.scrollWidth, body: document.body.scrollWidth, inner: window.innerWidth
      }));
      assert.ok(appOverflow.doc <= appOverflow.inner && appOverflow.body <= appOverflow.inner,
        'customer app list screen has no horizontal overflow');
      await screenshot(appPanel, 'customer-app-lists-1440-light');

      // Same real list screen at mobile width and dark theme.
      await appPage.setViewportSize({ width: 390, height: 844 });
      await appPage.emulateMedia({ colorScheme: 'dark' });
      await appPage.waitForTimeout(200);
      const appListsMob = await appPage.evaluate(measureLists);
      assert.ok(appListsMob.some(list => list.items.some(item => item.text.includes('GS-1'))),
        'customer app obligations list still rendered at 390 dark');
      for (const list of appListsMob) {
        assert.equal(list.listStyleType, 'none', 'customer app list style normalized at 390 dark');
        assert.equal(list.marginTop, '0px');
        assert.equal(list.marginBottom, '0px');
        assert.equal(list.paddingLeft, '0px');
        assert.equal(list.paddingRight, '0px');
      }
      const appMobOverflow = await appPage.evaluate(() => ({
        doc: document.documentElement.scrollWidth, body: document.body.scrollWidth, inner: window.innerWidth
      }));
      assert.ok(appMobOverflow.doc <= appMobOverflow.inner && appMobOverflow.body <= appMobOverflow.inner,
        'customer app list screen has no overflow at 390 dark');
      await screenshot(appPanel, 'customer-app-lists-390-dark');
      h.assertClean(appPanel);
      await appPanel.context.close();

      // 2) Manager dashboard seeded report metrics list (multi-item real list).
      const managerPanel = await openStaffPanel(browser, env.baseUrl, managerToken, { width: 1440, height: 900, colorScheme: 'light' });
      const managerPage = managerPanel.page;
      await waitManagerShell(managerPage);
      const reportSection = managerPage.locator('section[aria-label="گزارش روزانهٔ مدیر"]');
      await reportSection.locator('tbody tr').first().waitFor();
      const reportLists = await managerPage.evaluate(measureLists);
      const metricsList = reportLists.find(list => list.items.length >= 5 &&
        list.items.some(item => item.text.includes('سررسید')) && list.items.some(item => item.text.includes('تسویه')));
      assert.ok(metricsList, 'manager report metrics <ul> rendered with seeded items');
      assert.equal(metricsList.listStyleType, 'none', 'manager report list has no bullets');
      assert.equal(metricsList.marginTop, '0px', 'manager report list margin reset');
      assert.equal(metricsList.marginBottom, '0px', 'manager report list bottom margin reset');
      assert.equal(metricsList.paddingLeft, '0px', 'manager report list left padding reset');
      assert.equal(metricsList.paddingRight, '0px', 'manager report list right padding reset');
      assert.ok(metricsList.items.every(item => item.rect.width > 0 && item.rect.height > 0 && item.text.length > 0),
        'manager report list items visible and non-empty');
      const managerLayout = await managerPage.evaluate(measureLayout);
      assertLayout(managerLayout, { width: 1440, context: 'manager report list @1440' });
      await screenshot(managerPanel, 'manager-report-list-1440-light');
      h.assertClean(managerPanel);
      await managerPanel.context.close();
      record.lists = { obligations, appLists: appLists.length, reportMetricsList: metricsList };
    });

    await step('e2e-uxc4-3-reduced-motion-rail-drawer', async () => {
      const panel = await openStaffPanel(browser, env.baseUrl, ownerToken, { width: 390, height: 844, colorScheme: 'light' });
      const { page } = panel;
      await waitOwnerShell(page);
      const measureMotion = () => {
        const read = selector => {
          const element = document.querySelector(selector);
          if (!element) return null;
          const style = getComputedStyle(element);
          return {
            transitionDuration: style.transitionDuration,
            transitionProperty: style.transitionProperty,
            animationDuration: style.animationDuration,
            animationName: style.animationName,
            scrollBehavior: style.scrollBehavior,
            transform: style.transform
          };
        };
        return {
          rail: read('.rail'),
          railLink: read('.rail-link'),
          railIco: read('.rail-link .rail-ico'),
          railToggle: read('.rail-toggle'),
          railToggleIco: read('.rail-toggle .ico'),
          html: read('html'),
          body: read('body')
        };
      };
      const normal = await page.evaluate(measureMotion);
      assert.ok(parseFloat(normal.rail.transitionDuration) > 0,
        `normal motion rail transition active (${normal.rail.transitionDuration})`);
      assert.ok(parseFloat(normal.railLink.transitionDuration) > 0,
        `normal motion rail-link transition active (${normal.railLink.transitionDuration})`);

      await page.emulateMedia({ reducedMotion: 'reduce' });
      await page.waitForTimeout(120);
      const reduced = await page.evaluate(measureMotion);
      for (const [key, value] of Object.entries(reduced)) {
        assert.ok(value, `reduced motion element ${key} present`);
        assert.ok(allDurationsZero(value.transitionDuration),
          `reduced motion ${key} transition duration none (${value.transitionDuration})`);
        assert.ok(allDurationsZero(value.animationDuration),
          `reduced motion ${key} animation duration none (${value.animationDuration})`);
        assert.equal(value.scrollBehavior, 'auto', `reduced motion ${key} scroll-behavior auto`);
      }
      assert.equal(reduced.rail.transitionDuration, '0s', 'rail/drawer transition duration none under reduced motion');
      await page.locator('.nav-burger').click();
      await page.locator('.rail-open').waitFor();
      assert.equal(await page.locator('.rail').isVisible(), true, 'drawer opens under reduced motion');
      const openState = await page.evaluate(() => {
        const rail = document.querySelector('.rail');
        const style = getComputedStyle(rail);
        const box = rail.getBoundingClientRect();
        return {
          transitionDuration: style.transitionDuration,
          transform: style.transform,
          x: box.x, right: box.right, width: box.width,
          scrollWidth: document.documentElement.scrollWidth,
          innerWidth: window.innerWidth
        };
      });
      assert.equal(openState.transitionDuration, '0s', 'open drawer keeps zero transition duration');
      assert.ok(openState.transform === 'none' || openState.transform === 'matrix(1, 0, 0, 1, 0, 0)',
        `open drawer final transform settled (${openState.transform})`);
      assert.ok(openState.scrollWidth <= openState.innerWidth, 'drawer open has no horizontal overflow');
      await screenshot(panel, 'owner-drawer-open-390-reduced');
      h.assertClean(panel);
      record.reducedMotion = { normal, reduced, openState };
      await panel.context.close();
    });

    for (const entry of results) record.steps.push(entry);
    const passed = results.filter(entry => entry.status === 'pass').length;
    record.passed = passed;
    record.total = results.length;
    const reportFile = h.writeReport(NAME, record);
    console.log(`${NAME}: ${passed}/${results.length} passed`);
    console.log(`report: ${reportFile}`);
  } catch (error) {
    console.error(error);
    if (results.length) {
      record.steps = results;
      record.passed = results.filter(entry => entry.status === 'pass').length;
      record.total = results.length;
      record.failure = error.message;
      try { console.log(`report: ${h.writeReport(NAME, record)}`); } catch { /* ignore report failure */ }
    }
    process.exitCode = 1;
  } finally {
    if (browser) await browser.close().catch(() => {});
    if (server) await server.stop().catch(() => {});
    if (env) await env.cleanup();
  }
})();
