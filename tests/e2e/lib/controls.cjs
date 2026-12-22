'use strict';
// Control crawler and bidirectional manifest checker for the fixture E2E suite.

const CONTROL_SELECTOR = 'button, a[href], summary, input, select, textarea, [role="button"], [role="tab"]';

function normalize(text) {
  return String(text ?? '').replace(/\s+/g, ' ').trim();
}

async function collect(page) {
  return page.evaluate(selector => {
    const normalize = text => String(text ?? '').replace(/\s+/g, ' ').trim();
    const labelText = el => {
      const labels = el.labels ? [...el.labels] : [];
      const pieces = labels.map(label => {
        const clone = label.cloneNode(true);
        clone.querySelectorAll('input, select, textarea, button, option').forEach(node => node.remove());
        return clone.textContent || '';
      });
      return normalize(pieces.join(' '));
    };
    const visible = el => {
      if (el.matches('input[type=hidden]')) return false;
      if (el.closest('[hidden]')) return false;
      if (el.classList.contains('rail-scrim')) return false;
      const ariaHidden = el.closest('[aria-hidden="true"]');
      if (ariaHidden && ariaHidden !== el) return false;
      const style = getComputedStyle(el);
      if (style.display === 'none' || style.visibility === 'hidden' || style.opacity === '0') return false;
      const rect = el.getBoundingClientRect();
      if (rect.width === 0 || rect.height === 0) return false;
      return true;
    };
    const kindOf = el => {
      const tag = el.tagName.toLowerCase();
      if (el.getAttribute('role') === 'tab') return 'tab';
      if (tag === 'button') return el.type === 'submit' ? 'submit' : 'button';
      if (tag === 'a') return 'link';
      if (tag === 'summary') return 'summary';
      if (tag === 'select') return 'select';
      if (tag === 'textarea') return 'textarea';
      if (tag === 'input') return el.type === 'checkbox' ? 'checkbox' : el.type === 'radio' ? 'radio' : el.type === 'file' ? 'file' : el.type === 'submit' ? 'submit' : 'input';
      return el.getAttribute('role') || tag;
    };
    const nameOf = el => {
      const aria = normalize(el.getAttribute('aria-label'));
      if (aria) return aria;
      const tag = el.tagName.toLowerCase();
      if (tag === 'input' && ['submit', 'button', 'reset'].includes(el.type)) return normalize(el.value);
      if (['input', 'select', 'textarea'].includes(tag)) {
        const fromLabel = labelText(el);
        if (fromLabel) return fromLabel;
        return normalize(el.getAttribute('name') || el.getAttribute('placeholder') || el.getAttribute('title') || '');
      }
      const clone = el.cloneNode(true);
      clone.querySelectorAll('[aria-hidden="true"]').forEach(node => node.remove());
      return normalize(clone.textContent) || normalize(el.getAttribute('title') || el.getAttribute('name') || '');
    };
    return [...document.querySelectorAll(selector)].filter(visible).map(el => {
      const rect = el.getBoundingClientRect();
      return {
        tag: el.tagName.toLowerCase(),
        role: el.getAttribute('role') || '',
        type: el.getAttribute('type') || '',
        name: nameOf(el),
        id: el.id || '',
        nameAttr: el.getAttribute('name') || '',
        cls: typeof el.className === 'string' ? el.className : '',
        disabled: !!el.disabled,
        box: { x: Math.round(rect.x), y: Math.round(rect.y), w: Math.round(rect.width), h: Math.round(rect.height) },
        kind: kindOf(el)
      };
    });
  }, CONTROL_SELECTOR);
}

function matchesEntry(control, entry) {
  if (entry.name instanceof RegExp) return entry.name.test(control.name);
  return control.name === normalize(entry.name);
}

function entriesForScreens(manifest, screens) {
  const ids = Array.isArray(screens) ? screens : [screens];
  return manifest.filter(entry => ids.includes(entry.screen));
}

function matchesIgnore(control, ignore, screens) {
  if (!ignore || typeof ignore !== 'object') return false;
  if (ignore.screen && screens.length && !screens.includes(ignore.screen)) return false;
  if (ignore.selector) {
    const raw = String(ignore.selector).trim();
    if (raw.startsWith('.')) return String(control.cls || '').split(/\s+/).includes(raw.slice(1));
    if (raw.startsWith('#')) return control.id === raw.slice(1);
    return (control.cls || '') === raw;
  }
  if (ignore.name instanceof RegExp) return ignore.name.test(control.name);
  if (typeof ignore.name === 'string') return control.name === normalize(ignore.name);
  return false;
}

