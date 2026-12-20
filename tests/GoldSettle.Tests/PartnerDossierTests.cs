using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed partial class BaselineTests
{
    private const string DossierTracking = "00123456789012345678";
    private const string DossierOriginalA = "00000000000000000099";
    private const string DossierUnsafeText = " \t=HYPERLINK(\"quoted\",\"text\")";

    private static void SeedDossier(Sandbox sandbox, TestClock clock, bool app = true)
    {
        var original = new Originals(sandbox.DataPath).Store(1, ".png", [1, 2, 3]);
        MutateMatchStore(sandbox, state =>
        {
            var a = state.CustomerProfiles.FindIndex(profile => profile.KimiaCode == "21");
            state.CustomerProfiles[a] = state.CustomerProfiles[a] with { DisplayName = "مشتری آزمایشی پرونده" };
            state.Groups[state.Groups.FindIndex(group => group.ChatId == Group21)] =
                state.Groups.Single(group => group.ChatId == Group21) with { Title = "گروه مصنوعی یکتا" };
            var bankTime = new TimeOnly(17, 15);
            var payment = Guid.Parse("96000000-0000-0000-0000-000000000001");
            var plan = Guid.Parse("96000000-0000-0000-0000-000000000002");
            var approval = new SplitAudit(Guid.NewGuid(), "synthetic approval", "owner", clock.Now);
            var report = new SplitAudit(Guid.NewGuid(), "SYNTHETIC-EVIDENCE-NOT-EXPORTED", "operator", clock.Now.AddMinutes(1));
            state.Messages.Add(new(1, Group21, 100, CustomerSender, "21", "photo", "SYNTHETIC-RAW-NOT-EXPORTED",
                clock.Now, "live", "review", original.Name, original.Digest, Revision: 1, MediaState: "stored", StorageDigest: original.StorageDigest));
            state.Messages.Add(new(2, Group12, 101, CustomerSender, "12", "document", "second synthetic receipt",
                clock.Now.AddMinutes(1), "live", "review"));
            state.Orders.Add(new(1, "12", "21", Day, 123, 0, "SYNTHETIC-DESTINATION-NOT-EXPORTED",
                2, Group12, Group21, SendStatus: "confirmed", AllocationAmountIrr: 1231));
            var evidence = new PaymentEvidence(1, "s1", 1, 1, 1, new(0, 0, 1, 1), original.Digest, "synthetic-region", []);
            var split = new PaymentSplit([new(Guid.NewGuid(), 1, 100, 50, new(1, 100, 0, 0), "fixture", "owner", clock.Now)],
                new(approval, Guid.NewGuid(), new(Guid.NewGuid(), 50)), report);
            var identity = new PaymentIdentity(DossierUnsafeText, "PAYA", "tracking", DossierTracking, PolicyDay, bankTime, 150, 1, 1);
            var claim = new PaymentClaim(payment, 1, plan, 1, 1, "fixture", "pending_credited", "tracking", evidence, identity, clock.Now, Split: split);
            state.PaymentClaims.Add(claim);
            state.Postings.Add(new(payment, claim.OperationKey, 1, plan, 100, "21", "12", split.Approval!.OrdinaryId, "verified",
                DossierOriginalA, "0002", Delivery: new(Group12, 1, 1, "sent", [new(clock.Now, "sent")], 123, true)));
            state.Postings.Add(new(payment, claim.OperationKey + ":correction", 1, plan, 100, "21", "12", split.Approval.OrdinaryId,
                "verified", "0003", "0004", OriginalKey: claim.OperationKey));
            state.NonPaymentReports.Add(new(payment, report));
            state.TimingCases.Add(new("timing-unknown", 1, "s1", 1, 1,
                new("UnknownTime", null, null, null, clock.Now, null, null, null), null, 1, "synthetic", clock.Now));
            state.TimingCases.Add(new("timing-zero", 1, "s1", 1, 1,
                new("PostCloseExtra", PolicyDay, bankTime, null, clock.Now, null, null, null), 0, 1, "synthetic zero amount", clock.Now));
        });
        var configPath = Environment.GetEnvironmentVariable("GOLDSETTLE_CONFIG")!;
        var settings = JsonSerializer.Deserialize<PilotSettings>(File.ReadAllText(configPath), AllocationJson)!;
        var statePath = Path.Combine(sandbox.DataPath, "store.json");
        var snapshot = JsonSerializer.Deserialize<PilotState>(File.ReadAllText(statePath), AllocationJson)!;
        settings = (app ? AppSettings(settings, snapshot) : settings) with { DossierExportsEnabled = true };
        File.WriteAllText(configPath, JsonSerializer.Serialize(settings, AllocationJson));
        var fixture = Environment.GetEnvironmentVariable("GOLDSETTLE_S21_UI_FIXTURE");
        if (fixture is not null && app)
        {
            Directory.CreateDirectory(fixture);
            var dataPath = Path.Combine(fixture, "data");
            Directory.CreateDirectory(dataPath);
            foreach (var name in new[] { "store.json", "originals.key", original.Name })
                File.Copy(Path.Combine(sandbox.DataPath, name), Path.Combine(dataPath, name), overwrite: true);
            File.WriteAllText(Path.Combine(fixture, "fixture.json"), JsonSerializer.Serialize(
                settings with { DataPath = dataPath, Panel = new() { Port = 51958 } }, AllocationJson));
        }
    }

    [Fact]
    public async Task S21DossierActualHostScopesAndFormats()
    {
        using var sandbox = new Sandbox(additionalStaff: ReceiveOperators());
        var clock = PolicyClock();
        SeedDossier(sandbox, clock);
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), clock: clock);
        using var owner = Client(host);
        using var app = Client(host);
        app.DefaultRequestHeaders.Authorization = new("Bearer", AppToken("21"));
        using var staff = Client(host);
        staff.DefaultRequestHeaders.Authorization = new("Bearer", new string('b', 64));
        Assert.Equal(HttpStatusCode.OK, (await app.GetAsync("/api/customer-app/me")).StatusCode);
        var matches = await owner.GetFromJsonAsync<JsonElement>("/api/customers?tracking=" + DossierTracking);
        Assert.Equal(2, matches.GetProperty("total").GetInt32());
        var group = Uri.EscapeDataString("گروه مصنوعی یکتا");
        var search = await owner.GetFromJsonAsync<JsonElement>("/api/customers?tracking=" + DossierTracking + "&group=" + group);
        var selected = Assert.Single(search.GetProperty("items").EnumerateArray());
        var customer = selected.GetProperty("id").GetGuid();
        Assert.Equal("21", selected.GetProperty("kimiaCode").GetString());
        var name = await owner.GetFromJsonAsync<JsonElement>("/api/customers?search=" + Uri.EscapeDataString("مشتری آزمایشی پرونده"));
        Assert.Single(name.GetProperty("items").EnumerateArray());
        var path = $"/api/customers/{customer}/dossier";
        var first = await owner.GetFromJsonAsync<DossierPage>(path + "?section=trades&pageSize=1");
        var second = await owner.GetFromJsonAsync<DossierPage>(path + "?section=trades&pageSize=1&page=2");
        Assert.Equal(5, first!.Total);
        Assert.NotEqual(first.Items[0].Id, second!.Items[0].Id);

        var excluded = await owner.GetFromJsonAsync<DossierPage>(path + "?section=trades&from=2000-01-01&to=2000-01-02");
        Assert.Empty(excluded!.Items);
        var correctionRows = await owner.GetFromJsonAsync<DossierPage>(path + "?section=discrepancies&status=verified");
        Assert.Equal("correction", Assert.Single(correctionRows!.Items).Kind);

        var rows = (await owner.GetFromJsonAsync<DossierPage>(path + "?channel=" + Group21))!.Items;
        var payment = Assert.Single(rows, row => row.Kind == "payment");
        Assert.Equal("150", payment.AmountIrr);
        Assert.Equal("corrected", payment.CollectionStatus);
        Assert.Equal(DossierTracking, payment.Tracking);
        Assert.Equal(payment.Id, Assert.Single(rows, row => row.Kind == "ordinary").ParentId);
        Assert.Equal("50", Assert.Single(rows, row => row.Kind == "surplus").AmountIrr);
        var posting = Assert.Single(rows, row => row.Kind == "posting");
        var correction = Assert.Single(rows, row => row.Kind == "correction");
        Assert.Equal(posting.Id, correction.ParentId);
        Assert.Equal(DossierOriginalA, posting.RefA);
        Assert.Equal("0003", correction.RefA);
        Assert.Equal(payment.Id, Assert.Single(rows, row => row.Kind == "non_payment").PaymentId);
        Assert.Equal("unknown", Assert.Single(rows, row => row.Id == "timing-unknown").AmountState);
        Assert.Equal("0", Assert.Single(rows, row => row.Id == "timing-zero").AmountIrr);
        var receipt = Assert.Single(rows, row => row.Kind == "receipt");
        Assert.Equal("unrecorded", receipt.AmountState);
        Assert.Equal(receipt.Id, payment.EvidenceId);
        Assert.Null(payment.DeliveryId);
        var otherId = matches.GetProperty("items").EnumerateArray().Single(row => row.GetProperty("id").GetGuid() != customer).GetProperty("id").GetGuid();
        var otherPath = $"/api/customers/{otherId}/dossier";
        var other = (await owner.GetFromJsonAsync<DossierPage>(otherPath))!.Items;
        var delivery = Assert.Single(other, row => row.Kind == "summary");
        var otherPayment = Assert.Single(other, row => row.Kind == "payment");
        Assert.Equal(delivery.Id, otherPayment.DeliveryId);
        Assert.Null(otherPayment.EvidenceId);
        Assert.Equal(true, delivery.FollowUp);

        foreach (var client in new[] { app, staff })
        foreach (var deniedPath in new[] { "/api/customers", path, path + "/export?format=xlsx", receipt.EvidenceUrl! })
        {
            using var denied = await client.GetAsync(deniedPath);
            Assert.Equal(client == app ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.Null(denied.Content.Headers.ContentDisposition);
        }
        using (var denied = await owner.GetAsync(path + "/export?format=xlsx&channel=" + Group12))
        {
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.Null(denied.Content.Headers.ContentDisposition);
        }
        using (var allowed = await owner.GetAsync(receipt.EvidenceUrl))
        {
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
            var bytes = await allowed.Content.ReadAsByteArrayAsync();
            Assert.Equal(new byte[] { 1, 2, 3 }, bytes);
        }
        using (var wrong = await owner.GetAsync(receipt.EvidenceUrl!.Replace(customer.ToString(), otherId.ToString())))
            Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        clock.Now = clock.Now.AddMinutes(5);
        using (var expired = await owner.GetAsync(receipt.EvidenceUrl))
        {
            Assert.Equal(HttpStatusCode.Forbidden, expired.StatusCode);
            Assert.Null(expired.Content.Headers.ContentDisposition);
        }
        var fresh = Assert.Single((await owner.GetFromJsonAsync<DossierPage>(path + "?section=receipts"))!.Items);
        var pilot = host.Services.GetRequiredService<Pilot>();
        pilot.Revoke(OwnerAccount, Group21);
        Assert.NotNull(pilot.BindPrivate(Owner, pilot.LinkCode(OwnerAccount, "21", Group21)));
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync(fresh.EvidenceUrl)).StatusCode);
        Assert.Empty((await owner.GetFromJsonAsync<DossierPage>(path + "?section=receipts"))!.Items);
        Assert.Empty(telegram.Sent);
    }

    [Fact]
    public async Task S21ExportRoundTripAndCutoverPreservePosts()
    {
        using var sandbox = new Sandbox(additionalStaff: ReceiveOperators());
        var clock = PolicyClock();
        SeedDossier(sandbox, clock);
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel(), clock: clock);
        using var owner = Client(host);
        var pilot = host.Services.GetRequiredService<Pilot>();
        var before = pilot.Snapshot();
        var customer = before.CustomerProfiles.Single(profile => profile.KimiaCode == "21");
        var path = $"/api/customers/{customer.Id}/dossier/export?format=";
        foreach (var format in new[] { "json", "csv", "xlsx" })
        {
            using var result = await owner.GetAsync(path + format);
            Assert.Equal(HttpStatusCode.OK, result.StatusCode);
            Assert.Equal("partner-dossier." + format, result.Content.Headers.ContentDisposition!.FileName);
            Assert.Equal("no-store", result.Headers.CacheControl!.ToString());
            var bytes = await result.Content.ReadAsByteArrayAsync();
            if (format == "xlsx")
            {
                using var package = new ZipArchive(new MemoryStream(bytes));
                var sheet = XDocument.Load(package.GetEntry("xl/worksheets/dossier.xml")!.Open());
                XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                var cells = sheet.Descendants(ns + "c").ToArray();
                Assert.All(cells, cell => Assert.Equal("inlineStr", (string?)cell.Attribute("t")));
                Assert.Contains(cells, cell => cell.Value == DossierTracking);
                Assert.Contains(cells, cell => cell.Value == DossierOriginalA);
                Assert.Contains(cells, cell => cell.Value == DossierUnsafeText);
                Assert.Empty(sheet.Descendants(ns + "f"));
                if (Environment.GetEnvironmentVariable("GOLDSETTLE_S21_XLSX") is { } workbook)
                    File.WriteAllBytes(workbook, bytes);
            }
            else
            {
                var text = Encoding.UTF8.GetString(bytes);
                Assert.DoesNotContain("SYNTHETIC-", text);
                Assert.DoesNotContain("evidenceUrl", text);
                if (format == "csv")
                {
                    Assert.Contains("\"" + DossierTracking + "\"", text);
                    Assert.Contains("\"" + DossierOriginalA + "\"", text);
                    Assert.Contains("\"' \t=HYPERLINK(\"\"quoted\"\",\"\"text\"\")\"", text);
                }
                else
                {
                    using var json = JsonDocument.Parse(bytes);
                    var rows = json.RootElement.GetProperty("items").EnumerateArray().ToArray();
                    Assert.Equal(DossierTracking, rows.Single(r => r.GetProperty("kind").GetString() == "payment").GetProperty("tracking").GetString());
                    Assert.Equal("0", rows.Single(r => r.GetProperty("id").GetString() == "timing-zero").GetProperty("amountIrr").GetString());
                    Assert.Equal(JsonValueKind.Null, rows.Single(r => r.GetProperty("id").GetString() == "timing-unknown").GetProperty("amountIrr").ValueKind);
                    Assert.Equal("unrecorded", rows.Single(r => r.GetProperty("kind").GetString() == "receipt").GetProperty("amountState").GetString());
                }
            }
        }
        Assert.Throws<ScopeDenied>(() => pilot.ExportDossier(OwnerAccount, customer.Id, new(), "xlsx", enabled: false));
        var after = pilot.Snapshot();
        Assert.Equal(JsonSerializer.Serialize(before.Postings), JsonSerializer.Serialize(after.Postings));
        Assert.Equal(JsonSerializer.Serialize(before.Orders), JsonSerializer.Serialize(after.Orders));
        Assert.Equal(3, after.Activity.Count(activity => activity.Kind == "dossier_export"));
        Assert.Single(after.Activity, activity => activity.Kind == "dossier_export_denied");
        Assert.DoesNotContain("dossier_export", (await State(owner)).GetRawText());
    }

    [Fact]
    public async Task S21EvidenceRequiresExactPrivateApproval()
    {
        using var sandbox = new Sandbox(additionalStaff: ReceiveOperators());
        var clock = PolicyClock();
        SeedDossier(sandbox, clock, app: false);
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        var customers = await owner.GetFromJsonAsync<JsonElement>("/api/customers?search=21");
        var customer = Assert.Single(customers.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid();
        var path = $"/api/customers/{customer}/dossier?section=receipts";
        var firstLink = Assert.Single((await owner.GetFromJsonAsync<DossierPage>(path))!.Items).EvidenceUrl!;
        var secondLink = Assert.Single((await owner.GetFromJsonAsync<DossierPage>(path))!.Items).EvidenceUrl!;
        var approval = await CMApprovalStart(owner, firstLink, "", HttpMethod.Get);
        using (var pending = await CMApprovalRequest(owner, firstLink, "", approval.Id, HttpMethod.Get))
            Assert.Equal(HttpStatusCode.Forbidden, pending.StatusCode);
        await CMApprovalConfirm(owner, telegram, approval, 1);
        using (var wrong = await CMApprovalRequest(owner, secondLink, "", approval.Id, HttpMethod.Get))
        {
            Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
            Assert.Null(wrong.Content.Headers.ContentDisposition);
        }
        using (var correct = await CMApprovalRequest(owner, firstLink, "", approval.Id, HttpMethod.Get))
            Assert.Equal(HttpStatusCode.OK, correct.StatusCode);
        using (var replay = await CMApprovalRequest(owner, firstLink, "", approval.Id, HttpMethod.Get))
            Assert.Equal(HttpStatusCode.Forbidden, replay.StatusCode);
    }

    [StageFact]
    public async Task S21PostgresAuditSurvivesRestartWithFinancialSnapshotUnchanged()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var database = new StageTests.StageSandbox();
        sandbox.Activate(database.Connection);
        using var fake = InstructionBalances(sandbox, clock);
        var settings = PostingSettings() with { StoreConnection = database.Connection, ActivateStagedStore = true };
        Guid profile;
        string originalRef;
        using (var pilot = new Pilot(settings, clock, fake, fake))
        {
            await MatchInstruction(pilot, clock, 920, 711);
            var paymentId = PostingId(MatchForPosting(pilot, await MatchReceipt(pilot, 971, 711, 1)));
            await pilot.ProcessPosting(paymentId, default);
            await pilot.ProcessPosting(paymentId, default);
            var before = pilot.Snapshot();
            profile = before.CustomerProfiles.Single(row => row.KimiaCode == "21").Id;
            originalRef = Assert.Single(before.Postings).RefA!;
            Assert.NotEmpty(originalRef);
            var page = pilot.ReadDossier(OwnerAccount, profile, new(), new());
            Assert.Equal(originalRef, Assert.Single(page.Items, row => row.Kind == "posting").RefA);
            pilot.ExportDossier(OwnerAccount, profile, new(), "json", enabled: true);
        }
        using var restarted = new Pilot(settings with { DossierExportsEnabled = false }, clock, fake, fake);
        var after = restarted.Snapshot();
        Assert.Equal(originalRef, Assert.Single(after.Postings).RefA);
        Assert.Single(after.PaymentClaims);
        Assert.Equal(100, Assert.Single(after.Orders).StoredPaidIrr);
        Assert.Single(PostedPairs(fake));
        Assert.Single(after.Activity, activity => activity.Kind == "dossier_view" && activity.Outcome.Contains(profile.ToString()));
        Assert.Single(after.Activity, activity => activity.Kind == "dossier_export" && activity.Outcome.Contains(profile.ToString()));
        Assert.Throws<ScopeDenied>(() => restarted.ExportDossier(OwnerAccount, profile, new(), "xlsx", enabled: false));
        Assert.Contains(restarted.ReadDossier(OwnerAccount, profile, new(), new()).Items, row => row.RefA == originalRef);
    }
}
