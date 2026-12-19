using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

if (args.Length > 0 && args[0] == "--stage-legacy")
{
    if (args.Length != 2 || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GOLDSETTLE_STAGE_DB")))
    {
        Console.Error.WriteLine("Use --stage-legacy <copied store.json> with GOLDSETTLE_STAGE_DB targeting a dedicated empty staging database.");
        Environment.ExitCode = 2;
        return;
    }
    try
    {
        var result = LegacyStage.Import(Environment.GetEnvironmentVariable("GOLDSETTLE_STAGE_DB")!, args[1]);
        Console.WriteLine(JsonSerializer.Serialize(result));
    }
    catch (Exception error)
    {
        // Database errors may contain private values. Do not emit connection strings or source data.
        Console.Error.WriteLine($"Staging failed ({error.GetType().Name}); no dispatch was started.");
        Environment.ExitCode = 1;
    }
    return;
}

PilotSettings settings;
try { settings = PilotSettings.Load(AppContext.BaseDirectory); }
catch (PilotException error)
{
    Console.Error.WriteLine(error.Message);
    Environment.ExitCode = 1;
    return;
}

if (args.Length > 0 && args[0] == "--rollback-relational")
{
    try
    {
        if (args.Length != 2 || string.IsNullOrWhiteSpace(settings.StoreConnection)) throw new PilotException("Specify a new empty recovery directory and the active database configuration.");
        using var pilot = new Pilot(settings with { ActivateStagedStore = false });
        pilot.RollbackTo(args[1]);
        Console.WriteLine("Recovery snapshot written; database retired. Reconcile and point configuration to the new directory before launch.");
    }
    catch (Exception error) { Console.Error.WriteLine($"Recovery held ({error.GetType().Name}); reconcile before launch."); Environment.ExitCode = 1; }
    return;
}

var panelUrl = $"http://127.0.0.1:{settings.Panel.Port}";
var localhostOrigin = $"http://localhost:{settings.Panel.Port}";
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(panelUrl);
builder.Services.AddSingleton(settings);
Console.WriteLine($"GoldSettle panel: {panelUrl}");
if (!string.IsNullOrWhiteSpace(settings.Ollama.Model))
    Console.WriteLine($"Ollama endpoint: http://127.0.0.1:{settings.Ollama.Port} · {settings.Ollama.Model}");
Console.WriteLine(string.IsNullOrEmpty(settings.Telegram.Token) ? "Telegram: offline" : "Telegram: configured");
builder.Services.AddSingleton<Pilot>();
builder.Services.AddSingleton<Telegram>();
builder.Services.AddSingleton<MessageReader>();
builder.Services.AddHostedService<Worker>();
var app = builder.Build();
app.Use(async (context, next) =>
{
    var host = context.Request.Host.Host;
    if (host is not ("127.0.0.1" or "localhost"))
    {
        context.Response.StatusCode = 403;
        return;
    }
    if (HttpMethods.IsPost(context.Request.Method) &&
        context.Request.Headers.TryGetValue("Origin", out var origin) &&
        origin != panelUrl && origin != localhostOrigin)
    {
        context.Response.StatusCode = 403;
        return;
    }
    try { await next(); }
    catch (PilotException error)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 400;
        await context.Response.WriteAsJsonAsync(new { error = error.Message });
    }
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/api/state", (Pilot pilot, Telegram telegram, MessageReader reader) =>
{
    var snapshot = pilot.Snapshot();
    var health = telegram.ReceiveHealth;
    return new
    {
        state = new { snapshot.Owner, snapshot.Groups, snapshot.Messages, snapshot.Orders, snapshot.Entries, snapshot.Activity },
        telegram = telegram.Status, bot = telegram.Username, model = reader.Model,
        receive = new
        {
            health.LastPoll, health.Error, pending = snapshot.PendingTelegram.Count,
            health.ReceivedAt,
            persistedAt = snapshot.Activity.LastOrDefault(x => x.Outcome == "دریافت شد")?.At,
            lastAnalysisAt = snapshot.Activity.LastOrDefault(x => x.Kind == "analysis")?.At,
            backlogCount = snapshot.PendingTelegram.Count,
            lastSafeError = health.Error,
            readerState = telegram.ReaderState(health)
        }
    };
});
app.MapPost("/api/link", (CustomerInput input, Pilot pilot) => new { code = pilot.LinkCode(input.Customer) });
app.MapPost("/api/allow", (MemberInput input, Pilot pilot) =>
    pilot.Allow(input.Customer, input.UserId));
app.MapPost("/api/message/{id:int}/analyse", async (int id, Pilot pilot, MessageReader reader, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(reader.Model))
        throw new PilotException("هنگام اجرای GoldSettle نام مدل محلی Ollama را وارد کنید.");
    var message = pilot.TextForAnalysis(id);
    var result = await reader.Classify(message.Text, null, ct);
    pilot.SaveTextAnalysis(message, result.Intent, result.Hint);
    return Results.Ok();
});
app.MapPost("/api/order", async (OrderInput input, Pilot pilot, Telegram telegram, CancellationToken ct) =>
{
    var order = pilot.CreateOrder(input);
    if (order.PayerChat is long chat && telegram.Enabled)
        await telegram.SendOrder(pilot, order, chat, ct);
    return order;
});
app.MapPost("/api/order/{id:int}/send", async (int id, Pilot pilot, Telegram telegram, CancellationToken ct) =>
{
    var order = pilot.Snapshot().Orders.FirstOrDefault(x => x.Id == id) ?? throw new PilotException("دستور پیدا نشد.");
    if (order.PayerChat is not long chat || !telegram.Enabled)
        throw new PilotException("گروه پرداخت‌کننده یا ربات متصل نیست.");
    await telegram.SendOrder(pilot, order, chat, ct);
    return Results.Ok();
});
app.MapPost("/api/review", (ReviewInput input, Pilot pilot) => pilot.Review(input));
app.MapPost("/api/deliver", async (DeliveryInput input, Pilot pilot, Telegram telegram, CancellationToken ct) =>
{
    var delivery = pilot.GetDelivery(input.MessageId);
    if (delivery.Order.ReceiverChat is not long chat || !telegram.Enabled)
        throw new PilotException("گروه معرفی‌کننده یا ربات متصل نیست.");
    await telegram.Deliver(pilot, delivery, chat, ct);
    return Results.Ok();
});
app.MapPost("/api/question", async (QuestionInput input, Pilot pilot, Telegram telegram, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(input.Text) || input.Text.Length > 500)
        throw new PilotException("پرسش باید بین ۱ تا ۵۰۰ نویسه باشد.");
    var row = pilot.QuestionTarget(input.MessageId);
    try
    {
        var result = await telegram.Call("sendMessage", new {
            chat_id = row.ChatId, text = input.Text.Trim(),
            reply_parameters = new { message_id = row.MessageId }
        }, ct);
        pilot.QuestionSent(row.ChatId, result.GetProperty("message_id").GetInt64());
        return Results.Ok();
    }
    catch (TelegramFailure problem) { throw new PilotException(problem.Message); }
});
app.MapPost("/api/demo", (Pilot pilot) => pilot.AddOfflineSample());
app.MapGet("/api/file/{id:int}", (int id, Pilot pilot) =>
{
    var row = pilot.Snapshot().Messages.FirstOrDefault(x => x.Id == id);
    if (row?.File is null) return Results.NotFound();
    var path = Path.Combine(pilot.DataPath, row.File);
    if (!File.Exists(path)) return Results.NotFound();
    return Results.File(path, "application/octet-stream", "receipt-" + id + Path.GetExtension(path));
});
app.Run();

record CustomerInput(string Customer);
record MemberInput(string Customer, long UserId);
record OrderInput(int MessageId, string Day, long AmountToman, string Destination);
record DeliveryInput(int MessageId);
record ReviewInput(int MessageId, int OrderId, long AmountToman, string Destination, string Bank,
                   string Method, string Reference, string PaymentDay, string PaymentTime);

record QuestionInput(int MessageId, string Text);

// Entry point for the isolated integration test host.
public partial class Program { }
