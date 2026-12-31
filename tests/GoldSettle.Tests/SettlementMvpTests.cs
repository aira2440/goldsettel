using Xunit;
using System.Text.Json;

public sealed partial class BaselineTests
{
    [Theory]
    [InlineData("before")]
    [InlineData("submitted")]
    [InlineData("verified")]
    [InlineData("confirmed")]
    [InlineData("successful")]
    public async Task S18BReportLifecycle(string stage)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var fake = InstructionBalances(sandbox, clock);
        const long total = 800 * MillionToman;
        fake.SetCashBalance("21", PolicyDay, total, []);
        using var pilot = new Pilot(PostingSettings(), clock, fake, fake);
        await PostingInstruction(pilot, clock, total);
        var op = ReceiveOperators()[0];
        pilot.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);
        var id = PostingId(MatchForPosting(pilot, await MatchReceipt(pilot, 971, 711, 1, amount: 300 * MillionToman, status:stage == "successful" ? "success" : "pending")));
        if (stage != "before") await pilot.ProcessPosting(id, default);
        if (stage is "verified" or "confirmed" or "successful")
        {
            await pilot.ProcessPosting(id, default);
            Assert.Equal(500 * MillionToman, total - pilot.Snapshot().Orders.Single().StoredPaidIrr);
        }
        if (stage == "confirmed")
            Assert.Equal(id, PostingId(MatchForPosting(pilot, await MatchReceipt(pilot, 972, 711, 1, amount: 300 * MillionToman, status:"success"))));
        S25Evidence("before_non_payment", pilot, fake);
        var input = new NonPaymentInput(Guid.NewGuid(), "unpaid", pilot.Snapshot().PaymentClaims.Single().ReviewVersion, "case-111");
        Assert.Throws<ReviewConflict>(() => pilot.ReportNonPayment(op, id, input with { ExpectedVersion = 0 }));
        Assert.Throws<PilotException>(() => pilot.ReportNonPayment(op, id, input with { Evidence = " " }));
        Assert.Equal("reported_unpaid", pilot.ReportNonPayment(op, id, input).CollectionStatus);
        for (int i = 0; i < 5; i++) await pilot.ProcessPostingQueue(default);
        var replay = pilot.ReportNonPayment(op, id, input);
        var snapshot = pilot.Snapshot();
        Assert.Single(snapshot.NonPaymentReports);
        Assert.Null(pilot.PostingSummaryFor(id, Group12));
        Assert.Equal(stage == "before" ? 0 : stage is "confirmed" or "successful" ? 1 : 2, PostedPairs(fake).Length);
        Assert.Equal((stage is "confirmed" or "successful" ? 500 : 800) * MillionToman, total - snapshot.Orders.Single().StoredPaidIrr);
        if (stage is "confirmed" or "successful") Assert.Equal("correctiveReview", replay.CorrectionState);
        else if (stage != "before") Assert.Equal("corrected", replay.CollectionStatus);
        S25Evidence("after_non_payment_replay", pilot, fake);
    }

    [Theory]
    [InlineData("retry")]
    [InlineData("reverse")]
    [InlineData("revoked")]
    [InlineData("unknown")]
    [InlineData("reported")]
    public async Task S19TwoGroupDemo(string scenario)
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var fake = InstructionBalances(sandbox, clock);
        var reverse = scenario == "reverse";
        var receiver = reverse ? Group21 : Group12;
        var payer = reverse ? Group12 : Group21;
        var settings = PostingSettings() with {
            SummaryRecipients = [receiver],
            PaymentMatching = MatchPolicy with { Rules = [new("Test A","PAYA","transfer","v2","tracking","tracking","[0-9]{6}")] }
        };
        using var pilot = new Pilot(settings, clock, fake, fake);
        var op = ReceiveOperators()[0];
        pilot.Allow(OwnerAccount, payer, op.TelegramId, StaffRole.Operator);
        if (reverse)
        {
            fake.SetCashBalance("12", PolicyDay, 3 * InstructionAmount);
            pilot.Allow(OwnerAccount, receiver, op.TelegramId, StaffRole.Operator);
            var row = pilot.AddIncoming(receiver, 920, CustomerSender, "text", "معرفی مصنوعی", clock.Now, null, null, "", null)!;
            pilot.Analyse(row.Id, "account", "synthetic", null, null, null);
            pilot.CreateReceiveRequest(op, Draft(row.Id) with { Amount = InstructionAmount.ToString(), Unit = "irr",
                Minimum = null, Maximum = null, Count = null, Method = null });
            pilot.ChangeReceiveRequest(OwnerAccount, 1, Approve(1));
            // D02A: approved criteria settings are required before an allocation preview.
            EnsureAllocationCriteria(pilot);
            var plan = AllocationView(await pilot.ProposeAllocations(OwnerAccount, 1, new(), default));
            await pilot.ReserveAllocations(OwnerAccount, 1, ReservationInput(plan), default);
            pilot.QueueInstruction(OwnerAccount, 1);
            Assert.True(await pilot.DispatchNextInstruction((chat, _, _) => { Assert.Equal(payer, chat); return Task.FromResult(711L); }, default));
        }
        else await MatchInstruction(pilot, clock, 920, 711);
        foreach (var chat in new[] { payer, receiver })
            Assert.NotNull(pilot.AddIncoming(chat, 970, CustomerSender, "text", "synthetic", clock.Now,
                null, null, "", null, title: "Identical display title"));
        Assert.Equal(2, pilot.Snapshot().Groups.Count(group => group.Title == "Identical display title"));
        var id = PostingId(MatchForPosting(pilot, await MatchReceipt(pilot, 971, 711, 1, tracking:"001234", payerChat:payer)));
        var calls = new List<string>();
        Task<long> Send(long chat, string text, CancellationToken ct)
        {
            Assert.Equal(receiver, chat);
            calls.Add(text);
            if (scenario == "unknown") throw new TimeoutException("private diagnostic");
            if (calls.Count == 1 && scenario != "reverse") throw new TelegramFailure("private diagnostic", true);
            return Task.FromResult(123L);
        }
        await pilot.ProcessPosting(id, default);
        Assert.False(await pilot.DispatchSummary(Send, default));
        await pilot.ProcessPosting(id, default);
        var before = pilot.Snapshot().Postings.Single();
        S25Evidence("before_summary_delivery", pilot, fake);
        var report = new NonPaymentInput(Guid.NewGuid(),"reason",before.Delivery!.Version,"bank case");
        if (scenario == "reported") pilot.ReportNonPayment(op,id,report);
        await pilot.DispatchSummary(Send, default);
        if (scenario == "revoked") pilot.Revoke(OwnerAccount, receiver);
        clock.Now = clock.Now.AddMinutes(1);
        await Task.WhenAll(Enumerable.Range(0,5).Select(_ => pilot.DispatchSummary(Send, default)));
        var snapshot = pilot.Snapshot();
        var after = snapshot.Postings.Single(p => p.OriginalKey == null);
        Assert.Equal(before, after with { Delivery = before.Delivery });
        Assert.Equal(100, snapshot.Orders.Single().StoredPaidIrr);
        Assert.Single(PostedPairs(fake));
        Assert.Equal(scenario switch { "reported" => 0, "retry" => 2, _ => 1 }, calls.Count);
        Assert.Equal(scenario switch { "reported" or "revoked" => "held", "unknown" => "unknown", _ => "sent" }, after.Delivery!.State);
        var dto = SettlementSummary.Render(before.Summary!);
        Assert.Equal(new[]{"InstructionId","Amount","BankTime","Status","Bank","Tracking"},
            JsonSerializer.SerializeToElement(dto).EnumerateObject().Select(x=>x.Name));
        Assert.All(calls, text => {
            Assert.Equal(dto.Text(), text);
            Assert.Equal(6, text.Split('\n').Length);
            Assert.EndsWith("001234", text);
            Assert.Contains("100 ریال", text);
            Assert.DoesNotContain(SyntheticOwner,text);
            Assert.DoesNotContain(IbanOne,text);
        });
        Assert.DoesNotContain("private diagnostic", JsonSerializer.Serialize(snapshot));
        S25Evidence("after_summary_delivery", pilot, fake);
        if (scenario == "retry")
        {
            pilot.ReportNonPayment(op,id,report);
            Assert.True(pilot.Snapshot().Postings.First().Delivery!.FollowUp);
        }
    }

    [Fact]
    public async Task S18BPrivateApprovalBindsOperatorAndExactReport()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var fake = InstructionBalances(sandbox, clock);
        var op = ReceiveOperators()[0];
        Guid id;
        long version;
        using (var seed = new Pilot(PostingSettings(), clock, fake, fake))
        {
            await MatchInstruction(seed, clock, 920, 711);
            seed.Allow(OwnerAccount, Group21, op.TelegramId, StaffRole.Operator);
            id = PostingId(MatchForPosting(seed, await MatchReceipt(seed, 971, 711, 1)));
            await seed.ProcessPosting(id,default);
            await seed.ProcessPosting(id,default);
            version = seed.Snapshot().PaymentClaims.Single().ReviewVersion;
        }
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram,new FakeModel(),approve:false,clock:clock);
        using var owner = Client(host);
        using var client = Client(host);
        client.DefaultRequestHeaders.Authorization = new("Bearer", new string('b',64));
        var path = $"/api/payments/{id}/non-payment";
        var body = JsonSerializer.Serialize(new { key = Guid.NewGuid(), expectedVersion = version, reason = "unpaid", evidence = "case-111" });
        var challenge = await CMApprovalStart(client,path,body);
        telegram.Enqueue(Update(1, Owner, 10001, challenge.Command, "private", Owner));
        await CMWaitOffset(owner,telegram,1);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden,(await CMApprovalRequest(client,path,body,challenge.Id)).StatusCode);
        telegram.Enqueue(Update(2, op.TelegramId, 10002, challenge.Command, "private", op.TelegramId));
        await CMWaitOffset(owner,telegram,2);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden,(await CMApprovalRequest(client,path,body+" ",challenge.Id)).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.OK,(await CMApprovalRequest(client,path,body,challenge.Id)).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden,(await CMApprovalRequest(client,path,body,challenge.Id)).StatusCode);
    }
}
