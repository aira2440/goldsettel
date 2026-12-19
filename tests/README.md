# S01 baseline tests

Use only disposable synthetic data. In the repository root run

```sh
dotnet build server/GoldSettle.csproj
dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj --logger "console;verbosity=detailed"
(cd web && npm ci && npm run build)
```

The integration suite uses the actual API host but replaces both HTTP transports. The first test intentionally takes at least 120 seconds. No Telegram, Ollama or Kimia endpoint is contacted. It records synthetic state/response snapshots in test output. The original pilot expects toman in its order/review DTOs; this is a baseline fixture, with no change to the later integer-IRR contract.

## Browser check

With .NET 10, Node.js, Playwright and a Chromium executable available, run the web build above and publish the server to a disposable directory. Use a separate config file with an empty Telegram token, no Ollama model, a free loopback panel port, and its own temporary dataPath. Copy web/dist into the published app's wwwroot. Seed store.json in that temporary dataPath with the following synthetic snapshot:

```json
{"messages":[{"id":1,"chatId":-1201,"messageId":51,"sender":101,"customer":"12","kind":"text","text":"حساب آزمایشی بدون مبلغ","sentAt":"2026-01-15T14:25:00Z","mode":"live","status":"review","intent":"account","hint":"مبلغ مشخص نیست"}]}
```

Start the published app using GOLDSETTLE_CONFIG set to the temporary config. Run `GOLDSETTLE_TEST_PANEL=http://127.0.0.1:5182 CHROMIUM_PATH=/path/to/chromium node tests/ui-baseline.cjs` (adjust the port and executable; Playwright must be resolvable by Node). The browser opens the inbox row, checks the missing-amount hint and required empty amount input, and asserts zero orders and entries. It performs no POST requests. Alternatively inspect these same fields manually. Stop the temporary app and delete its data/config after the check. Never use a real panel.

## S02 receive regression

The .NET suite additionally uses fake Telegram/network responses, a controlled OCR gate and a manually advanced clock. It verifies startup failure, no webhook changes, idle vs stalled polling, safe error/recovery, owner-only private status, invalid model output and the save-before-ack boundary. No live service is contacted. The synthetic two-group supervised procedure is in `tests/S02-supervised.md`.

To test the compiled panel with old/missing API keys and stale status, serve `web/dist` on a disposable loopback HTTP server, then run `GOLDSETTLE_TEST_PANEL=http://127.0.0.1:51994 CHROMIUM_PATH=/path/to/chromium node tests/ui-receive.cjs` with Playwright available. All `/api/state` requests are intercepted with synthetic data; the check exercises recovery after a failed refresh. Existing `ui-baseline.cjs` remains applicable.
