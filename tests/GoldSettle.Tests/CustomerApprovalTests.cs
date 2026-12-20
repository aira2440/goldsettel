using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed partial class BaselineTests
{
    private static async Task<HttpResponseMessage> CMApprovalRequest(HttpClient client, string path, string body,
        Guid? id = null, HttpMethod? method = null)
    {
        using var request = new HttpRequestMessage(method ?? HttpMethod.Post, path)
        { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (id is Guid key) request.Headers.Add(TelegramSensitiveApproval.Header, key.ToString("D"));
        return await client.SendAsync(request);
    }
    private static async Task<(Guid Id, string Command)> CMApprovalStart(HttpClient client, string path, string body, HttpMethod? method = null)
    {
        using var response = await CMApprovalRequest(client, path, body, method: method);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var prompt = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("approval");
        return (prompt.GetProperty("id").GetGuid(), prompt.GetProperty("command").GetString()!);
    }
    private static async Task CMApprovalConfirm(HttpClient client, FakeTelegram telegram, (Guid Id, string Command) challenge, long update)
    {
        telegram.Enqueue(Update(update, Owner, 10000 + update, challenge.Command, "private", Owner));
        await Until(client, s => s.GetProperty("state").GetProperty("activity").EnumerateArray().Any(a =>
            a.GetProperty("kind").GetString()=="sensitive_approval" &&
            a.GetProperty("outcome").GetString()!.Contains(challenge.Id.ToString()) &&
            a.GetProperty("outcome").GetString()!.EndsWith("outcome=confirmed")));
    }
    private static async Task<HttpResponseMessage> CMApproveAndSend(HttpClient client, FakeTelegram telegram, string path, object payload, long update, HttpMethod? method = null)
    {
        var body = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var challenge = await CMApprovalStart(client, path, body, method);
        await CMApprovalConfirm(client, telegram, challenge, update);
        return await CMApprovalRequest(client, path, body, challenge.Id, method);
    }
    private static async Task CMWaitOffset(HttpClient client, FakeTelegram telegram, long update) =>
        await Until(client, _ => telegram.Offsets.Any(x => x > update));

    [Fact]
    public async Task CM_ApprovalActualProviderRejectsWrongActorGroupEditBodyVersionReplayAndConcurrency()
    {
        using var sandbox = new Sandbox(additionalStaff:[Account(444, StaffRole.Operator,new string('b',64))]);
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) };
        using var host = sandbox.Host(telegram,new FakeModel(),approve:false,clock:clock);
        using var client = Client(host);
        Assert.IsType<TelegramSensitiveApproval>(host.Services.GetRequiredService<ISensitiveApproval>());
        var draft = CMDraft("7771");
        var profile = await CMRead(await client.PostAsJsonAsync("/api/customers", draft));
        var id = profile.GetProperty("id").GetGuid();
        var path = "/api/customers/"+id+"/status";
        const string body = """{"status":"BLOCKED","expectedVersion":1,"reason":"synthetic"}""";
        var first = await CMApprovalStart(client,path,body);
        Assert.Equal(HttpStatusCode.Forbidden,(await CMApprovalRequest(client,path,body,first.Id)).StatusCode);
        telegram.Enqueue(Update(1,Group12,10001,first.Command,"supergroup",Owner));
        telegram.Enqueue(Update(2,444,10002,first.Command,"private",444));
        telegram.Enqueue(new { update_id=3, edited_message=new { message_id=10003,date=Sent,text=first.Command,
            from=new {id=Owner,is_bot=false},chat=new{id=Owner,type="private"} }});
        telegram.Enqueue(new { update_id=4, message=new { message_id=10004,date=Sent,text=first.Command,
            from=new {id=Owner,is_bot=false},chat=new{id=Owner,type="private"},forward_origin=new{type="user"} }});
        await CMWaitOffset(client,telegram,4);
        Assert.Equal(HttpStatusCode.Forbidden,(await CMApprovalRequest(client,path,body,first.Id)).StatusCode);
        Assert.Equal("ACTIVE",(await client.GetFromJsonAsync<JsonElement>("/api/customers/"+id)).GetProperty("status").GetString());
        await CMApprovalConfirm(client,telegram,first,5);
        Assert.Equal(HttpStatusCode.Forbidden,(await CMApprovalRequest(client,path,body.Replace("synthetic","different"),first.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await CMApprovalRequest(client,path,body+" ",first.Id)).StatusCode);
        using(var other = Client(host))
        {
            other.DefaultRequestHeaders.Authorization = new("Bearer",new string('b',64));
            Assert.Equal(HttpStatusCode.Forbidden,(await CMApprovalRequest(other,path,body,first.Id)).StatusCode);
        }
        var otherProfile = await CMRead(await client.PostAsJsonAsync("/api/customers",CMDraft("7772")));
        Assert.Equal(HttpStatusCode.Forbidden,(await CMApprovalRequest(client,"/api/customers/"+otherProfile.GetProperty("id").GetGuid()+"/status",body,first.Id)).StatusCode);
        var race=await Task.WhenAll(CMApprovalRequest(client,path,body,first.Id),CMApprovalRequest(client,path,body,first.Id));
        Assert.Single(race,x=>x.StatusCode==HttpStatusCode.OK);
        Assert.Single(race,x=>x.StatusCode==HttpStatusCode.Forbidden);
        telegram.Enqueue(Update(6,Owner,10006,first.Command,"private",Owner));
        await CMWaitOffset(client,telegram,6);
        Assert.Equal(HttpStatusCode.Forbidden,(await CMApprovalRequest(client,path,body,first.Id)).StatusCode);
        var changed=await client.GetFromJsonAsync<JsonElement>("/api/customers/"+id);
        Assert.Equal("BLOCKED",changed.GetProperty("status").GetString());
        Assert.Equal(2,changed.GetProperty("version").GetInt64());
        const string unblock = """{"status":"ACTIVE","expectedVersion":2,"reason":"synthetic review"}""";
        var stale=await CMApprovalStart(client,path,unblock);
        await CMApprovalConfirm(client,telegram,stale,7);
        Assert.Equal(HttpStatusCode.OK,(await client.PutAsJsonAsync("/api/customers/"+id,draft with {ExpectedVersion=2,LastName="ویرایش"})).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await CMApprovalRequest(client,path,unblock,stale.Id)).StatusCode);
        const string active = """{"status":"ACTIVE","expectedVersion":3,"reason":"synthetic review"}""";
        var expired=await CMApprovalStart(client,path,active);
        clock.Now=clock.Now.AddMinutes(4);
        telegram.Enqueue(Update(8,Owner,10008,expired.Command,"private",Owner));
        await CMWaitOffset(client,telegram,8);
        Assert.Equal(HttpStatusCode.Forbidden,(await CMApprovalRequest(client,path,active,expired.Id)).StatusCode);
        var cancelled=await CMApprovalStart(client,path,active);
        await CMApprovalConfirm(client,telegram,cancelled,9);
        Assert.Equal(HttpStatusCode.NoContent,(await client.PostAsync("/api/customers/"+id+"/approval/"+cancelled.Id+"/cancel",null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,(await CMApprovalRequest(client,path,active,cancelled.Id)).StatusCode);
        var final=await CMApproveAndSend(client,telegram,path,new {status="ACTIVE",expectedVersion=3,reason="synthetic"},10);
        Assert.Equal(HttpStatusCode.OK,final.StatusCode);
        var pilot=host.Services.GetRequiredService<Pilot>();
        var snap=pilot.Snapshot();
        Assert.All(snap.TelegramEnvelopes,e=>
        {
            var raw=Encoding.UTF8.GetString(pilot.Originals.Open(Convert.FromBase64String(e.Ciphertext)));
            Assert.Contains("redacted",raw);
            Assert.DoesNotContain("/approve",raw);
        });
        Assert.All(telegram.Sent,sent=>Assert.Equal(Owner,sent.GetProperty("chat_id").GetInt64()));
        Assert.Empty(snap.Orders); Assert.Empty(snap.Entries); Assert.Empty(snap.Postings);
        Assert.Equal(2,snap.Activity.Count(a=>a.Kind=="sensitive_approval"&&a.Outcome.EndsWith("outcome=consumed")));
        // Existing authorized customer becomes inactive through the real provider, and
        // subsequent intake is quarantined rather than creating a reviewable payment.
        var existing=snap.CustomerProfiles.Single(p=>p.KimiaCode=="12");
        Assert.Equal(HttpStatusCode.OK,(await CMApproveAndSend(client,telegram,"/api/customers/"+existing.Id+"/status",
            new {status="INACTIVE",expectedVersion=existing.Version},11)).StatusCode);
        telegram.Enqueue(Update(12,Group12,10012,"synthetic inactive intake",sender:CustomerSender));
        await Until(client,s=>s.GetProperty("state").GetProperty("activity").EnumerateArray().Any(a=>a.GetProperty("kind").GetString()=="intake_quarantine" &&
            a.GetProperty("message").GetInt64()==10012));
        Assert.Empty(Rows(await State(client)));

        // No global unlock: legacy routes are still default-deny without an approved version contract.
        Assert.Equal(HttpStatusCode.Forbidden,(await client.PostAsJsonAsync("/api/binding/revoke",new{chatId=Group12})).StatusCode);
    }

    [Fact]
    public async Task CM_ApprovalRestartInvalidatesConfirmedChallenge()
    {
        using var sandbox = new Sandbox();
        var telegram=new FakeTelegram();
        Guid id; Guid approval;
        const string body = """{"status":"INACTIVE","expectedVersion":1}""";
        using(var host=sandbox.Host(telegram,new FakeModel(),approve:false))
        using(var client=Client(host))
        {
            id=(await CMRead(await client.PostAsJsonAsync("/api/customers",CMDraft("7773")))).GetProperty("id").GetGuid();
            var prompt=await CMApprovalStart(client,"/api/customers/"+id+"/status",body);
            approval=prompt.Id;
            await CMApprovalConfirm(client,telegram,prompt,1);
        }
        using(var host=sandbox.Host(new FakeTelegram(),new FakeModel(),approve:false))
        using(var client=Client(host))
        {
            Assert.Equal(HttpStatusCode.Forbidden,(await CMApprovalRequest(client,"/api/customers/"+id+"/status",body,approval)).StatusCode);
            Assert.Equal("ACTIVE",(await client.GetFromJsonAsync<JsonElement>("/api/customers/"+id)).GetProperty("status").GetString());
        }
    }
}

public sealed partial class BaselineTests
{
    [Fact]
    public async Task CM_HistoryProjectsAuthoritativeFinancialSourcesAndScopedDrillDown()
    {
        using var sandbox=MatchSandbox();
        var clock=PolicyClock();
        using var fake=InstructionBalances(sandbox,clock);
        var adapter=new PostingProbe(fake);
        Guid payerId,receiverId;
        using(var pilot=new Pilot(PostingSettings(),clock,fake,adapter))
        {
            await MatchInstruction(pilot,clock,920,711);
            var op=ReceiveOperators()[0];
            pilot.Allow(OwnerAccount,Group21,op.TelegramId,StaffRole.Operator);
            var payment=PostingId(MatchForPosting(pilot,await MatchReceipt(pilot,971,711,1,amount:InstructionAmount)));
            await pilot.ProcessPosting(payment,default);
            await pilot.ProcessPosting(payment,default);
            Assert.Single(PostedPairs(fake));
            pilot.ReportNonPayment(op,payment,new(Guid.NewGuid(),"synthetic report",pilot.Snapshot().PaymentClaims.Single().ReviewVersion,"bank case"));
            await pilot.ProcessPosting(payment,default);
            await pilot.ProcessPosting(payment,default);
            Assert.Equal(2,PostedPairs(fake).Length);
            var boundary=await MatchReceipt(pilot,973,711,3,time:"18:00:00",sentAt:AtSettlement("18:04:00"));
            _=ActMatch(pilot,ActMatch(pilot,boundary,"claim"),"recheck");
            Assert.Single(pilot.Snapshot().TimingCases);
            var profiles=pilot.Snapshot().CustomerProfiles;
            payerId=profiles.Single(p=>p.KimiaCode=="21").Id;
            receiverId=profiles.Single(p=>p.KimiaCode=="12").Id;
        }
        using var host=sandbox.Host(new FakeTelegram(),new FakeModel(),approve:false,clock:clock);
        using var client=Client(host);
        var payerPath="/api/customers/"+payerId+"/history";
        var receiverPath="/api/customers/"+receiverId+"/history";
        var payer=(await client.GetFromJsonAsync<JsonElement>(payerPath+"?pageSize=100")).GetProperty("items").EnumerateArray().ToArray();
        var receiver=(await client.GetFromJsonAsync<JsonElement>(receiverPath+"?pageSize=100")).GetProperty("items").EnumerateArray().ToArray();
        var kinds=payer.Concat(receiver).Select(x=>x.GetProperty("kind").GetString()).ToHashSet();
        foreach(var kind in new[]{"audit","group","representative","message","receive","allocation","instruction","review","payment","timing","document","correction"})
            Assert.Contains(kind,kinds);
        foreach(var row in payer)
        {
            var kind=row.GetProperty("kind").GetString();
            var id=row.GetProperty("id").GetString()!;
            var fetched=await client.GetFromJsonAsync<JsonElement>(payerPath+"?kind="+kind+"&recordId="+Uri.EscapeDataString(id));
            Assert.Contains(fetched.GetProperty("items").EnumerateArray(),r=>r.GetProperty("id").GetString()==id);
        }
        var receive=receiver.First(r=>r.GetProperty("kind").GetString()=="receive");
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>(payerPath+"?kind=receive&recordId="+Uri.EscapeDataString(receive.GetProperty("id").GetString()!))).GetProperty("items").EnumerateArray());
        var one=await client.GetFromJsonAsync<JsonElement>(payerPath+"?pageSize=1");
        Assert.Single(one.GetProperty("items").EnumerateArray());
        Assert.Equal(payer.Length,one.GetProperty("total").GetInt32());
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>(payerPath+"?from=2000-01-01&to=2000-01-02")).GetProperty("items").EnumerateArray());
        Assert.Empty((await client.GetFromJsonAsync<JsonElement>(payerPath+"?status=not-a-status")).GetProperty("items").EnumerateArray());
        using var nonOwner=Client(host);
        nonOwner.DefaultRequestHeaders.Authorization=new("Bearer",ManagerToken);
        Assert.Equal(HttpStatusCode.Forbidden,(await nonOwner.GetAsync(receiverPath+"?kind=receive")).StatusCode);
        Assert.Equal(2,PostedPairs(fake).Length);
    }
}
