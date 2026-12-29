'use strict';
// E01 — synthetic seed helpers for the real browser→API→PostgreSQL harness (L3-real).
// Seeding goes through either:
//   - the test-only fixture generator tests/GoldSettle.Tests/RealE2EFixture.cs (gated
//     by GOLDSETTLE_REAL_E2E_FIXTURE), which creates a disposable goldsettle_stage_*
//     database on GOLDSETTLE_TEST_PG and stages a synthetic snapshot with the real
//     LegacyStage.Import path (no production backdoor), or
//   - the public panel API (apiRequest) using synthetic fixture-only staff tokens.
// Synthetic tokens below are fixture-only ('a'*64 owner, 'b'*64 operator,
// 'c'*64 manager) and are never valid against any real deployment.
const { spawnSync } = require('node:child_process');
const fs = require('node:fs');
const path = require('node:path');

const REPO_ROOT = path.resolve(__dirname, '..', '..', '..');
const TEST_PROJECT = path.join(REPO_ROOT, 'tests', 'GoldSettle.Tests', 'GoldSettle.Tests.csproj');

const FIXTURE_TOKENS = Object.freeze({
  owner: 'a'.repeat(64),
  operator: 'b'.repeat(64),
  manager: 'c'.repeat(64),
  customerApp: '2'.repeat(64)
});

function runDotnet(args, env) {
  const result = spawnSync('dotnet', args, {
    cwd: REPO_ROOT,
    encoding: 'utf8',
    env: { ...process.env, ...env },
    maxBuffer: 16 * 1024 * 1024
  });
  if (result.error) throw new Error(`dotnet ${args[0]} could not start: ${result.error.message}`);
  if (result.status !== 0) {
    throw new Error(`dotnet ${args.join(' ')} failed (exit ${result.status}).\n${result.stdout || ''}\n${result.stderr || ''}`);
  }
  return result;
}

function runDotnetWithEnv(args, env) {
  const result = spawnSync('dotnet', args, {
    cwd: REPO_ROOT,
    encoding: 'utf8',
    env,
    maxBuffer: 16 * 1024 * 1024
  });
  if (result.error) throw new Error(`dotnet ${args[0]} could not start: ${result.error.message}`);
  if (result.status !== 0) {
    throw new Error(`dotnet ${args.join(' ')} failed (exit ${result.status}).\n${result.stdout || ''}\n${result.stderr || ''}`);
  }
  return result;
}

function readManifest(root) {
  const file = path.join(root, 'fixture.json');
  if (!fs.existsSync(file)) throw new Error(`fixture.json not found in ${root}; run the RealE2E fixture generator first.`);
  return JSON.parse(fs.readFileSync(file, 'utf8'));
}

// Creates the disposable database + synthetic state + panel config in `root`.
// Requires GOLDSETTLE_TEST_PG (disposable server with CREATE DATABASE access).
// Optional options (used by the V03 round runner; default callers are unchanged):
//   env: full environment replacement (so the runner can set exact variant flags)
//   noBuild: add --no-build (also honoured via GOLDSETTLE_REAL_E2E_NO_BUILD=1)
function generateFixture(root, port, options = {}) {
  const baseEnvironment = options.env || process.env;
  if (!baseEnvironment.GOLDSETTLE_TEST_PG) {
    throw new Error('Set GOLDSETTLE_TEST_PG to a disposable PostgreSQL server with CREATE DATABASE access.');
  }
  const args = ['test', TEST_PROJECT, '--nologo'];
  if (options.noBuild || process.env.GOLDSETTLE_REAL_E2E_NO_BUILD === '1') args.push('--no-build');
  args.push('--filter', 'FullyQualifiedName~RealE2E');
  const fixtureEnvironment = {
    GOLDSETTLE_REAL_E2E_FIXTURE: root,
    GOLDSETTLE_REAL_E2E_PORT: String(port),
    GOLDSETTLE_REAL_E2E_CLEANUP: ''
  };
  if (options.env) runDotnetWithEnv(args, { ...options.env, ...fixtureEnvironment });
  else runDotnet(args, fixtureEnvironment);
  return readManifest(root);
}

