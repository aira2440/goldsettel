using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

public sealed partial class BaselineTests
{
    private const string IbanOne = "IR119870000000000000000007";
    private const string IbanTwo = "IR819870000000000000000008";
    private const string SyntheticBank = "بانک نمونه";
    private const string SyntheticOwner = "صاحب آزمایشی مستقل";
    private static readonly Dictionary<string, string> ReceiveBankFixture = new()
    {
        ["iban:987"] = SyntheticBank,
        ["card:000001"] = SyntheticBank
    };

    [Theory]
    [InlineData("iban", "ir۱١ ۹۸۷۰-۰۰۰۰۰۰۰۰۰۰۰۰۰۰۰۰۰۷", IbanOne, true)]
    [InlineData("iban", "IR129870000000000000000007", "IR129870000000000000000007", false)]
    [InlineData("iban", "IR11987000000000000000000?", "IR11987000000000000000000?", false)]
    [InlineData("card", "٠٠٠٠-۰۱۲۳-۴۵۶۷-۸۹۰۳", "0000012345678903", true)]
    [InlineData("card", "0000012345678904", "0000012345678904", false)]
    public void S12AccountStructurePreservesDigits(string kind, string raw, string normalized, bool complete) =>
        Assert.Equal((normalized, complete), AccountFormat.Parse(kind, raw));

