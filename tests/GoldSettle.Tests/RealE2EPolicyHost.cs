using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

// U03 — test-only real host bridge for the manager-policy L3-real E2E.
//
// The real policy confirmation endpoint (/api/policies/confirm) is protected by the
// real independent Telegram approval provider (TelegramSensitiveApproval). A published
// offline panel deliberately has no Telegram transport, so it can never complete that
// approval. This env-gated fixture starts the real application host (the same Program,
// middleware, Pilot, RuntimeStore and disposable PostgreSQL database as E01) behind a
// loopback Kestrel relay and replaces ONLY the outbound Telegram HTTP transport with a
// synthetic in-process handler (the same transport fake every L2 test uses).
//
// It is never a production backdoor: it is a no-op unless GOLDSETTLE_REAL_E2E_HOST=1
// and GOLDSETTLE_REAL_E2E_FIXTURE point at a disposable RealE2EFixture directory.
// Only a test-only control path on the relay (/__test/telegram/approve, /__test/stop)
// is intercepted; every other request is forwarded unchanged to the real API host.
public sealed class RealE2EPolicyHost
{
    private const string ControlApprove = "/__test/telegram/approve";
    private const string ControlStop = "/__test/stop";
    private const string ControlKimiaCalls = "/__test/kimia/calls";
    private const string ControlKimiaReset = "/__test/kimia/reset-calls";
    private const string ControlKimiaTimeout = "/__test/kimia/timeout-next-submit";
    // C11U3 (S-14 L3-real, tests/e2e-real/40-group-access.cjs): test-only synthetic group membership
    // update (the real Telegram pipeline observes the chat passively) and read-only synthetic state summary.
    private const string ControlGroupMember = "/__test/telegram/group-member";
    private const string ControlPilotSummary = "/__test/pilot/summary";
    // C11I (A06; owner-approved limited test-only adaptation 2026-12-31): test-only synthetic seed for a
    // persisted legacy customer+representative identity conflict on the running host (fixture data
    // only; never auto-resolved or removed). Q-38 rejects creating that conflict through the routes.
    private const string ControlLegacyIdentityConflict = "/__test/legacy-identity-conflict";

    // D01U — test-only probe around the real PolicyFakeBalances mock adapter. It records
    // the exact lookup/submit sequence (proving lookup-before-submit and lookup-before-retry)
    // and can inject a synthetic commit-then-timeout (the mock pair commits, the caller sees
    // an unknown outcome, and the next immediate lookups also time out) so the E2E can drive
    // the real unknown -> retry -> posted recovery path without real Kimia traffic.
    private sealed class E2EPostingProbe(IServiceProvider provider) : IKimiaPosting
    {
        private readonly Lazy<PolicyFakeBalances> inner = new(() => provider.GetRequiredService<PolicyFakeBalances>());
        private readonly object gate = new();
        private readonly List<string> calls = [];
        private bool timeoutAfterSubmit;
        private int failLookups;

        public string[] Calls { get { lock (gate) return [.. calls]; } }
        public void Reset() { lock (gate) { calls.Clear(); timeoutAfterSubmit = false; failLookups = 0; } }
        public void ArmCommitThenTimeout() { lock (gate) { timeoutAfterSubmit = true; } }

        public KimiaResult Lookup(string operationKey)
        {
            lock (gate)
            {
                calls.Add("lookup:" + operationKey);
                if (failLookups > 0) { failLookups--; throw new TimeoutException("synthetic lookup timeout after committed submit."); }
            }
            return inner.Value.Lookup(operationKey);
        }

        public KimiaResult LookupReference(string reference)
        {
            lock (gate)
            {
                calls.Add("reference:" + reference);
                if (failLookups > 0) { failLookups--; throw new TimeoutException("synthetic lookup timeout after committed submit."); }
            }
            return inner.Value.LookupReference(reference);
        }