function checkManifest(controls, entries, ignores = [], screens = []) {
  if (!Array.isArray(entries)) throw new Error('Manifest entries must be an array.');
  if (entries.length === 0) throw new Error('Manifest is empty; every rendered control needs an entry with a test.');
  for (const entry of entries) {
    const absent = entry.kind === 'absent';
    if (!absent && !entry.test) throw new Error(`Manifest entry "${entry.screen}" / "${entry.name}" has no test reference.`);
    if (!entry.name) throw new Error(`Manifest entry on "${entry.screen}" has no name.`);
  }
  const active = entries.filter(entry => entry.kind !== 'absent');
  const absent = entries.filter(entry => entry.kind === 'absent');

  const unmatchedControls = controls.filter(control => {
    if (ignores.some(ignore => matchesIgnore(control, ignore, screens))) return false;
    return !active.some(entry => matchesEntry(control, entry));
  });
  const staleEntries = active.filter(entry => !controls.some(control => matchesEntry(control, entry)));
  const forbiddenPresent = absent.filter(entry => controls.some(control => matchesEntry(control, entry)));

  if (unmatchedControls.length || staleEntries.length || forbiddenPresent.length) {
    const lines = ['Manifest mismatch:'];
    if (unmatchedControls.length) lines.push(`  unmatched rendered controls (${unmatchedControls.length}): ` +
      unmatchedControls.map(control => `${control.kind}:${control.name || '<unnamed>'}`).join(' | '));
    if (staleEntries.length) lines.push(`  stale manifest entries not rendered (${staleEntries.length}): ` +
      staleEntries.map(entry => `${entry.screen}:${entry.name instanceof RegExp ? entry.name : entry.name}`).join(' | '));
    if (forbiddenPresent.length) lines.push(`  forbidden absent controls rendered (${forbiddenPresent.length}): ` +
      forbiddenPresent.map(entry => `${entry.screen}:${entry.name}`).join(' | '));
    throw new Error(lines.join('\n'));
  }
  return {
    matched: active.length,
    total: active.length,
    names: active.map(entry => `${entry.screen}:${entry.name instanceof RegExp ? entry.name.source : entry.name}`)
  };
}

// Open every <details> so a crawl sees the full screen surface.
async function openAllDetails(page) {
  await page.evaluate(() => {
    for (const details of document.querySelectorAll('details')) details.open = true;
  });
}

// Crawl rendered controls for the given screen ids and verify them against the manifest.
// `record(entryKeys)` optional callback used by coverage accounting.
async function crawlScreen(page, screens, manifest, options = {}) {
  const ids = Array.isArray(screens) ? screens : [screens];
  const { ignores = manifest.IGNORES ?? [], openDetails = true, record = null } = options;
  if (openDetails) await openAllDetails(page);
  const controls = await collect(page);
  const entries = entriesForScreens(manifest, ids);
  const result = checkManifest(controls, entries, ignores, ids);
  if (record) {
    for (const entry of entries.filter(item => item.kind !== 'absent')) {
      if (controls.some(control => matchesEntry(control, entry))) {
        record(`${entry.screen}|${entry.name instanceof RegExp ? entry.name.source : normalize(entry.name)}`);
      }
    }
  }
  return { controls, entries, result };
}

// Uniform action runner: click / fill / select a control matched by accessible name.
async function tap(page, name, action = {}) {
  const exact = typeof name === 'string' && action.exact !== false;
  const locator = action.locator || page.getByRole('button', { name, exact }).first();
  if (action.fill !== undefined) await locator.fill(String(action.fill));
  else if (action.select !== undefined) await locator.selectOption(action.select);
  else await locator.click();
  if (typeof action.expect === 'function') await action.expect();
}

module.exports = {
  CONTROL_SELECTOR,
  normalize,
  collect,
  checkManifest,
  matchesEntry,
  matchesIgnore,
  entriesForScreens,
  openAllDetails,
  crawlScreen,
  tap
};
