using System.Net;
using System.Text.Json;
using Xunit;

public sealed partial class BaselineTests
{
    [Fact]
    public async Task PanelFormsRequirePrivateApprovalForEachExactCommand()
    {
        using var sandbox = new Sandbox(additionalStaff: ReceiveOperators());
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false,
            clock: new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) });
        using var client = Client(host);
        long update = 0;
        async Task Approved(string path, object payload)
        {
            var body = JsonSerializer.Serialize(payload);
            var prompt = await CMApprovalStart(client, path, body);
            Assert.Equal(HttpStatusCode.Forbidden, (await CMApprovalRequest(client, path, body, prompt.Id)).StatusCode);
            await CMApprovalConfirm(client, telegram, prompt, ++update);
            Assert.Equal(HttpStatusCode.Forbidden, (await CMApprovalRequest(client, path, body+" ", prompt.Id)).StatusCode);
            using var response = await CMApprovalRequest(client, path, body, prompt.Id);
            Assert.True(response.IsSuccessStatusCode, path+" "+response.StatusCode+" "+await response.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.Forbidden, (await CMApprovalRequest(client, path, body, prompt.Id)).StatusCode);
        }
        await Approved("/api/allow", new {chatId="-1201",userId="102",role=1});
        await Approved("/api/customer-sender",new {chatId="-1201",userId="301",enabled=true});
        await Approved("/api/intake/manual",new {chatId="-1201",customer="12",source="fixture",text="sample",
            sentAt=DateTimeOffset.FromUnixTimeSeconds(Sent),contentBase64=Convert.ToBase64String(new byte[40000]),mime="application/pdf"});
        var file = "/api/file/1";
        using var start = await client.GetAsync(file);
        Assert.Equal(HttpStatusCode.Forbidden, start.StatusCode);
        var challenge = JsonDocument.Parse(await start.Content.ReadAsStringAsync()).RootElement.GetProperty("approval");
        var key = challenge.GetProperty("id").GetGuid();
        await CMApprovalConfirm(client, telegram, (key, challenge.GetProperty("command").GetString()!), ++update);
        async Task<HttpStatusCode> Download(string path)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add(TelegramSensitiveApproval.Header, key.ToString());
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }
        Assert.Equal(HttpStatusCode.Forbidden, await Download(file+"?version=2"));
        Assert.Equal(HttpStatusCode.OK, await Download(file));
        Assert.Equal(HttpStatusCode.Forbidden, await Download(file));
        await Approved("/api/customer-sender",new {chatId="-1201",userId="301",enabled=false});
        await Approved("/api/allow",new {chatId="-1201",userId="102",role=(int?)null});
        await Approved("/api/binding/revoke",new {chatId="-1201"});
    }

    [Theory]
    [InlineData("allow")]
    [InlineData("customer-sender")]
    [InlineData("binding/revoke")]
    [InlineData("intake/manual")]
    [InlineData("question")]
    [InlineData("message/1/retry-original")]
    [InlineData("message/1/analyse-receipt")]
    [InlineData("receive-requests")]
    [InlineData("receive-requests/1")]
    [InlineData("receive-requests/1/allocation-reservation")]
    [InlineData("order/1/send")]
    [InlineData("order/1/cancellation")]
    [InlineData("settlement-day/cases/case1")]
    [InlineData("settlement-day/close")]
    [InlineData("review/queue/1")]
    [InlineData("review/queue/1/split")]
    [InlineData("payment-splits/00000000-0000-0000-0000-000000000001")]
    [InlineData("file/1", true)]
    [InlineData("review/queue/1/crop?slipId=a&version=1", true)]
    public async Task PanelWaitCancelAndExpiry(string route, bool read = false)
    {
        using var sandbox = new Sandbox(additionalStaff: ReceiveOperators());
        var telegram = new FakeTelegram();
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeSeconds(Sent) };
        using var host = sandbox.Host(telegram, new FakeModel(), approve:false, clock:clock);
        using var client = Client(host);
        var path = "/api/" + route;
        const string body = """{"action":"approve"}""";
        var method = read ? HttpMethod.Get : HttpMethod.Post;
        var first = await CMApprovalStart(client,path,body,method);
        async Task<bool> Pending(Guid id)
        {
            using var response = await CMApprovalRequest(client,path,body,id,method);
            Assert.Equal(HttpStatusCode.Forbidden,response.StatusCode);
            return (await response.Content.ReadAsStringAsync()).Contains("approvalPending");
        }
        Assert.True(await Pending(first.Id));
        var cancel = $"/api/approvals/{first.Id}/cancel";
        using var other = Client(host);
        other.DefaultRequestHeaders.Authorization = new("Bearer", new string('b',64));
        Assert.Equal(HttpStatusCode.NoContent,(await other.PostAsync(cancel,null)).StatusCode);
        Assert.True(await Pending(first.Id));
        await CMApprovalConfirm(client,telegram,first,1);
        Assert.Equal(HttpStatusCode.NoContent,(await client.PostAsync(cancel,null)).StatusCode);
        Assert.False(await Pending(first.Id));
        var second = await CMApprovalStart(client,path,body,method);
        clock.Now = clock.Now.AddMinutes(4);
        Assert.False(await Pending(second.Id));
    }
}