        public KimiaResult Submit(string paymentKey, long amountIrr, string payer, string receiver)
        {
            bool inject;
            lock (gate)
            {
                calls.Add("submit:" + paymentKey);
                inject = timeoutAfterSubmit;
                timeoutAfterSubmit = false;
                if (inject) failLookups = 1;
            }
            if (!inject) return inner.Value.Submit(paymentKey, amountIrr, payer, receiver);
            // Commit in the mock journal first, then fail the acknowledgement like a real timeout.
            inner.Value.Submit(paymentKey, amountIrr, payer, receiver);
            throw new TimeoutException("synthetic commit-then-timeout.");
        }

        public KimiaResult Correct(string correctionKey, string originalKey)
        {
            lock (gate) calls.Add("correct:" + correctionKey);
            return inner.Value.Correct(correctionKey, originalKey);
        }

        public KimiaResult Complete(KimiaDocumentPair partial)
        {
            lock (gate) calls.Add("complete:" + partial.OperationKey);
            return inner.Value.Complete(partial);
        }
    }

    private sealed class FakeTelegramTransport : HttpMessageHandler
    {
        private readonly ConcurrentQueue<JsonElement> updates = new();
        private long sequence = 900;
        // Telegram update ids grow over time; deriving the base from the clock keeps
        // synthetic approvals after a real host restart above the persisted offset.
        private long updateId = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        private int getUpdatesCalls;
        private readonly ConcurrentQueue<long> sentChats = new();
        public int GetUpdatesCalls => Volatile.Read(ref getUpdatesCalls);
        public long[] SentChats => sentChats.ToArray();

