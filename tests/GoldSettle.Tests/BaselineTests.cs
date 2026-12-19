using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using Xunit.Abstractions;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

public sealed class BaselineTests(ITestOutputHelper output)
{
    private const long Owner = 101, Group12 = -1201, Group21 = -2101;
    private const string Day = "2026-01-15";
    private static readonly long Sent = DateTimeOffset.Parse(Day + "T17:55:00+03:30").ToUnixTimeSeconds();

    [Fact]
    public async Task DelayedModelDoesNotBlockPollingOrOwnerStatus()
    {
        using var sandbox = new Sandbox();
        var model = new FakeModel(delayFirst: true);
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, model);
        using var client = Client(host);
        telegram.Enqueue(Update(1, Group12, 41, "حساب آزمایشی DEMO-4821"));
        await model.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var before = await State(client);
        Assert.Equal("received", Row(before, 41).GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, Row(before, 41).GetProperty("intent").ValueKind);
        telegram.Enqueue(Update(2, Group21, 42, "پیام آزمایشی دوم"));
        telegram.Enqueue(Update(3, Owner, 43, "/status", "private"));
        var pending = await Until(client, s => Rows(s).Length == 2 && telegram.Sent.Any(x =>
            x.GetProperty("chat_id").GetInt64() == Owner && x.GetProperty("text").GetString()!.Contains("در صف تحلیل: 2")));
        Assert.False(model.Finished.Task.IsCompleted);
        Assert.Equal(2, pending.GetProperty("receive").GetProperty("pending").GetInt32());
        Assert.Empty(pending.GetProperty("state").GetProperty("orders").EnumerateArray());
        var disk = JsonDocument.Parse(File.ReadAllText(Path.Combine(sandbox.DataPath, "store.json")));
        Assert.Equal(2, disk.RootElement.GetProperty("messages").GetArrayLength());
        output.WriteLine("received/persisted while model pending: " + pending.GetRawText());
        // The fake holds the actual HTTP request for 120 seconds without contacting Ollama.
        // Confirm both messages and status were handled before releasing the classifier.
        await model.Finished.Task.WaitAsync(TimeSpan.FromSeconds(135));
        var classified = await Until(client, s => Rows(s).Length == 2 && Rows(s).All(r =>
            r.GetProperty("status").GetString() == "review"));
        var account = Row(classified, 41);
        Assert.Equal("account", account.GetProperty("intent").GetString());
        Assert.Contains("مبلغ", account.GetProperty("hint").GetString());
        Assert.False(account.TryGetProperty("amount", out _));
        Assert.False(account.TryGetProperty("amountToman", out _));
        Assert.Empty(classified.GetProperty("state").GetProperty("entries").EnumerateArray());
        Assert.Empty(classified.GetProperty("state").GetProperty("orders").EnumerateArray());
        output.WriteLine("classified, fieldsComplete=false (amount missing): " + classified.GetRawText());
    }

    [Fact]
    public async Task ReplayAfterRestartAndManualAnalysisAndReply()
    {
        using var sandbox = new Sandbox();
        var update = Update(1, Group12, 51, "حساب آزمایشی بدون مبلغ");
        var firstTelegram = new FakeTelegram();
        using (var host = sandbox.Host(firstTelegram, new FakeModel()))
        using (var client = Client(host))
        {
            firstTelegram.Enqueue(update);
            await Until(client, s => Rows(s).Length == 1 && Row(s, 51).GetProperty("status").GetString() == "review");
        }
        var telegram = new FakeTelegram();
        using var restarted = sandbox.Host(telegram, new FakeModel());
        using var next = Client(restarted);
        telegram.Enqueue(update); // Deliberately replay even if the offset requests the next update.
        telegram.Enqueue(Update(2, Owner, 52, "/status", "private"));
        var state = await Until(next, s => telegram.Sent.Any(x => x.GetProperty("chat_id").GetInt64() == Owner));
        Assert.Single(Rows(state));
        Assert.Equal(0, state.GetProperty("receive").GetProperty("pending").GetInt32());
        Assert.Contains(telegram.Offsets, x => x >= 2);
        var id = Row(state, 51).GetProperty("id").GetInt32();
        using var analyse = await next.PostAsJsonAsync($"/api/message/{id}/analyse", new { });
        Assert.Equal(HttpStatusCode.OK, analyse.StatusCode);
        var analysed = await State(next);
        Assert.Equal("account", Row(analysed, 51).GetProperty("intent").GetString());
        output.WriteLine("manual analyse HTTP 200: " + Row(analysed, 51).GetRawText());

        telegram.StopPolling = true;
        await Until(next, s => s.GetProperty("receive").GetProperty("error").ValueKind == JsonValueKind.String);
        using var reply = await next.PostAsJsonAsync("/api/question", new { messageId = id, text = "مبلغ آزمایشی را تأیید کنید" });
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        var sent = Assert.Single(telegram.Sent.Where(x => x.GetProperty("chat_id").GetInt64() == Group12));
        Assert.Equal(51, sent.GetProperty("reply_parameters").GetProperty("message_id").GetInt64());
        var health = await State(next);
        Assert.Contains("409", health.GetProperty("receive").GetProperty("error").GetString());
        Assert.Contains(health.GetProperty("state").GetProperty("activity").EnumerateArray(),
            x => x.GetProperty("kind").GetString() == "question" && x.GetProperty("chat").GetInt64() == Group12);
        Assert.Empty(health.GetProperty("state").GetProperty("orders").EnumerateArray());
        output.WriteLine("polling stopped, reply HTTP 200: " + sent.GetRawText() + "\n" + health.GetRawText());
    }

    [Fact]
    public async Task OfflineManualReviewPreservesPilotSettlementAndDuplicateGuard()
    {
        using var sandbox = new Sandbox();
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel());
        using var client = Client(host);
        using var demo = await client.PostAsJsonAsync("/api/demo", new { });
        demo.EnsureSuccessStatusCode();
        var initial = await State(client);
        var rows = Rows(initial);
        Assert.Equal(3, rows.Length);
        using var created = await client.PostAsJsonAsync("/api/order", new
        {
            messageId = rows[0].GetProperty("id").GetInt32(), day = Day, amountToman = 800_000_000L, destination = "DEMO-4821"
        });
        created.EnsureSuccessStatusCode();
        var order = await created.Content.ReadFromJsonAsync<JsonElement>();
        var orderId = order.GetProperty("id").GetInt32();
        var first = new { messageId = rows[1].GetProperty("id").GetInt32(), orderId, amountToman = 300_000_000L,
            destination = "DEMO-4821", bank = "TESTBANK", method = "MOCK", reference = "00041", paymentDay = Day, paymentTime = "17:30" };
        using var review = await client.PostAsJsonAsync("/api/review", first);
        review.EnsureSuccessStatusCode();
        var entry = await review.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("00041", entry.GetProperty("reference").GetString());
        Assert.NotEqual(entry.GetProperty("debtDoc").GetString(), entry.GetProperty("creditDoc").GetString());
        var midway = await State(client);
        Assert.Equal(300_000_000L, midway.GetProperty("state").GetProperty("orders")[0].GetProperty("paid").GetInt64());
        using var repeated = await client.PostAsJsonAsync("/api/review", first);
        Assert.Equal(HttpStatusCode.BadRequest, repeated.StatusCode);
        using var second = await client.PostAsJsonAsync("/api/review", new
        {
            messageId = rows[2].GetProperty("id").GetInt32(), orderId, amountToman = 500_000_000L,
            destination = "DEMO-4821", bank = "TESTBANK", method = "MOCK", reference = "00042", paymentDay = Day, paymentTime = "17:45"
        });
        second.EnsureSuccessStatusCode();
        var final = await State(client);
        Assert.Equal(800_000_000L, final.GetProperty("state").GetProperty("orders")[0].GetProperty("paid").GetInt64());
        Assert.Equal(2, final.GetProperty("state").GetProperty("entries").GetArrayLength());
        Assert.Empty(telegram.Sent);
        output.WriteLine("review first HTTP 200, replay 400, second 200: " + final.GetRawText());
    }

    private static HttpClient Client(WebApplicationFactory<Program> host) =>
        host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
    private static async Task<JsonElement> State(HttpClient client) =>
        await client.GetFromJsonAsync<JsonElement>("/api/state");
    private static JsonElement[] Rows(JsonElement state) => state.GetProperty("state").GetProperty("messages").EnumerateArray().ToArray();
    private static JsonElement Row(JsonElement state, long id) => Rows(state).Single(r => r.GetProperty("messageId").GetInt64() == id);
    private static async Task<JsonElement> Until(HttpClient client, Func<JsonElement, bool> condition)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            var state = await State(client);
            if (condition(state)) return state;
            await Task.Delay(50, deadline.Token);
        }
    }

    private static object Update(long update, long chat, long id, string text, string type = "supergroup") =>
        new { update_id = update, message = new { message_id = id, date = Sent, text,
            from = new { id = Owner, is_bot = false }, chat = new { id = chat, type, title = "Synthetic" } } };

    private sealed class Sandbox : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "goldsettle-s01-" + Guid.NewGuid());
        private readonly string? previousConfig = Environment.GetEnvironmentVariable("GOLDSETTLE_CONFIG");
        private readonly PilotSettings settings;
        public string DataPath => settings.DataPath;
        public Sandbox()
        {
            Directory.CreateDirectory(root);
            settings = new PilotSettings
            {
                DataPath = Path.Combine(root, "store"),
                Telegram = new("12345:" + new string('x', 30)),
                Ollama = new("synthetic-model", 12434, 180)
            };
            var config = Path.Combine(root, "fixture.json");
            File.WriteAllText(config, JsonSerializer.Serialize(settings, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            Environment.SetEnvironmentVariable("GOLDSETTLE_CONFIG", config);
            var pilot = new Pilot(settings);
            Assert.True(pilot.TryOwn(Owner, pilot.OwnerCode!));
            pilot.Link(Owner, Group12, "Synthetic", pilot.LinkCode("12"));
            pilot.Link(Owner, Group21, "Synthetic", pilot.LinkCode("21"));
        }
        public WebApplicationFactory<Program> Host(FakeTelegram telegram, FakeModel model) =>
            new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<Telegram>();
                services.RemoveAll<MessageReader>();
                services.AddSingleton(new Telegram(settings, new HttpClient(telegram)));
                services.AddSingleton(new MessageReader(settings, new HttpClient(model)));
            }));
        public void Dispose()
        {
            Environment.SetEnvironmentVariable("GOLDSETTLE_CONFIG", previousConfig);
            Directory.Delete(root, true);
        }
    }

    private sealed class FakeTelegram : HttpMessageHandler
    {
        private readonly ConcurrentQueue<object> updates = new();
        private int stopped;
        private long sequence = 900;
        public ConcurrentQueue<JsonElement> Sent { get; } = new();
        public ConcurrentQueue<long> Offsets { get; } = new();
        public bool StopPolling { get => Volatile.Read(ref stopped) != 0; set => Volatile.Write(ref stopped, value ? 1 : 0); }
        public void Enqueue(object value) => updates.Enqueue(value);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("api.telegram.org", request.RequestUri!.Host);
            var method = request.RequestUri.Segments.Last();
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
            switch (method)
            {
                case "getMe": return Result(new { id = 999, username = "synthetic_bot", can_read_all_group_messages = true });
                case "getWebhookInfo": return Result(new { url = "" });
                case "getUpdates":
                    Offsets.Enqueue(body.GetProperty("offset").GetInt64());
                    await Task.Delay(50, ct);
                    if (StopPolling) return new HttpResponseMessage(HttpStatusCode.Conflict);
                    var batch = new List<object>();
                    while (updates.TryDequeue(out var item)) batch.Add(item);
                    return Result(batch);
                case "sendMessage":
                    Sent.Enqueue(body);
                    return Result(new { message_id = Interlocked.Increment(ref sequence) });
                default: throw new InvalidOperationException("Unexpected fake Telegram operation: " + method);
            }
        }
        private static HttpResponseMessage Result(object result) =>
            new(HttpStatusCode.OK) { Content = JsonContent.Create(new { ok = true, result }) };
    }

    private sealed class FakeModel(bool delayFirst = false) : HttpMessageHandler
    {
        private int calls;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("127.0.0.1", request.RequestUri!.Host);
            Assert.Equal("/api/chat", request.RequestUri.AbsolutePath);
            if (Interlocked.Increment(ref calls) == 1)
            {
                Started.TrySetResult();
                if (delayFirst) await Task.Delay(TimeSpan.FromSeconds(120), ct);
                Finished.TrySetResult();
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { message = new { content = "{\"intent\":\"account\",\"hint\":\"مبلغ مشخص نیست\"}" } })
            };
        }
    }
}