    [Fact]
    public async Task S12RequestsSeparateDayIdentityApprovalAndIdempotentIncrease()
    {
        using var sandbox = new Sandbox(additionalStaff: ReceiveOperators(), receiveApprovals: true);
        var settings = PilotSettings.Load(AppContext.BaseDirectory);
        var editors = ReceiveOperators();
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) };
        using (var pilot = new Pilot(settings, clock))
        {
            pilot.Allow(OwnerAccount, Group12, editors[0].TelegramId, StaffRole.Operator);
            pilot.Allow(OwnerAccount, Group21, editors[1].TelegramId, StaffRole.Operator);
            var first = ReceiveSourceFixture(pilot, 920, clock.Now);
            var second = ReceiveSourceFixture(pilot, 921, clock.Now.AddDays(1));
            var partial = ReceiveSourceFixture(pilot, 922, clock.Now.AddDays(1));
            var mismatch = ReceiveSourceFixture(pilot, 923, clock.Now);
            var unknown = ReceiveSourceFixture(pilot, 924, clock.Now);
            pilot.CreateReceiveRequest(editors[0], Draft(first.Id));
            pilot.CreateReceiveRequest(editors[0], Draft(second.Id) with { Due = "۲۰۲۶-۰۱-۱۶" });
            pilot.CreateReceiveRequest(editors[0], Draft(partial.Id, IbanOne[..^2]));
            pilot.CreateReceiveRequest(editors[0], Draft(mismatch.Id) with { Bank = "نام بانک دیگر" });
            pilot.CreateReceiveRequest(editors[0], Draft(unknown.Id, "IR829860000000000000000007"));
            Assert.Throws<ReceiveConflict>(() => pilot.CreateReceiveRequest(editors[0], Draft(first.Id)));
            var requests = pilot.Snapshot().ReceiveRequests;
            Assert.Equal(5, requests.Count);
            Assert.Equal(new DateOnly(2026, 1, 16), requests[1].Revisions[0].Due);
            Assert.Equal(new DateOnly(2026, 1, 15), requests[0].Revisions[0].Due);
            Assert.Equal("12", requests[0].IntroducingCustomer);
            Assert.Equal(SyntheticOwner, requests[0].Accounts[0].ActualOwner);
            Assert.Equal("••••0007", requests[0].Accounts[0].Mask);
            Assert.False(requests[2].Accounts[0].Complete);
            Assert.Null(requests[4].Accounts[0].Bank);
            Assert.Equal("draft", requests[0].Status);
            Assert.Empty(requests[0].Approvals);
            Assert.Throws<ScopeDenied>(() => pilot.ChangeReceiveRequest(editors[0], 1, Approve(1)));
            Assert.Throws<ScopeDenied>(() => pilot.ChangeReceiveRequest(editors[1], 1, Approve(1)));
            Assert.Throws<PilotException>(() => pilot.ChangeReceiveRequest(OwnerAccount, 1, Approve(1) with { BankOwner = "نام دیگر" }));
            Assert.Throws<PilotException>(() => pilot.ChangeReceiveRequest(OwnerAccount, 1, Approve(1) with { BankIdentifier = IbanTwo }));
            foreach (var id in new[] { 3, 4, 5 })
                Assert.Throws<PilotException>(() => pilot.ChangeReceiveRequest(OwnerAccount, id, Approve(1)));
            pilot.ChangeReceiveRequest(OwnerAccount, 1, Approve(1));
            var increase = new ReceiveChange("increase", 2, DeltaIrr: "٠٢٥", Key: "0004", Evidence: "مدرک افزایش مصنوعی");
            await Task.WhenAll(Task.Run(() => pilot.ChangeReceiveRequest(editors[0], 1, increase)),
                               Task.Run(() => pilot.ChangeReceiveRequest(editors[0], 1, increase)));
            Assert.Throws<ReceiveConflict>(() => pilot.ChangeReceiveRequest(editors[0], 1, increase with { DeltaIrr = "26" }));
            Assert.Throws<ReceiveConflict>(() => pilot.ChangeReceiveRequest(editors[0], 1, increase with { Evidence = "مدرک دیگر" }));
            Assert.Empty(pilot.Snapshot().Orders);
            Assert.Empty(pilot.Snapshot().Entries);
        }
        using var restarted = new Pilot(settings);
        var recovered = restarted.Snapshot().ReceiveRequests[0];
        Assert.Equal(1_025L, recovered.Revisions[^1].TotalIrr);
        Assert.Equal("۰۰۱۰۰", recovered.Revisions[0].FieldInputs["amount"].Raw);
        Assert.Equal("فرم مبلغ آزمایشی", recovered.Revisions[0].FieldInputs["amount"].Source);
        Assert.Equal(3, recovered.Revisions.Length);
        Assert.Equal("0004", recovered.Revisions[^1].OperationKey);
        Assert.Equal("approved", recovered.Status);
        Assert.Equal("101", Assert.Single(recovered.Approvals).Actor);
        var account = JsonSerializer.Deserialize<AccountIdentifierEvidence>(restarted.Originals.Open(
            Convert.FromBase64String(recovered.Accounts[0].IdentifierEvidence)));
        Assert.Equal(IbanOne, account!.Normalized);
        Assert.DoesNotContain(IbanOne, File.ReadAllText(Path.Combine(sandbox.DataPath, "store.json")));
        Assert.Equal(5, restarted.ReceiveRequestsFor(editors[0]).Length);
        Assert.Empty(restarted.ReceiveRequestsFor(editors[1]));
        Assert.Empty(restarted.Snapshot().Orders);
    }

    [Fact]
    public async Task S12VersionChangesFreezeQueuedOrdersAndTrackPreviousRecipients()
    {
        using var sandbox = new Sandbox(additionalStaff: ReceiveOperators(), receiveApprovals: true);
        var editors = ReceiveOperators();
        var settings = PilotSettings.Load(AppContext.BaseDirectory);
        using (var pilot = new Pilot(settings))
        {
            pilot.Allow(OwnerAccount, Group12, editors[0].TelegramId, StaffRole.Operator);
            var source = ReceiveSourceFixture(pilot, 930, DateTimeOffset.FromUnixTimeSeconds(Sent));
            pilot.CreateReceiveRequest(editors[0], Draft(source.Id));
            pilot.ChangeReceiveRequest(OwnerAccount, 1, Approve(1));
            LegacyOrderFixture.Add(pilot, new(1, "12", "21", Day, 10, 0, IbanOne, source.Id, Group12, Group21,
                TelegramMessage: 901, SendStatus: "sent", ReceiveRequestId: 1, AccountVersion: 1));
            LegacyOrderFixture.Add(pilot, new(2, "12", "21", Day, 10, 0, IbanOne, source.Id, Group12, Group21,
                ReceiveRequestId: 1, AccountVersion: 1));
            LegacyOrderFixture.Add(pilot, new(3, "12", "21", Day, 10, 0, IbanOne, source.Id, Group12, Group21,
                SendStatus: "sending", ReceiveRequestId: 1, AccountVersion: 1));
            pilot.ChangeReceiveRequest(editors[0], 1, new("destination", 2, Kind: "iban", Identifier: IbanTwo,
                ActualOwner: SyntheticOwner, OwnerSource: "مدرک جدید", IdentifierSource: "مدرک جدید", Bank: SyntheticBank));
            Assert.Throws<PilotException>(() => pilot.QueueInstruction(BaselineTests.OwnerAccount, 2));
            pilot.OrderSent(3, 902, "sent");
            Assert.Throws<ScopeDenied>(() => pilot.ChangeReceiveRequest(editors[0], 1, Approve(3, IbanTwo)));
            pilot.ChangeReceiveRequest(OwnerAccount, 1, Approve(3, IbanTwo));
            Assert.Throws<PilotException>(() => pilot.QueueInstruction(BaselineTests.OwnerAccount, 2));
            var request = Assert.Single(pilot.Snapshot().ReceiveRequests);
            Assert.Equal(new[] { "••••0007", "••••0008" }, request.Accounts.Select(account => account.Mask));
            Assert.Equal(new[] { 901L, 902L }, request.Notifications.Select(notice => notice.TelegramMessage!.Value));
            Assert.All(request.Notifications, notice => Assert.Equal(StoreUnits.Id(Group21), notice.Recipient));
            Assert.All(request.Notifications, notice => Assert.Equal(1, notice.AccountVersion));
            LegacyOrderFixture.Add(pilot, new(4, "12", "21", Day, 10, 0, "DEMO-0007", source.Id, Group12, Group21));
            Assert.True(pilot.MarkEdited(Group12, source.MessageId, CustomerSender, 950, "نسخهٔ تغییر مصنوعی"));
            Assert.Throws<PilotException>(() => pilot.QueueInstruction(BaselineTests.OwnerAccount, 4));
            Assert.True(pilot.Snapshot().Orders[0].NotificationReviewPending);
            Assert.False(pilot.Snapshot().Orders[3].NotificationReviewPending);
            Assert.Equal("frozen", Assert.Single(pilot.Snapshot().ReceiveRequests).Status);
            pilot.ChangeReceiveRequest(OwnerAccount, 1, new("freeze", 4, Reason: "انصراف آزمایشی"));
            Assert.Equal("cancelled", Assert.Single(pilot.Snapshot().ReceiveRequests).Status);
        }
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel());
        using var client = Client(host);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/order/2/send", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/order/4/send", new { })).StatusCode);
        var snapshot = (await State(client)).GetProperty("state");
        Assert.All(snapshot.GetProperty("orders").EnumerateArray().Take(3),
            order => Assert.Equal("••••0007", order.GetProperty("destination").GetString()));
        Assert.Empty(telegram.Sent);
    }

    [Fact]
    public async Task S12LegacyDraftAndSensitiveApiGuardRespectReviewClaims()
    {
        using var sandbox = new Sandbox(additionalStaff: ReceiveOperators(), reviewPolicy: new(true, 60, new() { [Owner] = 2 }),
            receiveApprovals: false);
        var settings = PilotSettings.Load(AppContext.BaseDirectory);
        int accountId, receiptId;
        using (var pilot = new Pilot(settings))
        {
            pilot.Allow(OwnerAccount, Group12, ReceiveOperators()[0].TelegramId, StaffRole.Operator);
            var account = ReceiveSourceFixture(pilot, 940, DateTimeOffset.FromUnixTimeSeconds(Sent));
            accountId = account.Id;
            pilot.CreateReceiveRequest(ReceiveOperators()[0], Draft(accountId));
            Assert.Throws<ScopeDenied>(() => pilot.ChangeReceiveRequest(OwnerAccount, 1, Approve(1)));
            pilot.Analyse(accountId, "receipt", "synthetic", null, null, null);
            var claim = Assert.Single(pilot.Queue(OwnerAccount, new(null, null, null, null, null, null)));
            pilot.ChangeReview(OwnerAccount, accountId, new(claim.SlipId, claim.Version, "claim"));
            Assert.Throws<ReceiveConflict>(() => pilot.ChangeReceiveRequest(ReceiveOperators()[0], 1,
                new("increase", 1, DeltaIrr: "25", Key: "0001", Evidence: "مدرک مصنوعی")));
            var row = ReceiveSourceFixture(pilot, 941, DateTimeOffset.FromUnixTimeSeconds(Sent));
            receiptId = row.Id;
            pilot.Analyse(receiptId, "receipt", "synthetic", null, null, null);
            Assert.Throws<PilotException>(() => pilot.SaveLegacyDraft(OwnerAccount, new(receiptId, Day, 20, "DEMO-0007")));
        }
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel(), approve: false);
        using var client = Client(host);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/receive-requests", Draft(accountId))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/receive-requests/1", Approve(1))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/order", new OrderInput(receiptId, Day, 20, "DEMO-0007"))).StatusCode);
        var view = (await State(client)).GetProperty("state");
        Assert.Single(view.GetProperty("receiveRequests").EnumerateArray());
        Assert.Empty(view.GetProperty("orders").EnumerateArray());
        Assert.Empty(view.GetProperty("entries").EnumerateArray());
    }

    private static StaffAccount[] ReceiveOperators() =>
        [Account(102, StaffRole.Operator, new string('b', 64)), Account(103, StaffRole.Operator, new string('c', 64))];

    private static Incoming ReceiveSourceFixture(Pilot pilot, long message, DateTimeOffset time)
    {
        var row = pilot.AddIncoming(Group12, message, CustomerSender, "text", "معرفی مصنوعی", time, null, null, "", null)!;
        pilot.Analyse(row.Id, "account", "synthetic", null, null, null);
        return row;
    }

    private static ReceiveDraft Draft(int message, string identifier = IbanOne) => new(message, 0, "iban", identifier, SyntheticOwner,
        "نام اعلام‌شده", "معرفی حساب", "۰۰۱۰۰", "toman", Day, true, "20", "90", 4, "روش نمونه", "فرم آزمایشی", SyntheticBank,
        new Dictionary<string, string> { ["amount"] = "فرم مبلغ آزمایشی" });

    private static ReceiveChange Approve(int version, string identifier = IbanOne) => new("approve", version, BankIdentifier: identifier,
        BankOwner: SyntheticOwner, Evidence: "مدرک آزمایشی بانک");
}
