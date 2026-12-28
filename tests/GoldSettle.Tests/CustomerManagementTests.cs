using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed partial class BaselineTests
{
    [Theory]
    [InlineData("12", "-5342202118")]
    [InlineData("۱۲", "−۵۳۴۲۲۰۲۱۱۸")]
    [InlineData("٢١", "\u200f−٥١٥١٣١٩٣٩٢\u200e ")]
    public async Task CM_LinkTransportAcceptsCanonicalAndLocalizedIdentifiers(string customer, string chatId)
    {
        using var sandbox = new Sandbox();
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel(), approve: false);
        using var client = Client(host);
        // C11M/Q-36 reconciliation: the default fixture binds customers 12 and 21; explicit disconnect frees the slot.
        var pilot = host.Services.GetRequiredService<Pilot>();
        pilot.Revoke(OwnerAccount, Group12);
        pilot.Revoke(OwnerAccount, Group21);
        var response = await client.PostAsJsonAsync("/api/link", new { customer, chatId });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()));
    }
}

public sealed partial class BaselineTests
{
    private static CustomerDraft CMDraft(string code, string type = "Individual", Guid? key = null) =>
        new(code, type, "نام آزمایشی", "نمونه", type == "Organization" ? "شرکت آزمایشی" : null,
            null, "۰۹۱۲۳۴۵۶۷۸۹", "۹۰۰۷", null, Key: key);
    private static async Task<JsonElement> CMRead(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task CM_CreateSearchEditDuplicateAndRuntimeOnboarding()
    {
        using var sandbox = new Sandbox(additionalStaff: [Account(444, StaffRole.Operator, new string('b', 64))]);
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel(), approve: false);
        using var client = Client(host);
        var key = Guid.NewGuid();
        var draft = CMDraft("۰۰۱۲", key: key);
        var created = await CMRead(await client.PostAsJsonAsync("/api/customers", draft));
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal("0012", created.GetProperty("kimiaCode").GetString());
        Assert.Equal("+989123456789", created.GetProperty("mobile").GetString());
        Assert.Equal("unavailable", created.GetProperty("kimiaVerification").GetString());
        Assert.Equal(id, (await CMRead(await client.PostAsJsonAsync("/api/customers", draft))).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/customers", CMDraft("٠٠١٢"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/customers", CMDraft("0013") with { Mobile = "1234" })).StatusCode);
        var org = await CMRead(await client.PostAsJsonAsync("/api/customers", CMDraft("0007", "Organization")));
        Assert.Equal("شرکت آزمایشی", org.GetProperty("displayName").GetString());
        var filter = await client.GetFromJsonAsync<JsonElement>("/api/customers?search=0012");
        Assert.Single(filter.GetProperty("items").EnumerateArray());
        var byMobile = await client.GetFromJsonAsync<JsonElement>("/api/customers?search=" + Uri.EscapeDataString("۰۹۱۲۳۴۵۶۷۸۹"));
        Assert.Equal(2, byMobile.GetProperty("total").GetInt32());
        var byName = await client.GetFromJsonAsync<JsonElement>("/api/customers?search=" + Uri.EscapeDataString("شرکت آزمایشی"));
        Assert.Single(byName.GetProperty("items").EnumerateArray());
        var update = draft with { KimiaCode = "0012", ExpectedVersion = 1, LastName = "ویرایش شده" };
        var edits = await Task.WhenAll(client.PutAsJsonAsync($"/api/customers/{id}", update), client.PutAsJsonAsync($"/api/customers/{id}", update));
        Assert.Single(edits, x => x.StatusCode == HttpStatusCode.OK);
        Assert.Single(edits, x => x.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/customers/{id}", update with { ExpectedVersion = 2, KimiaCode = "999" })).StatusCode);
        var state = await State(client);
        Assert.Contains("0012", state.GetProperty("customerCodes").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/link", new { customer = "0012", chatId = "-5342202118" })).StatusCode);
        using var unauthorized = Client(host);
        unauthorized.DefaultRequestHeaders.Authorization = new("Bearer", new string('b', 64));
        Assert.Equal(HttpStatusCode.Forbidden, (await unauthorized.GetAsync($"/api/customers/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await unauthorized.GetAsync("/api/customers")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"/api/customers/{id}/status", new { status = "BLOCKED", expectedVersion = 2, reason = "synthetic" })).StatusCode);
    }

    [Fact]
    public void CM_RegistryBootstrapAndJsonRestart()
    {
        using var sandbox = new Sandbox();
        var settings = new PilotSettings { DataPath = sandbox.DataPath, Staff = [OwnerAccount], AllocationCustomers = ["0009", "12"] };
        Guid id;
        using (var pilot = new Pilot(settings))
        {
            Assert.Equal(new[] { "0009", "12", "21" }, pilot.CustomerCodes);
            Assert.All(pilot.Snapshot().CustomerProfiles, x => { Assert.True(x.RequiresCompletion); Assert.Null(x.Mobile); });
            pilot.CreateCustomer(OwnerAccount, CMDraft("0015"));
            id = pilot.Snapshot().CustomerProfiles.Single(x => x.KimiaCode == "0015").Id;
        }
        using (var pilot = new Pilot(settings))
        {
            Assert.Equal(id, pilot.Snapshot().CustomerProfiles.Single(x => x.KimiaCode == "0015").Id);
            Assert.Equal(4, pilot.Snapshot().CustomerProfiles.Count);
            Assert.Equal(4, pilot.Snapshot().CustomerChanges.Count);
            Assert.Equal(2, pilot.Snapshot().Bindings.Count);
        }
    }
}

public sealed partial class BaselineTests
{
    [Theory]
    [InlineData("", "شناسه گروه را وارد کنید.")]
    [InlineData("5342202118", "شناسه گروه تلگرام باید با علامت منفی آغاز شود.")]
    [InlineData("-5 342", "شناسه گروه نامعتبر است.")]
    [InlineData("-۵\u200f۳۴", "شناسه گروه نامعتبر است.")]
    [InlineData("-9223372036854775809", "شناسه گروه نامعتبر است.")]
    [InlineData("-3.5", "شناسه گروه نامعتبر است.")]
    public async Task CM_InvalidIdentifiersHaveSeparateErrors(string chatId, string expected)
    {
        using var sandbox = new Sandbox();
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel(), approve: false);
        using var client = Client(host);
        var response = await client.PostAsJsonAsync("/api/link", new { customer = "12", chatId });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(expected, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Fact]
    public async Task CM_OnboardingActualHostDiscoveryRepresentativeAndQuarantine()
    {
        using var sandbox = new Sandbox();
        var telegram = new FakeTelegram();
        // Production approval provider, fake external Telegram and Kimia only.
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false);
        using var client = Client(host);
        var created = await CMRead(await client.PostAsJsonAsync("/api/customers", CMDraft("0031")));
        var id = created.GetProperty("id").GetGuid();
        var path = "/api/customers/" + id;
        var started = await CMRead(await client.PostAsJsonAsync(path + "/groups/discovery", new {}));
        var challenge = started.GetProperty("id").GetGuid();
        var command = started.GetProperty("command").GetString()!;
        const long chat = -5342202118;
        telegram.Enqueue(Update(1, chat, 8001, command, sender: CustomerSender));
        await Until(client, s => s.GetProperty("state").GetProperty("activity").EnumerateArray().Any(a => a.GetProperty("kind").GetString() == "authorization_denied"));
        Assert.Equal("pending", (await client.GetFromJsonAsync<JsonElement>(path + "/groups/discovery/" + challenge)).GetProperty("state").GetString());
        telegram.Enqueue(Update(2, chat, 8002, command, sender: Owner));
        await Until(client, s => s.GetProperty("state").GetProperty("activity").EnumerateArray().Any(a => a.GetProperty("kind").GetString() == "group_discovery"));
        Assert.Equal("observed", (await client.GetFromJsonAsync<JsonElement>(path + "/groups/discovery/" + challenge)).GetProperty("state").GetString());
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>(path + "/groups")).EnumerateArray());
        var confirm = await CMRead(await client.PostAsJsonAsync(path + "/groups/discovery/" + challenge + "/confirm", new {}));
        Assert.Equal(chat.ToString(), confirm.GetProperty("chatId").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path + "/groups/discovery/" + challenge + "/confirm", new {})).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/link", new { customer="21",chatId=chat.ToString() })).StatusCode);
        // C11M/Q-36 reconciliation: customer 0031 already has its single active group, so a second group is rejected;
        // the private manual challenge below binds a fresh customer 0032 (signed Int64 never travels through a JS number).
        using (var secondGroup = await client.PostAsJsonAsync(path + "/groups/link", new { chatId = "-5151319392" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, secondGroup.StatusCode);
            Assert.Contains("این مشتری در حال حاضر یک گروه متصل فعال دارد", (await secondGroup.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
        }
        var other = await CMRead(await client.PostAsJsonAsync("/api/customers", CMDraft("0032")));
        var otherPath = "/api/customers/" + other.GetProperty("id").GetGuid();
        var code = (await CMRead(await client.PostAsJsonAsync(otherPath + "/groups/link", new { chatId = "-5151319392" }))).GetProperty("code").GetString();
        telegram.Enqueue(Update(3, Owner, 8003, "/bind " + code, "private", Owner));
        await Until(client, s => s.GetProperty("state").GetProperty("groups").EnumerateArray().Any(g => g.GetProperty("customer").GetString()=="0032"));
        var repDraft = new RepresentativeDraft("نماینده آزمایشی", "09123456789", "9009", [chat.ToString()]);
        var rep = await CMRead(await client.PostAsJsonAsync(path + "/representatives", repDraft));
        var repId = rep.GetProperty("id").GetGuid();
        var second = await CMRead(await client.PostAsJsonAsync(path + "/representatives", repDraft with { TelegramUserId="9010" }));
        Assert.NotEqual(repId, second.GetProperty("id").GetGuid());
        telegram.Enqueue(Update(4, chat, 8004, "قبل از مجوز", sender: 9009));
        await Until(client, s => s.GetProperty("state").GetProperty("activity").EnumerateArray().Any(a => a.GetProperty("kind").GetString()=="intake_quarantine" && a.GetProperty("message").GetInt64()==8004));
        Assert.Empty(Rows(await State(client)));
        Assert.Equal(HttpStatusCode.OK, (await CMApproveAndSend(client,telegram,path + "/representatives/" + repId + "/grant", new { expectedVersion=1 },5)).StatusCode);
        telegram.Enqueue(Update(6, chat, 8005, "پیام آزمایشی نماینده", sender: 9009));
        var received = await Until(client, s => Rows(s).Any(m => m.GetProperty("messageId").GetInt64()==8005));
        Assert.Equal("0031", Row(received,8005).GetProperty("customer").GetString());
        var history = await client.GetFromJsonAsync<JsonElement>(path + "/history?pageSize=100");
        Assert.Contains(history.GetProperty("items").EnumerateArray(), h=> h.GetProperty("kind").GetString()=="message");
        Assert.Contains(history.GetProperty("items").EnumerateArray(), h=> h.GetProperty("kind").GetString()=="representative" && h.GetProperty("status").GetString()=="grant");
        Assert.Equal(HttpStatusCode.OK, (await CMApproveAndSend(client,telegram,path + "/representatives/" + repId + "/revoke", new { expectedVersion=2 },7)).StatusCode);
        telegram.Enqueue(Update(8, chat, 8006, "بعد از لغو", sender: 9009));
        await Until(client, s => s.GetProperty("state").GetProperty("activity").EnumerateArray().Any(a => a.GetProperty("kind").GetString()=="intake_quarantine" && a.GetProperty("message").GetInt64()==8006));
        Assert.Single(Rows(await State(client)));
        var secondId=second.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK,(await CMApproveAndSend(client,telegram,path+"/representatives/"+secondId,
            repDraft with {TelegramUserId="9010",FullName="ویرایش نماینده",ExpectedVersion=1},9,HttpMethod.Put)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,(await CMApproveAndSend(client,telegram,path+"/groups/revoke",new { chatId=chat.ToString(),expectedVersion=1 },10)).StatusCode);
        var groupHistory=await client.GetFromJsonAsync<JsonElement>(path+"/history?kind=group");
        Assert.Contains(groupHistory.GetProperty("items").EnumerateArray(),h=>h.GetProperty("status").GetString()=="revoked");
        Assert.All(telegram.Sent, message=>Assert.Equal(Owner,message.GetProperty("chat_id").GetInt64()));
        var balances = await client.GetFromJsonAsync<JsonElement>(path + "/balances?due=2026-01-15");
        Assert.Equal(JsonValueKind.Null, balances.GetProperty("cashIrr").ValueKind);
        Assert.Equal(JsonValueKind.Null, balances.GetProperty("receivableIrr").ValueKind);
        Assert.Equal("اطلاعات آزمایشی کیمیا", balances.GetProperty("source").GetString());
    }

    [Fact]
    public void CM_StatusEnforcementRetainsHistoryAndOldBinding()
    {
        using var sandbox = new Sandbox();
        using var pilot = new Pilot(new PilotSettings { DataPath=sandbox.DataPath, Staff=[OwnerAccount] });
        var profile = pilot.Snapshot().CustomerProfiles.Single(x=>x.KimiaCode=="12");
        var old = pilot.AddIncoming(Group12, 8888, CustomerSender, "text", "synthetic history", DateTimeOffset.UtcNow, null,null,"",null);
        Assert.NotNull(old);
        // C11M/Q-36 reconciliation: customer 12 already has an active group, so the pending inactive-customer link
        // is exercised against a fresh unbound synthetic customer; the status checks below stay on customer 12.
        pilot.CreateCustomer(OwnerAccount, CMDraft("0050"));
        var unbound = pilot.Snapshot().CustomerProfiles.Single(x=>x.KimiaCode=="0050");
        var link = pilot.LinkCode(OwnerAccount,"0050",-500001);
        pilot.ChangeCustomerStatus(OwnerAccount,unbound.Id,new("INACTIVE",unbound.Version,null));
        pilot.ChangeCustomerStatus(OwnerAccount,profile.Id,new("INACTIVE",profile.Version,null));
        Assert.Equal("quarantined",pilot.SenderDisposition(Group12,CustomerSender));
        Assert.Null(pilot.AddIncoming(Group12,8889,CustomerSender,"text","synthetic",DateTimeOffset.UtcNow,null,null,"",null));
        Assert.Null(pilot.BindPrivate(Owner,link));
        Assert.Throws<PilotException>(()=>pilot.LinkCode(OwnerAccount,"0050",-500002));
        Assert.Throws<PilotException>(()=>pilot.ChangeCustomerStatus(OwnerAccount,profile.Id,new("BLOCKED",profile.Version+1,null)));
        pilot.ChangeCustomerStatus(OwnerAccount,profile.Id,new("BLOCKED",profile.Version+1,"synthetic hold"));
        Assert.Throws<PilotException>(()=>pilot.ChangeCustomerStatus(OwnerAccount,profile.Id,new("ACTIVE",profile.Version+2,null)));
        pilot.ChangeCustomerStatus(OwnerAccount,profile.Id,new("ACTIVE",profile.Version+2,"synthetic review"));
        Assert.Equal("received",pilot.SenderDisposition(Group12,CustomerSender));
        Assert.Single(pilot.Snapshot().Messages);
        Assert.Equal(2,pilot.Snapshot().Bindings.Count);
    }

    [StageFact]
    public void CM_PostgresRegistryRestartAndRecovery()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox();
        var settings = new PilotSettings {DataPath=sandbox.DataPath,Staff=[OwnerAccount],AllocationCustomers=["0019"]};
        Guid id;
        using(var pilot=new Pilot(settings))
        {
            pilot.CreateCustomer(OwnerAccount,CMDraft("0032"));
            id=pilot.Snapshot().CustomerProfiles.Single(x=>x.KimiaCode=="0032").Id;
        }
        LegacyStage.Import(db.Connection,Path.Combine(sandbox.DataPath,"store.json"));
        var recovery=Path.Combine(db.Root,"cm-recovery");
        using(var pilot=new Pilot(settings with{StoreConnection=db.Connection,ActivateStagedStore=true}))
            Assert.Equal(id,pilot.Snapshot().CustomerProfiles.Single(x=>x.KimiaCode=="0032").Id);
        using(var pilot=new Pilot(settings with{StoreConnection=db.Connection}))
        {
            Assert.Equal(4,pilot.Snapshot().CustomerProfiles.Count);
            Assert.Equal(id,pilot.Snapshot().CustomerProfiles.Single(x=>x.KimiaCode=="0032").Id);
            pilot.RollbackTo(recovery);
        }
        using(var pilot=new Pilot(settings with{DataPath=recovery}))
        {
            Assert.Equal(id,pilot.Snapshot().CustomerProfiles.Single(x=>x.KimiaCode=="0032").Id);
            Assert.Equal(2,pilot.Snapshot().Bindings.Count);
        }
    }
}

public sealed partial class BaselineTests
{
    [Fact]
    public async Task CM_BalanceProviderUsesExactSyntheticSnapshotAndConfidentiality()
    {
        using var sandbox=new Sandbox(managerPolicy:PolicySettings,additionalStaff:[PolicyManager,Account(444,StaffRole.Support,new string('e',64))]);
        var clock=PolicyClock();
        using(var fake=new FakeKimia(sandbox.DataPath,"S13",clock))
        {
            fake.SetCashBalance("12",PolicyDay,1234567890123456);
            fake.SetCashBalance("21",PolicyDay,0);
        }
        using var host=sandbox.Host(new FakeTelegram(),new FakeModel(),approve:false,clock:clock);
        using var client=Client(host);
        var list=await client.GetFromJsonAsync<JsonElement>("/api/customers");
        var one=list.GetProperty("items").EnumerateArray().Single(x=>x.GetProperty("kimiaCode").GetString()=="12").GetProperty("id").GetGuid();
        var two=list.GetProperty("items").EnumerateArray().Single(x=>x.GetProperty("kimiaCode").GetString()=="21").GetProperty("id").GetGuid();
        var balance=await client.GetFromJsonAsync<JsonElement>($"/api/customers/{one}/balances?due="+Day);
        Assert.Equal("1234567890123456",balance.GetProperty("cashIrr").GetString());
        Assert.Equal("fresh",balance.GetProperty("status").GetString());
        Assert.Equal("1234567890123456",balance.GetProperty("availableIrr").GetString());
        Assert.Equal("0",(await client.GetFromJsonAsync<JsonElement>($"/api/customers/{two}/balances?due="+Day)).GetProperty("cashIrr").GetString());
        client.DefaultRequestHeaders.Authorization=new("Bearer",new string('e',64));
        Assert.Equal(HttpStatusCode.Forbidden,(await client.GetAsync($"/api/customers/{one}/balances?due="+Day)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await client.GetAsync($"/api/customers/{one}/history")).StatusCode);
    }

    [Fact]
    public async Task CM_ExactSignedInt64AndUnsafeNumericTransport()
    {
        using var sandbox=new Sandbox();
        using var host=sandbox.Host(new FakeTelegram(),new FakeModel(),approve:false);
        using var client=Client(host);
        Assert.Equal(HttpStatusCode.BadRequest,(await client.PostAsJsonAsync("/api/link",new{customer="12",chatId=-9007199254740993L})).StatusCode);
        // C11M/Q-36 reconciliation: customer 12 already has an active group; the exact-int64 link uses a fresh customer.
        await CMRead(await client.PostAsJsonAsync("/api/customers", CMDraft("0064")));
        var response=await CMRead(await client.PostAsJsonAsync("/api/link",new{customer="0064",chatId="-9223372036854775808"}));
        Assert.False(string.IsNullOrEmpty(response.GetProperty("code").GetString()));
    }
}

public sealed partial class BaselineTests
{
    [Fact]
    public async Task CM_BlockedPayerPreservesFinancialHoldAndPreventsNewPosting()
    {
        using var sandbox=MatchSandbox();
        var clock=PolicyClock();
        using var fake=InstructionBalances(sandbox,clock);
        var adapter=new PostingProbe(fake);
        using var pilot=new Pilot(PostingSettings(),clock,fake,adapter);
        await MatchInstruction(pilot,clock,920,711);
        var review=await MatchReceipt(pilot,971,711,1,method:"PAYA",tracking:"AB-0007");
        var id=PostingId(MatchForPosting(pilot,review));
        var before=pilot.Snapshot();
        var order=Assert.Single(before.Orders);
        var payer=before.CustomerProfiles.Single(c=>c.KimiaCode==order.Payer);
        var amounts=JsonSerializer.SerializeToElement(await pilot.CustomerBalances(OwnerAccount,payer.Id,PolicyDay,default));
        Assert.Equal("100",amounts.GetProperty("pendingIrr").GetString());
        var history=JsonSerializer.SerializeToElement(pilot.CustomerHistory(OwnerAccount,payer.Id,new()));
        foreach (var kind in new[]{"allocation","instruction","message","review","payment"})
            Assert.Contains(history.GetProperty("items").EnumerateArray(),r=>r.GetProperty("Kind").GetString()==kind);
        pilot.ChangeCustomerStatus(OwnerAccount,payer.Id,new("BLOCKED",payer.Version,"synthetic hold"));
        await pilot.ProcessPosting(id,default);
        var after=pilot.Snapshot();
        Assert.Equal(0,adapter.Submissions);
        Assert.Empty(PostedPairs(fake));
        Assert.Null(Assert.Single(after.PaymentClaims).Invalidation);
        Assert.Equal(Assert.Single(before.Allocations).Shares.Single().RemainingIrr,Assert.Single(after.Allocations).Shares.Single().RemainingIrr);
        Assert.Equal(order.StoredPaidIrr,Assert.Single(after.Orders).StoredPaidIrr);
        var held=JsonSerializer.SerializeToElement(pilot.CustomerHistory(OwnerAccount,payer.Id,new(Kind:"hold")),
            new JsonSerializerOptions(JsonSerializerDefaults.Web)).GetProperty("items").EnumerateArray().ToArray();
        Assert.Contains(held,h=>h.GetProperty("id").GetString()=="order:"+order.Id);
        Assert.Contains(held,h=>h.GetProperty("id").GetString()=="payment:"+id);
        Assert.All(held,h=>Assert.Equal("review_required",h.GetProperty("status").GetString()));

    }
}
