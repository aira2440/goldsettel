using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

// D07U — S-11 (Q-11/C-01) fixed six-field creditor copy staff preview. Actual API E2E only:
// real application host + real HTTP API + disposable PostgreSQL (StageSandbox) with the synthetic
// D07A posting/summary/original fixture. No unit/focused/full-suite coverage is claimed here.
public sealed partial class BaselineTests
{
    private static HttpClient CreditorPreviewClient(WebApplicationFactory<Program> host, string token)
    {
        var client = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    private static readonly string[] CreditorPreviewSummaryKeys =
        ["instructionId", "amount", "bankTime", "status", "bank", "tracking"];

    private static void AssertPreviewPayloadSafe(string raw, Incoming receipt)
    {
        AssertNoForbiddenCopyFields(raw, receipt);
        AssertNoGroupInformation(raw);
        Assert.DoesNotContain(receipt.File!, raw, StringComparison.Ordinal);
        Assert.DoesNotContain(receipt.Digest!, raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(receipt.StorageDigest!, raw, StringComparison.OrdinalIgnoreCase);
        foreach (var key in new[] { "remaining", "cumulative", "paidIrr", "payer", "customer", "chat", "orderId",
            "paymentId", "payment", "delivery", "digest", "hash", "file", "media", "url", "policy", "selector", "masking" })
            Assert.DoesNotContain(key, raw, StringComparison.OrdinalIgnoreCase);
    }

    // E2E-D07U-1 (API): preview returns exactly the six approved fields from the real host/PG and
    // the server-side original-untouched indicator; the call is read-only (no state/original effect).
    // E2E-D07U-3 (API): the payload contains no forbidden personal/internal field and no original media.
    // E2E-D07U-4 (API): existing role/customer scope only (Owner/Manager allowed; Operator/others 403;
    // anonymous/wrong token 401; no policy/settings route).
    [StageFact]
    public async Task D07U_1_StaffPreviewReturnsExactlySixApprovedFieldsAndOriginalIndicator()
    {
        using var stage = await PrepareSummaryStage(app: false);
        using var host = stage.Sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: stage.Clock, backgroundWorkers: false);
        var pilot = host.Services.GetRequiredService<Pilot>();
        var posting = pilot.Snapshot().Postings.Single(p => p.OriginalKey is null);
        var receipt = pilot.Snapshot().Messages.Single(m => m.Kind == "document" && m.File is not null);
        var rendered = SettlementSummary.Render(posting.Summary!);
        var originalPath = Path.Combine(stage.Settings.DataPath, receipt.File!);
        var sealedBefore = await File.ReadAllBytesAsync(originalPath);
        var filesBefore = Directory.GetFiles(stage.Settings.DataPath).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var before = pilot.Snapshot();

        using var owner = Client(host);
        using var response = await owner.GetAsync("/api/creditor-copy/preview");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["preview"], body.EnumerateObject().Select(x => x.Name).ToArray());
        var preview = body.GetProperty("preview");
        Assert.Equal(["summary", "originalUntouched"], preview.EnumerateObject().Select(x => x.Name).ToArray());
        var summary = preview.GetProperty("summary");
        Assert.Equal(CreditorPreviewSummaryKeys, summary.EnumerateObject().Select(x => x.Name).ToArray());
        Assert.Equal(rendered.InstructionId, summary.GetProperty("instructionId").GetString());
        Assert.Equal(rendered.Amount, summary.GetProperty("amount").GetString());
        Assert.Equal(rendered.BankTime, summary.GetProperty("bankTime").GetString());
        Assert.Equal(rendered.Status, summary.GetProperty("status").GetString());
        Assert.Equal(rendered.Bank, summary.GetProperty("bank").GetString());
        Assert.Equal(rendered.Tracking, summary.GetProperty("tracking").GetString());
        Assert.Equal(rendered.Text(), string.Join("\n",
            CreditorPreviewSummaryKeys.Select(key => summary.GetProperty(key).GetString())));
        Assert.Equal(JsonValueKind.True, preview.GetProperty("originalUntouched").ValueKind);
        AssertPreviewPayloadSafe(body.GetRawText(), receipt);

        // Manager uses the same existing role gate and customer scope (PolicySettings scopes 12 and 21).
        using var manager = CreditorPreviewClient(host, new string('d', 64));
        using var managerResponse = await manager.GetAsync("/api/creditor-copy/preview");
        Assert.Equal(HttpStatusCode.OK, managerResponse.StatusCode);
        var managerBody = await managerResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(preview.GetRawText(), managerBody.GetProperty("preview").GetRawText());
        using var scoped = await manager.GetAsync("/api/creditor-copy/preview?customer=12");
        Assert.Equal(HttpStatusCode.OK, scoped.StatusCode);
        using var otherCustomer = await manager.GetAsync("/api/creditor-copy/preview?customer=21");
        Assert.Equal(HttpStatusCode.OK, otherCustomer.StatusCode);
        var otherBody = await otherCustomer.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, otherBody.GetProperty("preview").ValueKind);
        using var unknownCustomer = await manager.GetAsync("/api/creditor-copy/preview?customer=99");
        Assert.Equal(HttpStatusCode.Forbidden, unknownCustomer.StatusCode);
        using var ownerUnknown = await owner.GetAsync("/api/creditor-copy/preview?customer=99");
        Assert.Equal(HttpStatusCode.Forbidden, ownerUnknown.StatusCode);

