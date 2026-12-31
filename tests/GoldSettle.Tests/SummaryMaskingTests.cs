using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

// D07A — six-field creditor copy allowlist guard/verification backend (Q-11 approved; B-09/C-01 kept current).
// L2 evidence: real application host/API + disposable PostgreSQL + synthetic receipt/post/posting data
// (FakeKimia, FakeTelegram, TestClock). Recipient-facing payloads are captured from the real HTTP API
// and the real Telegram transport; no /api interception, no live Telegram/Kimia/bank/customer traffic.
public sealed partial class BaselineTests
{
    private static readonly string[] SummaryAllowlist =
        ["instructionId", "amount", "bankTime", "status", "bank", "tracking"];

    private static readonly PaymentMatchingSettings SummaryMatchPolicy =
        MatchPolicy with { Rules = [new("Test A", "PAYA", "transfer", "v2", "tracking", "tracking", "[0-9]{6}")] };

    private sealed record SummaryStage(
        Sandbox Sandbox, StageTests.StageSandbox Database, TestClock Clock, PilotSettings Settings,
        int OrderId, Guid ClaimId) : IDisposable
    {
        public void Dispose()
        {
            Database.Dispose();
            Sandbox.Dispose();
        }
    }

    private static Sandbox SummarySandbox() => new(
        additionalStaff: [PolicyManager, ReceiveOperators()[0]],
        receiveApprovals: true, managerPolicy: PolicySettings,
        allocationEnabled: true, instructionDispatchEnabled: true,
        reviewPolicy: new(true, 600, new() { [Owner] = 8 }),
        paymentMatching: SummaryMatchPolicy,
        settlementDays: new(CaseDecisionsEnabled: true),
        mockPostingEnabled: true);

    // One synthetic verified posting with the approved six-field summary. app=true uses the app
    // recipient channel (S20); app=false uses the Telegram summary recipients (S19).
    private static async Task<SummaryStage> PrepareSummaryStage(bool app)
    {
        var sandbox = SummarySandbox();
        var database = new StageTests.StageSandbox();
        var clock = PolicyClock();
        try
        {
            sandbox.Activate(database.Connection);
            PilotSettings settings;
            if (app)
            {
                PilotState state;
                using (var seed = new Pilot(LoadPolicySettings(), clock)) state = seed.Snapshot();
                settings = AppSettings(LoadPolicySettings(), state);
            }
            else settings = LoadPolicySettings() with { SummaryRecipients = [Group12] };
            await File.WriteAllTextAsync(Environment.GetEnvironmentVariable("GOLDSETTLE_CONFIG")!,
                JsonSerializer.Serialize(settings, AllocationJson));

            const int orderId = 1;
            Guid claimId;
            using var fake = InstructionBalances(sandbox, clock);
            using (var pilot = new Pilot(settings, clock, fake, fake))
            {
                if (app)
                {
                    var receiver = settings.AppAccounts.Single(a => a.KimiaCode == "12");
                    var payer = settings.AppAccounts.Single(a => a.KimiaCode == "21");
                    var created = AllocationView(pilot.AppCreateRequest(receiver, AppDraft()));
                    Assert.Equal(orderId, created.GetProperty("id").GetInt32());
                    pilot.ChangeReceiveRequest(OwnerAccount, orderId, Approve(1));
                    // D02A: approved criteria settings are required before an allocation preview.
                    EnsureAllocationCriteria(pilot);
                    var proposal = AllocationView(await pilot.ProposeAllocations(OwnerAccount, orderId, new(), default));
                    await pilot.ReserveAllocations(OwnerAccount, orderId, ReservationInput(proposal), default);
                    pilot.QueueInstruction(OwnerAccount, orderId);
                    Assert.True(await pilot.DispatchNextInstruction((chat, _, _) =>
                    {
                        Assert.Equal(Group21, chat);
                        return Task.FromResult(711L);
                    }, default));
                    var review = await MatchReceipt(pilot, 971, 711, 1, tracking: "001234", appAccount: payer);
                    claimId = PostingId(MatchForPosting(pilot, review));
                }
                else
                {
                    await MatchInstruction(pilot, clock, 920, 711);
                    var review = await MatchReceipt(pilot, 971, 711, 1, tracking: "001234");
                    claimId = PostingId(MatchForPosting(pilot, review));
                }
                await pilot.ProcessPosting(claimId, default);
                await pilot.ProcessPosting(claimId, default);
                var posting = pilot.Snapshot().Postings.Single(p => p.OriginalKey is null);
                Assert.Equal("verified", posting.State);
                Assert.Equal(app ? "available" : "pending", posting.Delivery!.State);
            }
            return new SummaryStage(sandbox, database, clock, settings, orderId, claimId);
        }
        catch
        {
            database.Dispose();
            sandbox.Dispose();
            throw;
        }
    }