        public void EnqueueApproval(long userId, string command)
        {
            var id = Interlocked.Increment(ref updateId);
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                update_id = id,
                message = new
                {
                    message_id = 700 + id,
                    from = new { id = userId, is_bot = false, first_name = "SyntheticManager" },
                    chat = new { id = userId, type = "private" },
                    date = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    text = command
                }
            }));
            updates.Enqueue(document.RootElement.Clone());
        }

        // C11U3: a synthetic my_chat_member update for a negative group chat id; the real Telegram
        // worker records only the chat identity/title/membership (passive observation, no content).
        public void EnqueueGroupMember(long chatId, string title, string status)
        {
            var id = Interlocked.Increment(ref updateId);
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                update_id = id,
                my_chat_member = new
                {
                    chat = new { id = chatId, type = "supergroup", title },
                    from = new { id = 999, is_bot = true, first_name = "SyntheticBot" },
                    date = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    old_chat_member = new
                    {
                        user = new { id = 999, is_bot = true, first_name = "SyntheticBot" },
                        status = status is "left" or "kicked" ? "member" : "left"
                    },
                    new_chat_member = new { user = new { id = 999, is_bot = true, first_name = "SyntheticBot" }, status }
                }
            }));
            updates.Enqueue(document.RootElement.Clone());
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("api.telegram.org", request.RequestUri!.Host);
            var method = request.RequestUri.Segments.Last();
            var body = request.Content is null ? default : await request.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            switch (method)
            {
                case "getMe":
                    return Result(new { id = 999, username = "synthetic_bot", can_read_all_group_messages = true });
                case "getWebhookInfo":
                    return Result(new { url = "" });
                case "getUpdates":
                    Interlocked.Increment(ref getUpdatesCalls);
                    await Task.Delay(50, ct);
                    var batch = new List<JsonElement>();
                    while (updates.TryDequeue(out var item)) batch.Add(item);
                    return Result(batch);
                case "getChatAdministrators":
                    return Result(new[]
                    {
                        new
                        {
                            user = new { id = 777010, is_bot = false, first_name = "مدیر", last_name = "تلگرام", username = "tg_admin" },
                            status = "administrator"
                        }
                    });
                case "sendMessage":
                    sentChats.Enqueue(body.GetProperty("chat_id").GetInt64());
                    return Result(new
                    {
                        message_id = Interlocked.Increment(ref sequence),
                        chat = new { id = body.GetProperty("chat_id").GetInt64() }
                    });
                default:
                    throw new InvalidOperationException("Unexpected fake Telegram operation: " + method);
            }
        }

        private static HttpResponseMessage Result(object result) =>
            new(HttpStatusCode.OK) { Content = JsonContent.Create(new { ok = true, result }) };
    }

    [Fact]
    public async Task RealE2EPolicyHostServesRealApprovalFlowForRealBrowser()
    {
        if (Environment.GetEnvironmentVariable("GOLDSETTLE_REAL_E2E_HOST") != "1") return;
        var fixture = Environment.GetEnvironmentVariable("GOLDSETTLE_REAL_E2E_FIXTURE");
        if (string.IsNullOrWhiteSpace(fixture))
            throw new InvalidOperationException("Set GOLDSETTLE_REAL_E2E_FIXTURE to the disposable RealE2EFixture directory.");
        fixture = Path.GetFullPath(fixture);
        var previousConfig = Environment.GetEnvironmentVariable("GOLDSETTLE_CONFIG");
        var fake = new FakeTelegramTransport();
        E2EPostingProbe? postingProbe = null;
        WebApplication? relay = null;
        WebApplicationFactory<Program>? factory = null;
        try
        {
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixture, "fixture.json")));
            var manifestRoot = manifest.RootElement;
            var port = manifestRoot.GetProperty("panelPort").GetInt32();
            var managerId = manifestRoot.GetProperty("managerId").GetInt64();
            var ownerId = manifestRoot.TryGetProperty("ownerId", out var ownerValue) ? ownerValue.GetInt64() : 0;
            // Any fixture staff account may confirm its own panel challenge (only synthetic fixture ids).
            var allowedStaff = new HashSet<long> { managerId, ownerId };
            foreach (var key in new[] { "operatorId", "accountantId", "supportId" })
                if (manifestRoot.TryGetProperty(key, out var staffValue) && staffValue.ValueKind == JsonValueKind.Number)
                    allowedStaff.Add(staffValue.GetInt64());
            allowedStaff.Remove(0);
            var config = JsonSerializer.Deserialize<PilotSettings>(File.ReadAllText(Path.Combine(fixture, "config.json")),
                new JsonSerializerOptions(JsonSerializerDefaults.Web)
                {
                    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
                }) ?? throw new InvalidOperationException("Fixture config is missing.");
            // Keep the real host, staff, store connection, disposable database and mock
            // Kimia; enable only the synthetic Telegram transport and the preview window
            // the manager command flow needs (AppSimulationEnabled must stay false while a
            // Telegram token is configured, per PilotSettings.ValidateStaff).
            var settings = config with
            {
                Telegram = config.Telegram with { Token = "12345:" + new string('x', 30) },
                AppSimulationEnabled = false,
                AppAccounts = [],
                ManagerPolicy = new(PreviewSeconds: 600, SnapshotMaxAgeSeconds: 600, SnapshotTimeoutSeconds: 30,
                    Scopes: config.ManagerPolicy.Scopes)
            };
            var hostConfig = Path.Combine(fixture, "host-config.json");
            File.WriteAllText(hostConfig, JsonSerializer.Serialize(settings, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            Environment.SetEnvironmentVariable("GOLDSETTLE_CONFIG", hostConfig);

            var hostRoot = Path.Combine(fixture, "host-root");
            var wwwroot = Path.Combine(hostRoot, "wwwroot");
            if (Directory.Exists(wwwroot)) Directory.Delete(wwwroot, true);
            Directory.CreateDirectory(wwwroot);
            var dist = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "web", "dist"));
            if (!File.Exists(Path.Combine(dist, "index.html")))
                throw new InvalidOperationException("web/dist is missing; build the web app before starting the real E2E host.");
            CopyDirectory(dist, wwwroot);

            factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            {
                builder.UseContentRoot(hostRoot);
                builder.ConfigureTestServices(services =>
                {
                    services.RemoveAll<Telegram>();
                    services.AddSingleton(new Telegram(settings, new HttpClient(fake)));
                    // D01U: record/observe the real mock-Kimia posting adapter (test-only control paths).
                    services.RemoveAll<IKimiaPosting>();
                    services.AddSingleton<IKimiaPosting>(sp => postingProbe = new E2EPostingProbe(sp));
                });
            });
            using (factory.CreateClient()) { /* force the real application host to start */ }
            using var invoker = new HttpMessageInvoker(factory.Server.CreateHandler());
            postingProbe ??= new E2EPostingProbe(factory.Services);
            var probe = postingProbe;

            var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var relayBuilder = WebApplication.CreateSlimBuilder();
            relayBuilder.WebHost.UseKestrel();
            relayBuilder.WebHost.UseUrls($"http://127.0.0.1:{port}");
            relay = relayBuilder.Build();
            relay.Run(async context =>
            {
                if (context.Request.Path == ControlApprove && HttpMethods.IsPost(context.Request.Method))
                {
                    using var document = await JsonDocument.ParseAsync(context.Request.Body);
                    var command = document.RootElement.TryGetProperty("command", out var commandValue) ? commandValue.GetString() : null;
                    var userId = document.RootElement.TryGetProperty("userId", out var userValue) ? userValue.GetInt64() : 0;
                    if (string.IsNullOrWhiteSpace(command) || !command.StartsWith("/approve ", StringComparison.Ordinal) ||
                        userId <= 0 || !allowedStaff.Contains(userId))
                    {
                        context.Response.StatusCode = 400;
                        return;
                    }
                    var before = fake.GetUpdatesCalls;
                    fake.EnqueueApproval(userId, command);
                    var deadline = DateTime.UtcNow.AddSeconds(15);
                    // Two further getUpdates polls prove the update was delivered and handled
                    // by the real Telegram provider before the browser retries the request.
                    while (DateTime.UtcNow < deadline && fake.GetUpdatesCalls < before + 2) await Task.Delay(20);
                    if (fake.GetUpdatesCalls < before + 2) { context.Response.StatusCode = 504; return; }
                    await Task.Delay(50);
                    context.Response.StatusCode = 204;
                    return;
                }
                if (context.Request.Path == ControlStop && HttpMethods.IsPost(context.Request.Method))
                {
                    stop.TrySetResult();
                    context.Response.StatusCode = 204;
                    return;
                }
                if (context.Request.Path == ControlKimiaCalls && HttpMethods.IsGet(context.Request.Method))
                {
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync(JsonSerializer.Serialize(new { calls = probe.Calls }));
                    return;
                }
                if (context.Request.Path == ControlKimiaReset && HttpMethods.IsPost(context.Request.Method))
                {
                    probe.Reset();
                    context.Response.StatusCode = 204;
                    return;
                }
                if (context.Request.Path == ControlKimiaTimeout && HttpMethods.IsPost(context.Request.Method))
                {
                    probe.ArmCommitThenTimeout();
                    context.Response.StatusCode = 204;
                    return;
                }
                if (context.Request.Path == ControlGroupMember && HttpMethods.IsPost(context.Request.Method))
                {
                    using var document = await JsonDocument.ParseAsync(context.Request.Body);
                    var chatId = document.RootElement.TryGetProperty("chatId", out var chatValue) ? chatValue.GetInt64() : 0;
                    var title = document.RootElement.TryGetProperty("title", out var titleValue) ? titleValue.GetString() : null;
                    var status = document.RootElement.TryGetProperty("status", out var statusValue) ? statusValue.GetString() : "member";
                    if (chatId >= 0 || string.IsNullOrWhiteSpace(title) ||
                        status is not ("member" or "left" or "kicked" or "administrator" or "creator" or "restricted"))
                    {
                        context.Response.StatusCode = 400;
                        return;
                    }
                    var before = fake.GetUpdatesCalls;
                    fake.EnqueueGroupMember(chatId, title, status);
                    var deadline = DateTime.UtcNow.AddSeconds(15);
                    while (DateTime.UtcNow < deadline && fake.GetUpdatesCalls < before + 2) await Task.Delay(20);
                    if (fake.GetUpdatesCalls < before + 2) { context.Response.StatusCode = 504; return; }
                    await Task.Delay(50);
                    context.Response.StatusCode = 204;
                    return;
                }
                if (context.Request.Path == ControlLegacyIdentityConflict && HttpMethods.IsPost(context.Request.Method))
                {
                    // C11I (A06; owner-approved limited test-only adaptation 2026-12-31): seed the
                    // persisted legacy identity conflict for an existing synthetic member of a
                    // connected chat (PENDING representative of the chat's bound customer for a
                    // member that is also a customer profile). Synthetic fixture ids only.
                    using var document = await JsonDocument.ParseAsync(context.Request.Body);
                    var chatId = document.RootElement.TryGetProperty("chatId", out var chatValue) && chatValue.ValueKind == JsonValueKind.Number ? chatValue.GetInt64() : 0;
                    var telegramUserId = document.RootElement.TryGetProperty("telegramUserId", out var userValue) && userValue.ValueKind == JsonValueKind.Number ? userValue.GetInt64() : 0;
                    if (chatId >= 0 || telegramUserId <= 0)
                    {
                        context.Response.StatusCode = 400;
                        return;
                    }
                    var pilot = factory!.Services.GetRequiredService<Pilot>();
                    if (!SeedLegacyIdentityConflict(pilot, chatId, telegramUserId))
                    {
                        context.Response.StatusCode = 400;
                        return;
                    }
                    context.Response.StatusCode = 204;
                    return;
                }
                if (context.Request.Path == ControlPilotSummary && HttpMethods.IsGet(context.Request.Method))
                {
                    // Read-only synthetic state summary for the L3-real assertions (no secrets; fixture data only).
                    var snap = factory!.Services.GetRequiredService<Pilot>().Snapshot();
                    var summary = new
                    {
                        archivedGroups = snap.ArchivedGroups.Select(a => new
                        {
                            id = a.Id, chatId = StoreUnits.Id(a.Group.ChatId), customer = a.Group.Customer, title = a.Group.Title,
                            reason = a.Reason, archivedBy = StoreUnits.Id(a.ArchivedBy), archivedAt = a.ArchivedAt,
                            members = a.Group.Members.Select(StoreUnits.Id).OrderBy(x => x, StringComparer.Ordinal).ToArray(),
                            roles = (a.Group.Roles ?? new Dictionary<long, StaffRole>()).OrderBy(x => x.Key)
                                .ToDictionary(x => StoreUnits.Id(x.Key), x => (int)x.Value)
                        }).ToArray(),
                        bindings = snap.Bindings.Select(b => new
                        {
                            chatId = StoreUnits.Id(b.ChatId), customer = b.Customer, version = b.Version, revoked = b.RevokedAt is not null
                        }).ToArray(),
                        groups = snap.Groups.Select(g => new { chatId = StoreUnits.Id(g.ChatId), customer = g.Customer, title = g.Title }).ToArray(),
                        observedChats = snap.ObservedChats.Select(x => new
                        {
                            chatId = StoreUnits.Id(x.ChatId), title = x.Title, source = x.Source, currentlyMember = x.CurrentlyMember
                        }).ToArray(),
                        discoveries = snap.Discoveries.Select(d => new
                        {
                            id = d.Id, customerId = d.CustomerId, state = d.State, chatId = d.ChatId is long c ? StoreUnits.Id(c) : null, title = d.Title
                        }).ToArray(),
                        telegramSentChats = fake.SentChats.Select(StoreUnits.Id).ToArray()
                    };
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync(JsonSerializer.Serialize(summary, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
                    return;
                }
                var target = new Uri($"http://localhost{context.Request.Path}{context.Request.QueryString}");
                using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), target);
                foreach (var header in context.Request.Headers)
                {
                    if (header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
                        header.Key.Equals("Connection", StringComparison.OrdinalIgnoreCase)) continue;
                    request.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
                }
                if (context.Request.ContentLength > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding"))
                {
                    using var buffer = new MemoryStream();
                    await context.Request.Body.CopyToAsync(buffer);
                    request.Content = new ByteArrayContent(buffer.ToArray());
                    if (context.Request.ContentType is { } contentType)
                        request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
                }
                using var response = await invoker.SendAsync(request, context.RequestAborted);
                context.Response.StatusCode = (int)response.StatusCode;
                foreach (var header in response.Headers)
                {
                    if (header.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)) continue;
                    context.Response.Headers[header.Key] = header.Value.ToArray();
                }
                foreach (var header in response.Content.Headers)
                {
                    if (header.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)) continue;
                    context.Response.Headers[header.Key] = header.Value.ToArray();
                }
                await response.Content.CopyToAsync(context.Response.Body);
            });
            await relay.StartAsync();

            var baseUrl = $"http://127.0.0.1:{port}";
            using var health = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            var ready = false;
            for (var attempt = 0; attempt < 100 && !ready; attempt += 1)
            {
                try { ready = (await health.GetAsync(baseUrl + "/health/live")).StatusCode == HttpStatusCode.NoContent; }
                catch { /* not listening yet */ }
                if (!ready) await Task.Delay(100);
            }
            if (!ready) throw new InvalidOperationException("Real E2E host relay did not become ready.");
            var readyPath = Path.Combine(fixture, "host-ready.json");
            File.WriteAllText(readyPath, JsonSerializer.Serialize(new { baseUrl, port, pid = Environment.ProcessId, managerId, ownerId },
                new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            await Task.WhenAny(stop.Task, Task.Delay(TimeSpan.FromMinutes(10)));
            File.Delete(readyPath);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GOLDSETTLE_CONFIG", previousConfig);
            if (relay is not null)
            {
                try { await relay.StopAsync(); } catch { /* best effort */ }
                await relay.DisposeAsync();
            }
            factory?.Dispose();
        }
    }

    // C11I (A06; owner-approved limited test-only adaptation 2026-12-31): persists one synthetic
    // legacy identity conflict on the running host — a PENDING representative of the chat's bound
    // customer for telegramUserId (which is also a customer profile's Telegram id) — by writing the
    // same legacy row shape directly into the live state and saving it through the real runtime
    // store (loaded-legacy-state semantics; nothing removed, merged or auto-resolved). Test-only:
    // this bridge is a no-op unless GOLDSETTLE_REAL_E2E_HOST=1 with a disposable fixture.
    private static bool SeedLegacyIdentityConflict(Pilot pilot, long chatId, long telegramUserId)
    {
        var snapshot = pilot.Snapshot();
        var binding = snapshot.Bindings.FirstOrDefault(b => b.ChatId == chatId && b.RevokedAt is null);
        var profile = binding is null ? null : snapshot.CustomerProfiles.FirstOrDefault(p => p.KimiaCode == binding.Customer);
        if (binding is null || profile is null) return false;
        if (snapshot.Representatives.Any(r => r.TelegramUserId == telegramUserId && r.Status != "REVOKED")) return false;
        var now = DateTimeOffset.UtcNow;
        var created = new CustomerRepresentative(Guid.NewGuid(), profile.Id, "نمایندهٔ قدیمی آزمایشی", null, telegramUserId,
            [new RepresentativeMembership(chatId, binding.Version)], "PENDING", now, null);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var gate = typeof(Pilot).GetField("gate", flags)!.GetValue(pilot)!;
        var stateField = typeof(Pilot).GetField("state", flags)!;
        var save = typeof(Pilot).GetMethod("Save", flags)!;
        lock (gate)
        {
            var state = (PilotState)stateField.GetValue(pilot)!;
            state.Representatives.Add(created);
            state.RepresentativeChanges.Add(new(created.CustomerId, created.Id, "legacy-seed", now, null, null, created));
            save.Invoke(pilot, [null]);
        }
        return true;
    }

    private static void CopyDirectory(string source, string destination)
    {
        foreach (var directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(directory.Replace(source, destination));
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, file.Replace(source, destination), true);
    }
}