        // Read-only: authorized preview reads leave postings/orders/claims/messages/activity and the
        // sealed original unchanged (no financial effect, no audit write from a GET preview).
        var afterReads = pilot.Snapshot();
        Assert.Equal(JsonSerializer.Serialize(before.Postings, AllocationJson), JsonSerializer.Serialize(afterReads.Postings, AllocationJson));
        Assert.Equal(JsonSerializer.Serialize(before.Orders, AllocationJson), JsonSerializer.Serialize(afterReads.Orders, AllocationJson));
        Assert.Equal(JsonSerializer.Serialize(before.PaymentClaims, AllocationJson), JsonSerializer.Serialize(afterReads.PaymentClaims, AllocationJson));
        Assert.Equal(before.Messages.Count, afterReads.Messages.Count);
        Assert.Equal(before.Activity.Count, afterReads.Activity.Count);
        Assert.Equal(sealedBefore, await File.ReadAllBytesAsync(originalPath));
        Assert.Equal(filesBefore, Directory.GetFiles(stage.Settings.DataPath).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToArray());

        // Unauthorized roles/tokens: operator 403; anonymous and wrong key 401.
        using var operatorClient = CreditorPreviewClient(host, new string('b', 64));
        Assert.Equal(HttpStatusCode.Forbidden, (await operatorClient.GetAsync("/api/creditor-copy/preview")).StatusCode);
        using var anonymous = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/creditor-copy/preview")).StatusCode);
        using var wrong = CreditorPreviewClient(host, new string('z', 64));
        Assert.Equal(HttpStatusCode.Unauthorized, (await wrong.GetAsync("/api/creditor-copy/preview")).StatusCode);

        // No masking-policy selector/settings route exists for the fixed six-field copy.
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/api/creditor-copy/policy")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/api/creditor-copy/settings")).StatusCode);
        using var policyPost = await owner.PostAsJsonAsync("/api/creditor-copy/preview", new { policy = "custom" });
        Assert.Contains(policyPost.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
    }

    // E2E-D07U-2 (API): the original-untouched indicator is server-derived (false once the sealed
    // original no longer matches); the empty state is a clean {preview:null} and still role-gated.
    [StageFact]
    public async Task D07U_2_OriginalIndicatorIsServerDerivedAndEmptyPreviewIsRoleGated()
    {
        using (var stage = await PrepareSummaryStage(app: false))
        {
            using var host = stage.Sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
                clock: stage.Clock, backgroundWorkers: false);
            var pilot = host.Services.GetRequiredService<Pilot>();
            var posting = pilot.Snapshot().Postings.Single(p => p.OriginalKey is null);
            var receipt = pilot.Snapshot().Messages.Single(m => m.Kind == "document" && m.File is not null);
            var rendered = SettlementSummary.Render(posting.Summary!);
            var originalPath = Path.Combine(stage.Settings.DataPath, receipt.File!);
            using var owner = Client(host);
            var intact = await owner.GetFromJsonAsync<JsonElement>("/api/creditor-copy/preview");
            Assert.Equal(JsonValueKind.True, intact.GetProperty("preview").GetProperty("originalUntouched").ValueKind);

            // Tamper with the disposable synthetic original file only: the server indicator must flip.
            var tampered = await File.ReadAllBytesAsync(originalPath);
            tampered[^1] ^= 0x5A;
            await File.WriteAllBytesAsync(originalPath, tampered);
            using var response = await owner.GetAsync("/api/creditor-copy/preview");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            var preview = body.GetProperty("preview");
            Assert.Equal(JsonValueKind.False, preview.GetProperty("originalUntouched").ValueKind);
            var summary = preview.GetProperty("summary");
            Assert.Equal(CreditorPreviewSummaryKeys, summary.EnumerateObject().Select(x => x.Name).ToArray());
            Assert.Equal(rendered.Text(), string.Join("\n",
                CreditorPreviewSummaryKeys.Select(key => summary.GetProperty(key).GetString())));
            AssertPreviewPayloadSafe(body.GetRawText(), receipt);
        }

        // Empty state: a managed owner/manager with no verified postings gets a clean null preview.
        var emptySandbox = SummarySandbox();
        using var emptyDatabase = new StageTests.StageSandbox();
        var clock = PolicyClock();
        try
        {
            emptySandbox.Activate(emptyDatabase.Connection);
            var settings = LoadPolicySettings() with { SummaryRecipients = [Group12] };
            await File.WriteAllTextAsync(Environment.GetEnvironmentVariable("GOLDSETTLE_CONFIG")!,
                JsonSerializer.Serialize(settings, AllocationJson));
            using var host = emptySandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
                clock: clock, backgroundWorkers: false);
            using var owner = Client(host);
            using var response = await owner.GetAsync("/api/creditor-copy/preview");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(["preview"], body.EnumerateObject().Select(x => x.Name).ToArray());
            Assert.Equal(JsonValueKind.Null, body.GetProperty("preview").ValueKind);
            Assert.Equal("{\"preview\":null}", body.GetRawText());
            using var staffManager = CreditorPreviewClient(host, new string('d', 64));
            var managerEmpty = await staffManager.GetFromJsonAsync<JsonElement>("/api/creditor-copy/preview");
            Assert.Equal(JsonValueKind.Null, managerEmpty.GetProperty("preview").ValueKind);
            using var operatorClient = CreditorPreviewClient(host, new string('b', 64));
            Assert.Equal(HttpStatusCode.Forbidden, (await operatorClient.GetAsync("/api/creditor-copy/preview")).StatusCode);
        }
        finally
        {
            emptySandbox.Dispose();
        }
    }
}