    private static readonly string[] ForbiddenCopyFields =
        [SyntheticOwner, "صاحب آزمایشی مستقل", IbanOne, "واریزکنندهٔ مصنوعی", "account owner", "depositor",
         "original-", ".sealed", "%PDF", "storageDigest", "fileId", "mime", "base64", "photo", "document",
         "attachment", "operation key", "operationKey"];

    private static void AssertNoForbiddenCopyFields(string payload, Incoming receipt)
    {
        foreach (var forbidden in ForbiddenCopyFields)
            Assert.DoesNotContain(forbidden, payload, StringComparison.Ordinal);
        Assert.DoesNotContain(receipt.File!, payload, StringComparison.Ordinal);
        Assert.DoesNotContain(receipt.Digest!, payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(receipt.StorageDigest!, payload, StringComparison.OrdinalIgnoreCase);
    }

    private static void AssertNoGroupInformation(string payload)
    {
        Assert.DoesNotContain("-1201", payload, StringComparison.Ordinal);
        Assert.DoesNotContain("-2101", payload, StringComparison.Ordinal);
        Assert.DoesNotContain("Group12", payload, StringComparison.Ordinal);
        Assert.DoesNotContain("Group21", payload, StringComparison.Ordinal);
    }

    // E2E-D07A-1: recipient copy contains exactly the six fields with synthetic posting data.
    [StageFact]
    public async Task D07A_1_RecipientCopyContainsExactlyTheSixApprovedFields()
    {
        using var stage = await PrepareSummaryStage(app: true);
        using var host = stage.Sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: stage.Clock, backgroundWorkers: false);
        var pilot = host.Services.GetRequiredService<Pilot>();
        var posting = pilot.Snapshot().Postings.Single(p => p.OriginalKey is null);
        Assert.Equal("verified", posting.State);
        Assert.NotNull(posting.Summary);
        using var receiver = TradeClient(host, AppToken("12"));

        using var response = await receiver.GetAsync($"/api/customer-app/orders/{stage.OrderId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var payment = Assert.Single(body.GetProperty("payments").EnumerateArray());
        var summary = payment.GetProperty("summary");
        Assert.Equal(JsonValueKind.Object, summary.ValueKind);
        Assert.Equal(SummaryAllowlist, summary.EnumerateObject().Select(x => x.Name).ToArray());
        Assert.Equal("GS-1", summary.GetProperty("instructionId").GetString());
        Assert.Equal("100 ریال", summary.GetProperty("amount").GetString());
        Assert.Equal("2026-01-15 17:15:12 تهران", summary.GetProperty("bankTime").GetString());
        Assert.Equal("ثبت شد، در انتظار وصول بانکی", summary.GetProperty("status").GetString());
        Assert.Equal("TEST A", summary.GetProperty("bank").GetString());
        Assert.Equal("tracking 001234", summary.GetProperty("tracking").GetString());
        // Render is the exact six-field allowlist and deterministic text.
        var rendered = SettlementSummary.Render(posting.Summary!);
        Assert.Equal(new[] { "GS-1", "100 ریال", "2026-01-15 17:15:12 تهران", "ثبت شد، در انتظار وصول بانکی", "TEST A", "tracking 001234" },
            new[] { rendered.InstructionId, rendered.Amount, rendered.BankTime, rendered.Status, rendered.Bank, rendered.Tracking });
        Assert.Equal(6, rendered.Text().Split('\n').Length);
        Assert.Equal(rendered, SettlementSummary.Render(posting.Summary!));
        Assert.Equal(rendered.Text(), SettlementSummary.Render(posting.Summary!).Text());
        var replay = await receiver.GetFromJsonAsync<JsonElement>($"/api/customer-app/orders/{stage.OrderId}");
        Assert.Equal(summary.GetRawText(), Assert.Single(replay.GetProperty("payments").EnumerateArray()).GetProperty("summary").GetRawText());
    }

    // E2E-D07A-2: forbidden personal/internal fields and original media absent from every recipient-facing payload.
    [StageFact]
    public async Task D07A_2_ForbiddenFieldsAndOriginalMediaAbsentFromRecipientPayloads()
    {
        // Telegram recipient copy: real transport, text-only sendMessage.
        using (var stage = await PrepareSummaryStage(app: false))
        {
            var wire = new FakeTelegram { StopPolling = true };
            using var host = stage.Sandbox.Host(wire, new FakeModel(), approve: true, clock: stage.Clock, backgroundWorkers: false);
            var pilot = host.Services.GetRequiredService<Pilot>();
            var telegram = host.Services.GetRequiredService<Telegram>();
            var receipt = pilot.Snapshot().Messages.Single(m => m.Kind == "document" && m.File is not null);
            var posting = pilot.Snapshot().Postings.Single(p => p.OriginalKey is null);
            Assert.True(await pilot.DispatchSummary(telegram.SendInstruction, default));
            var sent = Assert.Single(wire.Sent);
            Assert.Equal(new[] { "chat_id", "text" }, sent.EnumerateObject().Select(x => x.Name).OrderBy(x => x, StringComparer.Ordinal).ToArray());
            Assert.Equal(Group12, sent.GetProperty("chat_id").GetInt64());
            var text = sent.GetProperty("text").GetString()!;
            Assert.Equal(SettlementSummary.Render(posting.Summary!).Text(), text);
            AssertNoForbiddenCopyFields(text, receipt);
            AssertNoGroupInformation(text);
            Assert.DoesNotContain("مانده", text);
            Assert.DoesNotContain("باقیمانده", text);
            // Retry state is settled: a second pass must not send anything or alter the copy.
            Assert.False(await pilot.DispatchSummary(telegram.SendInstruction, default));
            Assert.Single(wire.Sent);
        }

        // App recipient copy: real HTTP API from the same six-field summary.
        using (var stage = await PrepareSummaryStage(app: true))
        {
            using var host = stage.Sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
                clock: stage.Clock, backgroundWorkers: false);
            var pilot = host.Services.GetRequiredService<Pilot>();
            var receipt = pilot.Snapshot().Messages.Single(m => m.Kind == "document" && m.File is not null);
            var posting = pilot.Snapshot().Postings.Single(p => p.OriginalKey is null);
            using var receiver = TradeClient(host, AppToken("12"));
            var body = await receiver.GetFromJsonAsync<JsonElement>($"/api/customer-app/orders/{stage.OrderId}");
            var summary = Assert.Single(body.GetProperty("payments").EnumerateArray()).GetProperty("summary");
            Assert.Equal(SummaryAllowlist, summary.EnumerateObject().Select(x => x.Name).ToArray());
            Assert.Equal(SettlementSummary.Render(posting.Summary!).Text(),
                string.Join("\n", SummaryAllowlist.Select(key => summary.GetProperty(key).GetString())));
            AssertNoForbiddenCopyFields(summary.GetRawText(), receipt);
            AssertNoForbiddenCopyFields(body.GetRawText(), receipt);
            AssertNoGroupInformation(summary.GetRawText());
            Assert.DoesNotContain("remainingIrr", summary.GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain("paidIrr", summary.GetRawText(), StringComparison.Ordinal);
            Assert.Empty(body.GetProperty("uploads").EnumerateArray());
        }
    }

    // E2E-D07A-3: original receipt bytes/hash unchanged after render/dispatch.
    [StageFact]
    public async Task D07A_3_OriginalReceiptBytesAndHashUnchangedAfterRenderAndDispatch()
    {
        using var stage = await PrepareSummaryStage(app: false);
        var wire = new FakeTelegram { StopPolling = true };
        using var host = stage.Sandbox.Host(wire, new FakeModel(), approve: true, clock: stage.Clock, backgroundWorkers: false);
        var pilot = host.Services.GetRequiredService<Pilot>();
        var telegram = host.Services.GetRequiredService<Telegram>();
        var receipt = pilot.Snapshot().Messages.Single(m => m.Kind == "document" && m.File is not null);
        var posting = pilot.Snapshot().Postings.Single(p => p.OriginalKey is null);
        var originalPath = Path.Combine(stage.Settings.DataPath, receipt.File!);
        var sealedBefore = await File.ReadAllBytesAsync(originalPath);
        var plainBefore = pilot.Originals.Read(receipt) ?? throw new InvalidOperationException("synthetic original missing");
        var sealedHashBefore = Convert.ToHexString(SHA256.HashData(sealedBefore));
        var plainHashBefore = Convert.ToHexString(SHA256.HashData(plainBefore));
        Assert.Equal(receipt.StorageDigest, sealedHashBefore);
        Assert.Equal(receipt.Digest, plainHashBefore);
        Assert.Equal(receipt.MediaBytes, plainBefore.Length);
        var filesBefore = Directory.GetFiles(stage.Settings.DataPath).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray();

        var first = SettlementSummary.Render(posting.Summary!);
        var second = SettlementSummary.Render(posting.Summary!);
        Assert.Equal(first, second);
        Assert.Equal(first.Text(), second.Text());
        Assert.Equal(6, first.Text().Split('\n').Length);
        Assert.DoesNotContain(originalPath, first.Text(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".sealed", first.Text(), StringComparison.OrdinalIgnoreCase);

        Assert.True(await pilot.DispatchSummary(telegram.SendInstruction, default));
        Assert.Equal(first.Text(), Assert.Single(wire.Sent).GetProperty("text").GetString());

        var sealedAfter = await File.ReadAllBytesAsync(originalPath);
        var plainAfter = pilot.Originals.Read(receipt) ?? throw new InvalidOperationException("synthetic original missing after dispatch");
        Assert.Equal(sealedBefore, sealedAfter);
        Assert.Equal(plainBefore, plainAfter);
        Assert.Equal(sealedHashBefore, Convert.ToHexString(SHA256.HashData(sealedAfter)));
        Assert.Equal(plainHashBefore, Convert.ToHexString(SHA256.HashData(plainAfter)));
        Assert.Equal(receipt.Digest, Convert.ToHexString(SHA256.HashData(plainAfter)));
        Assert.Equal(receipt.StorageDigest, Convert.ToHexString(SHA256.HashData(sealedAfter)));
        var receiptAfter = pilot.Snapshot().Messages.Single(m => m.Id == receipt.Id);
        Assert.Equal(receipt.File, receiptAfter.File);
        Assert.Equal(receipt.Digest, receiptAfter.Digest);
        Assert.Equal(receipt.StorageDigest, receiptAfter.StorageDigest);
        Assert.Equal(receipt.MediaBytes, receiptAfter.MediaBytes);
        Assert.Equal(filesBefore, Directory.GetFiles(stage.Settings.DataPath).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        Assert.Equal(posting.Summary, pilot.Snapshot().Postings.Single(p => p.OriginalKey is null).Summary);
    }

    // E2E-D07A-4: 6-field allowlist regression S19/AC22 green and no cumulative/remaining; unauthorized 403.
    [StageFact]
    public async Task D07A_4_AllowlistRegressionS19Ac22AndUnauthorized403()
    {
        using var stage = await PrepareSummaryStage(app: true);
        using var host = stage.Sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: stage.Clock, backgroundWorkers: false);
        var pilot = host.Services.GetRequiredService<Pilot>();
        var posting = pilot.Snapshot().Postings.Single(p => p.OriginalKey is null);
        var claim = pilot.Snapshot().PaymentClaims.Single(c => c.Id == stage.ClaimId);
        Assert.Equal("001234", claim.Identity.Identifier);
        Assert.EndsWith("001234", SettlementSummary.Render(posting.Summary!).Tracking);

        using var receiver = TradeClient(host, AppToken("12"));
        var body = await receiver.GetFromJsonAsync<JsonElement>($"/api/customer-app/orders/{stage.OrderId}");
        var summary = Assert.Single(body.GetProperty("payments").EnumerateArray()).GetProperty("summary");
        Assert.Equal(SummaryAllowlist, summary.EnumerateObject().Select(x => x.Name).ToArray());
        Assert.Equal("GS-1", summary.GetProperty("instructionId").GetString());
        Assert.EndsWith("001234", summary.GetProperty("tracking").GetString());
        Assert.Equal("ثبت شد، در انتظار وصول بانکی", summary.GetProperty("status").GetString());
        Assert.DoesNotContain("paid", summary.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("remaining", summary.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cumulative", summary.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("مانده", summary.GetRawText());
        Assert.Equal(6, SettlementSummary.Render(posting.Summary!).Text().Split('\n').Length);

        // Only the recipient gets the creditor copy: the payer app account reads the order with summary=null.
        using var payer = TradeClient(host, AppToken("21"));
        var payerBody = await payer.GetFromJsonAsync<JsonElement>($"/api/customer-app/orders/{stage.OrderId}");
        Assert.Equal(JsonValueKind.Null, Assert.Single(payerBody.GetProperty("payments").EnumerateArray()).GetProperty("summary").ValueKind);

        // Unauthenticated / wrong-key callers are rejected before the recipient copy.
        using var anonymous = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/customer-app/orders/{stage.OrderId}")).StatusCode);
        using var wrong = TradeClient(host, new string('z', 64));
        Assert.Equal(HttpStatusCode.Unauthorized, (await wrong.GetAsync($"/api/customer-app/orders/{stage.OrderId}")).StatusCode);

        // Unauthorized staff role cannot read the owner-only customer dossier (contains the delivery/summary row).
        var profile = pilot.Snapshot().CustomerProfiles.Single(c => c.KimiaCode == "12");
        using var operatorClient = TradeClient(host, new string('b', 64));
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorClient.GetAsync($"/api/customers/{profile.Id}/dossier")).StatusCode);

        // Deactivating the recipient customer revokes the app recipient copy immediately (403).
        using var owner = Client(host);
        using var deactivated = await owner.PostAsJsonAsync($"/api/customers/{profile.Id}/status",
            new { status = "INACTIVE", expectedVersion = profile.Version, reason = "synthetic D07A deactivation" });
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);
        using var forbidden = await receiver.GetAsync($"/api/customer-app/orders/{stage.OrderId}");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }
}