// Drops the disposable goldsettle_stage_* database recorded in fixture.json.
function cleanupFixture(root) {
  try {
    const args = ['test', TEST_PROJECT, '--nologo'];
    if (process.env.GOLDSETTLE_REAL_E2E_NO_BUILD === '1') args.push('--no-build');
    args.push('--filter', 'FullyQualifiedName~RealE2E');
    runDotnet(
      args,
      {
        GOLDSETTLE_REAL_E2E_FIXTURE: root,
        GOLDSETTLE_REAL_E2E_CLEANUP: '1'
      }
    );
  } catch (error) {
    // Cleanup is best effort; surface the failure to the caller without hiding it.
    console.error(`fixture cleanup failed: ${error.message}`);
    return false;
  }
  return true;
}

// V03 — runs the env-gated tests/GoldSettle.Tests/RealE2EFixture.cs round database
// plan (clone from a template / drop owned round databases through Npgsql).
// Returns the raw spawnSync result (test may exit non-zero after writing the result
// JSON with per-operation errors); throws only when dotnet cannot start.
function runRoundDatabasePlan(planPath, resultPath, options = {}) {
  const baseEnvironment = options.env || process.env;
  if (!baseEnvironment.GOLDSETTLE_TEST_PG) {
    throw new Error('Set GOLDSETTLE_TEST_PG to a disposable PostgreSQL server with CREATE DATABASE access.');
  }
  const args = ['test', TEST_PROJECT, '--nologo'];
  if (options.noBuild || process.env.GOLDSETTLE_REAL_E2E_NO_BUILD === '1') args.push('--no-build');
  args.push('--filter', 'FullyQualifiedName~RealE2ERoundDatabases');
  const overrides = {
    GOLDSETTLE_REAL_E2E_DB_PLAN: planPath,
    GOLDSETTLE_REAL_E2E_DB_RESULT: resultPath
  };
  const environment = options.env ? { ...options.env, ...overrides } : { ...process.env, ...overrides };
  const result = spawnSync('dotnet', args, {
    cwd: REPO_ROOT,
    encoding: 'utf8',
    env: environment,
    maxBuffer: 16 * 1024 * 1024
  });
  if (result.error) throw new Error(`dotnet ${args[0]} could not start: ${result.error.message}`);
  return result;
}

// Public panel API call with a synthetic staff token. Only loopback base URLs are
// accepted. Never intercepts; the request reaches the real API host.
async function apiRequest(baseUrl, apiPath, options = {}) {
  const target = new URL(baseUrl);
  if (!['127.0.0.1', 'localhost'].includes(target.hostname)) {
    throw new Error(`refusing non-loopback API base URL: ${baseUrl}`);
  }
  if (!apiPath.startsWith('/api/')) throw new Error(`expected an /api/ path, received ${apiPath}`);
  const headers = {};
  if (options.token) headers.Authorization = 'Bearer ' + options.token;
  if (options.body !== undefined) headers['Content-Type'] = 'application/json';
  if (options.headers) Object.assign(headers, options.headers);
  const response = await fetch(baseUrl + apiPath, {
    method: options.method || (options.body !== undefined ? 'POST' : 'GET'),
    headers,
    body: options.body === undefined ? undefined : JSON.stringify(options.body),
    cache: 'no-store'
  });
  const text = await response.text();
  let json = null;
  try { json = text ? JSON.parse(text) : null; } catch { json = null; }
  return { status: response.status, ok: response.ok, json, text };
}

module.exports = { FIXTURE_TOKENS, apiRequest, generateFixture, cleanupFixture, runRoundDatabasePlan, readManifest, REPO_ROOT, TEST_PROJECT };
