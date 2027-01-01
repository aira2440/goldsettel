using System.Net;
using System.Globalization;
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
        if (settings.Operations.Managed || args.Length != 2 || string.IsNullOrWhiteSpace(settings.StoreConnection)) throw new PilotException("Specify a new empty recovery directory and the active database configuration.");
        using var pilot = new Pilot(settings with { ActivateStagedStore = false });
        pilot.RollbackTo(args[1]);
        Console.WriteLine("Recovery snapshot written; database retired. Reconcile and point configuration to the new directory before launch.");
    }
    catch (Exception error) { Console.Error.WriteLine($"Recovery held ({error.GetType().Name}); reconcile before launch."); Environment.ExitCode = 1; }
    return;
}

if (args.Length > 0 && args[0] == "--provision-owner")
{
    // AUTH-03 (OWNER-DECISIONS §AG / Q-AUTH-10): secure first Owner provisioning at installation
    // only. Host-local one-time CLI (never an HTTP/network/Telegram bootstrap, never daily admin);
    // refuses once any panel account exists. Generated one-time temporary password and recovery
    // codes are shown once on stdout and only protected hashes are persisted.
    if (args.Length != 3)
    {
        Console.Error.WriteLine("Use --provision-owner <username> <displayName> on the installation host while the panel is stopped.");
        Environment.ExitCode = 2;
        return;
    }
    try
    {
        using var pilot = new Pilot(settings);
        var provisioned = pilot.ProvisionInitialOwner(args[1], args[2]);
        Console.WriteLine($"ownerAccountId={provisioned.AccountId:D}");
        Console.WriteLine($"ownerUsername={provisioned.Username}");
        Console.WriteLine($"temporaryPassword={provisioned.TemporaryPassword}");
        for (var index = 0; index < provisioned.RecoveryCodes.Count; index++)
            Console.WriteLine($"recoveryCode.{index + 1:D2}={provisioned.RecoveryCodes[index]}");
        Console.WriteLine("Shown once; store these values securely. Only protected hashes are persisted.");
    }
    catch (Exception error)
    {
        Console.Error.WriteLine($"Owner provisioning refused ({error.GetType().Name}): {error.Message}");
        Environment.ExitCode = 1;
    }
    return;
}

var panelUrl = $"http://127.0.0.1:{settings.Panel.Port}";
var localhostOrigin = $"http://localhost:{settings.Panel.Port}";
var builder = WebApplication.CreateBuilder(args);
// Hosting's informational request log includes query values such as tracking and evidence tickets.
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
if (settings.Operations.Managed)
{
    builder.Logging.AddFilter("Microsoft", LogLevel.None);
    builder.Logging.AddFilter("Npgsql", LogLevel.None);
}
builder.WebHost.UseUrls(panelUrl);
builder.Services.AddSingleton(settings);
Console.WriteLine($"GoldSettle panel: {panelUrl}");
if (!string.IsNullOrWhiteSpace(settings.Ollama.Model))
    Console.WriteLine($"Ollama endpoint: http://127.0.0.1:{settings.Ollama.Port}");
Console.WriteLine(string.IsNullOrEmpty(settings.Telegram.Token) ? "Telegram: offline" : "Telegram: configured");
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<PanelIdentity>();
builder.Services.AddSingleton<CustomerAppIdentity>();
builder.Services.AddSingleton<DossierLinks>();
builder.Services.AddSingleton<ISensitiveApproval, TelegramSensitiveApproval>();
builder.Services.AddSingleton<PolicyFakeBalances>();
builder.Services.AddSingleton<IKimiaBalances>(provider => provider.GetRequiredService<PolicyFakeBalances>());
builder.Services.AddSingleton<IKimiaLookup>(provider => provider.GetRequiredService<PolicyFakeBalances>());
builder.Services.AddSingleton<IKimiaPosting>(provider => provider.GetRequiredService<PolicyFakeBalances>());
builder.Services.AddSingleton<Pilot>();
builder.Services.AddSingleton<Telegram>();
builder.Services.AddSingleton<MessageReader>();
builder.Services.AddSingleton(provider =>
{
    var ocr = provider.GetRequiredService<PilotSettings>().Ocr;
    var tools = new LocalReceiptTools(ocr);
    return new ReceiptReader(ocr, tools, tools);
});
builder.Services.AddHostedService<Worker>();
builder.Services.AddHostedService<SettlementScheduleWorker>();
builder.Services.AddHostedService<PaymentPostingWorker>();
var app = builder.Build();
app.Use(async (context, next) =>
{
    var host = context.Request.Host.Host;
    if (host is not ("127.0.0.1" or "localhost"))
    {
        context.Response.StatusCode = 403;
        return;
    }
    if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) &&
        context.Request.Headers.TryGetValue("Origin", out var origin) &&
        (settings.Operations.Managed ? origin != settings.Operations.PanelOrigin : origin != panelUrl && origin != localhostOrigin))
    {
        context.Response.StatusCode = 403;
        return;
    }
    try { await next(); }
    catch (AppNotFound)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 404;
    }
    catch (PanelApprovalNotFound)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 404;
        await context.Response.WriteAsJsonAsync(new { error = "درخواست تأیید یافت نشد." });
    }
    catch (PanelApprovalConflict error)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 409;
        await context.Response.WriteAsJsonAsync(new { error = error.Message });
    }
    catch (PanelAccountNotFound)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 404;
        await context.Response.WriteAsJsonAsync(new { error = "حساب پنل یافت نشد." });
    }
    catch (PanelAccountConflict error)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 409;
        await context.Response.WriteAsJsonAsync(new { error = error.Message });
    }
    catch (ScopeDenied)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 403;
        await context.Response.WriteAsJsonAsync(new { error = (context.Request.Path == "/api/link" || context.Request.Path.Value?.EndsWith("/groups/link", StringComparison.Ordinal) == true) ? "دسترسی لازم برای اتصال گروه را ندارید." : "دسترسی مجاز نیست." });
    }
    catch (PanelAuthUnauthorized error)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 401;
        await context.Response.WriteAsJsonAsync(new { error = error.Message });
    }
    catch (CustomerConflict)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 409;
        await context.Response.WriteAsJsonAsync(new { error = "کد مشتری تکراری است یا نسخه یا کلید درخواست تغییر کرده است. اطلاعات را دوباره بخوانید." });
    }
    catch (ReceiveConflict)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 409;
        await context.Response.WriteAsJsonAsync(new { error = "نسخهٔ درخواست یا کلید افزایش با دادهٔ فعلی سازگار نیست." });
    }
    catch (AllocationConflict)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 409;
        await context.Response.WriteAsJsonAsync(new { error = "برنامه، ظرفیت یا نسخهٔ رزرو تغییر کرده است. پیشنهاد تازه بگیرید." });
    }
    catch (PolicyConflict)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 409;
        await context.Response.WriteAsJsonAsync(new { error = "دامنه یا نسخهٔ سیاست تغییر کرده است. پیش‌نمایش را دوباره بگیرید." });
    }
    catch (ReviewConflict)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 409;
        await context.Response.WriteAsJsonAsync(new { error = "نسخه، واگذاری یا ظرفیت صف تغییر کرده است. صف را دوباره بخوانید." });
    }
    catch (RecoveryConflict)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 409;
        await context.Response.WriteAsJsonAsync(new { error = "تطبیق نسخهٔ بازیابی یا نتیجهٔ ثبت کامل نیست." });
    }
    catch (ReleaseConflict)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 409;
        await context.Response.WriteAsJsonAsync(new { error = "تأیید مدیر، تصمیم انتشار، تطبیق مغایرت یا اثرانگشت وضعیت برای این عملیات کامل نیست." });
    }
    catch (TradeConflict)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 409;
        await context.Response.WriteAsJsonAsync(new { error = "وضعیت، نسخه یا شناسهٔ گنجینهٔ معامله با درخواست سازگار نیست. معامله را دوباره بخوانید." });
    }
    catch (ObligationShareConflict)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 409;
        await context.Response.WriteAsJsonAsync(new { error = "سهم‌های تعهد با مبلغ فیش یا مشتری مستقیم سازگار نیست. فیش را دوباره بررسی کنید." });
    }
    catch (CreditConflict)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 409;
        await context.Response.WriteAsJsonAsync(new { error = "نسخهٔ سقف اعتبار یا هم‌ترازی کیمیا تغییر کرده است. اطلاعات را دوباره بخوانید." });
    }
    catch (NettingConflict)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 409;
        await context.Response.WriteAsJsonAsync(new { error = "وضعیت، نسخه یا بخش آزاد پیشنهاد تهاتر تغییر کرده است. پیشنهاد یا تعهدها را دوباره بخوانید." });
    }
    catch (AllocationCriteriaConflict)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 409;
        await context.Response.WriteAsJsonAsync(new { error = "نسخهٔ معیارهای تخصیص تغییر کرده است. پیش‌نمایش را دوباره بگیرید." });
    }
    catch (PilotException error)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 400;
        await context.Response.WriteAsJsonAsync(new { error = error.Message });
    }
    catch (StaffConflict error)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = 409;
        await context.Response.WriteAsJsonAsync(new { error = error.Message });
    }
    catch (GroupConflictException error)
    {
        if (context.Response.HasStarted) throw;
        context.Response.StatusCode = error.StatusCode;
        if (error.Conflict is null) await context.Response.WriteAsJsonAsync(new { error = error.Message });
        else await context.Response.WriteAsJsonAsync(new { error = error.Message, conflict = error.Conflict });
    }
    catch (Exception error) when (settings.Operations.Managed && !context.RequestAborted.IsCancellationRequested)
    {
        Console.Error.WriteLine($"Request failed ({error.GetType().Name}).");
        if (context.Response.HasStarted) { context.Abort(); return; }
        context.Response.StatusCode = 500;
    }
});
app.UseRouting();
app.Use(async (context, next) =>
{
    if (!context.Request.Path.StartsWithSegments("/api")) { await next(); return; }
    context.Response.Headers.CacheControl = "no-store";
    if (context.GetEndpoint()?.Metadata.GetMetadata<AppAccess>() is not null)
    {
        var customer = context.RequestServices.GetRequiredService<CustomerAppIdentity>().Authenticate(context.Request.Headers.Authorization);
        if (customer is null) { context.Response.StatusCode = 401; return; }
        if (!HttpMethods.IsGet(context.Request.Method) &&
            context.RequestServices.GetRequiredService<Pilot>().RecoveryHeld)
        { context.Response.StatusCode = 503; return; }
        context.Items[typeof(AppAccount)] = customer;
        await next();
        return;
    }
    var endpoint = context.GetEndpoint();
    // AUTH-02: new /api/auth endpoints. Login is anonymous; session/logout/password-change accept
    // only an in-memory panel session token and never a legacy 64-character access key.
    if (endpoint?.Metadata.GetMetadata<PanelAuthPublic>() is not null)
    {
        await next();
        return;
    }
    var pilot = context.RequestServices.GetRequiredService<Pilot>();
    if (endpoint?.Metadata.GetMetadata<PanelSessionAccess>() is not null)
    {
        var authenticated = pilot.AuthenticatePanelSession(context.Request.Headers.Authorization);
        if (authenticated is null) { await PanelUnauthorized(context); return; }
        context.Items[typeof(StaffAccount)] = authenticated.Actor;
        context.Items[typeof(PanelSessionContext)] = authenticated.Session;
        await next();
        return;
    }
    var access = endpoint?.Metadata.GetMetadata<PanelAccess>();
    if (access is null) { context.Response.StatusCode = 404; return; }
    StaffAccount? actor;
    PanelSessionContext? session = null;
    if (PanelAuth.IsPanelSessionHeader(context.Request.Headers.Authorization))
    {
        // A session-prefixed token resolves only in the in-memory session registry; an invalid,
        // expired, revoked or post-restart token is a generic 401 and never falls back to legacy keys.
        var authenticated = pilot.AuthenticatePanelSession(context.Request.Headers.Authorization);
        if (authenticated is null) { await PanelUnauthorized(context); return; }
        actor = authenticated.Actor;
        session = authenticated.Session;
        context.Items[typeof(PanelSessionContext)] = session;
    }
    else
    {
        // Existing 64-character access-key path: unchanged until AUTH-08.
        actor = context.RequestServices.GetRequiredService<PanelIdentity>().Authenticate(context.Request.Headers.Authorization);
        if (actor is null) { context.Response.StatusCode = 401; return; }
    }
    // Forced password-change gate: while the one-time temporary password must be changed, only
    // GET /api/auth/session, POST /api/auth/password/change and POST /api/auth/logout are permitted.
    if (session is not null && session.MustChangePassword)
    {
        context.Response.StatusCode = 403;
        await context.Response.WriteAsJsonAsync(new { passwordChangeRequired = true, error = PanelAuth.PasswordChangeRequiredMessage });
        return;
    }
    if (access.Roles.Length > 0 && !access.Roles.Contains(actor.Role))
    {
        pilot.RejectPanel(actor.TelegramId);
        throw new ScopeDenied();
    }
    if (actor.Role == StaffRole.Owner && !pilot.IsOwner(actor.TelegramId)) throw new ScopeDenied();
    if (!settings.ManagerCommandsEnabled && context.Request.Path.StartsWithSegments("/api/policies") &&
        HttpMethods.IsPost(context.Request.Method)) throw new ScopeDenied();
    if (pilot.RecoveryHeld &&
        (access.Sensitive || !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method)) &&
        context.GetEndpoint()?.Metadata.GetMetadata<RecoveryAction>() is null)
    { context.Response.StatusCode = 503; return; }
    if (access.Sensitive &&
        !await context.RequestServices.GetRequiredService<ISensitiveApproval>().AuthorizeAsync(context, actor))
    {
        if (context.Response.HasStarted) return;
        throw new ScopeDenied();
    }
    context.Items[typeof(StaffAccount)] = actor;
    await next();
});

static Task PanelUnauthorized(HttpContext context)
{
    context.Response.StatusCode = 401;
    return context.Response.WriteAsJsonAsync(new { error = PanelAuth.UnauthorizedMessage });
}

app.UseDefaultFiles();
app.UseStaticFiles();

static StaffAccount Actor(HttpContext context) => (StaffAccount)context.Items[typeof(StaffAccount)]!;
var owner = new PanelAccess(false, StaffRole.Owner);
var ownerSensitive = new PanelAccess(true, StaffRole.Owner);
var review = new PanelAccess(false, StaffRole.Owner, StaffRole.Operator, StaffRole.Accountant);
var reviewSensitive = new PanelAccess(true, StaffRole.Owner, StaffRole.Operator, StaffRole.Accountant);

static AppAccount CustomerActor(HttpContext context) => (AppAccount)context.Items[typeof(AppAccount)]!;
app.MapGet("/health/live", () => Results.NoContent());
app.MapGet("/health/ready", (Pilot pilot, Telegram telegram) =>
    pilot.RecoveryHeld || !pilot.StoreReady || telegram.ReaderState(telegram.ReceiveHealth) is "error" or "stalled" or "starting"
        ? Results.StatusCode(503) : Results.NoContent());
app.MapGet("/ops/metrics", (Pilot pilot, Telegram telegram) =>
{
    var metrics = pilot.OperationalMetrics().Select(m => $"{m.Key} {m.Value.ToString(CultureInfo.InvariantCulture)}");
    var reader = telegram.ReaderState(telegram.ReceiveHealth);
    return Results.Text(string.Join("\n", metrics.Append(
        $"goldsettle_telegram_receive_unhealthy {(reader is "error" or "stalled" or "starting" ? 1 : 0)}")) + "\n",
        "text/plain; version=0.0.4");
});
app.MapGet("/api/operations/recovery", (HttpContext context, Pilot pilot) => pilot.ReadRecovery(Actor(context))).WithMetadata(owner);
app.MapPost("/api/operations/recovery/resume", (RecoveryResume input, HttpContext context, Pilot pilot) =>
{
    pilot.ResumeRecovery(Actor(context), input);
    return Results.NoContent();
}).WithMetadata(owner, new RecoveryAction());

// AUTH-02 — username/password panel login and in-memory session backend core.
// No legacy 64-character key field/fallback, no second role picker/challenge, no scope/approval
// fields and no Telegram dependency for login. Sign-in authorizes exactly one selected role per
// session; changing role requires logout and a new login.
app.MapPost("/api/auth/login", async (HttpContext context, Pilot pilot) =>
{
    var input = PanelAuthRequests.ParseLogin(await PanelAuthRequests.ReadObjectAsync(context));
    return Results.Json(pilot.PanelLogin(input.Username, input.Password, input.Role));
}).WithMetadata(new PanelAuthPublic());
app.MapGet("/api/auth/session", (HttpContext context, Pilot pilot) =>
    Results.Json(pilot.PanelSessionView((PanelSessionContext)context.Items[typeof(PanelSessionContext)]!)))
    .WithMetadata(new PanelSessionAccess());
app.MapPost("/api/auth/password/change", async (HttpContext context, Pilot pilot) =>
{
    var session = (PanelSessionContext)context.Items[typeof(PanelSessionContext)]!;
    var input = PanelAuthRequests.ParsePasswordChange(await PanelAuthRequests.ReadObjectAsync(context));
    return Results.Json(pilot.PanelChangePassword(session.SessionId, input.CurrentPassword, input.NewPassword));
}).WithMetadata(new PanelSessionAccess());
app.MapPost("/api/auth/logout", async (HttpContext context, Pilot pilot) =>
{
    var session = (PanelSessionContext)context.Items[typeof(PanelSessionContext)]!;
    await PanelAuthRequests.ValidateEmptyObjectAsync(context);
    pilot.PanelLogout(session.SessionId);
    return Results.NoContent();
}).WithMetadata(new PanelSessionAccess());
// AUTH-03: anonymous one-time-code Owner recovery (Owner-primary active account only; generic 401;
// no legacy key fallback; Manager/non-Owner/inactive accounts cannot use it; no provisioning route).
app.MapPost("/api/auth/recover-owner", async (HttpContext context, Pilot pilot) =>
{
    var input = PanelAuthRequests.ParseOwnerRecovery(await PanelAuthRequests.ReadObjectAsync(context));
    return Results.Json(pilot.PanelRecoverOwner(input.Username, input.RecoveryCode, input.NewPassword));
}).WithMetadata(new PanelAuthPublic());

var customerApp = app.MapGroup("/api/customer-app").WithMetadata(new AppAccess());
customerApp.MapGet("/me", (HttpContext context, Pilot pilot) => pilot.AppHome(CustomerActor(context)));
customerApp.MapGet("/orders/{id:int}", (int id, HttpContext context, Pilot pilot) => pilot.AppOrderStatus(CustomerActor(context), id));
customerApp.MapGet("/orders/{id:int}/instruction", (int id, HttpContext context, Pilot pilot) => pilot.AppCopyInstruction(CustomerActor(context), id));
customerApp.MapPost("/orders/{id:int}/receipts", async (int id, AppUpload input, HttpContext context, Pilot pilot,
    ReceiptReader reader, CancellationToken ct) =>
{
    var actor = CustomerActor(context);
    var attached = pilot.AppAttach(actor, id, input);
    await pilot.AppReadReceipt(actor, attached.Id, reader, ct);
    return attached;
});
customerApp.MapPost("/orders/{id:int}/actions", (int id, AppAction input, HttpContext context, Pilot pilot) =>
    pilot.AppSubmitAction(CustomerActor(context), id, input));
customerApp.MapPost("/requests", (AppRequest input, HttpContext context, Pilot pilot) => pilot.AppCreateRequest(CustomerActor(context), input));
customerApp.MapGet("/balance", (DateOnly due, HttpContext context, Pilot pilot, CancellationToken ct) =>
    pilot.AppBalances(CustomerActor(context), due, ct));
customerApp.MapGet("/assistant", (string topic, int? id, HttpContext context, Pilot pilot) =>
    pilot.AppAssistant(CustomerActor(context), topic, id));

app.MapPost("/api/approvals/{approvalId:guid}/cancel", (Guid approvalId, HttpContext context, Pilot pilot) =>
{
    pilot.CancelPanelApproval(Actor(context), approvalId);
    return Results.NoContent();
}).WithMetadata(new PanelAccess(false));

// APR-01 (revision 4.17): in-panel independent approval channel backend. Only an authenticated
// second-actor Manager panel session (never a legacy 64-character key, never the requester's own
// account) may list, approve or reject a pending exact-intent challenge; the requester then retries
// the original sensitive request with X-GoldSettle-Approval and the existing exact-intent path
// re-authorizes and consumes it once. Existing Telegram approval and the cancel route above are unchanged.
static PanelSessionContext PanelApprovalSession(HttpContext context) =>
    context.Items[typeof(PanelSessionContext)] as PanelSessionContext ?? throw new ScopeDenied();
app.MapGet("/api/approvals/inbox", (HttpContext context, Pilot pilot) =>
    Results.Json(new { items = pilot.PanelApprovalInbox(PanelApprovalSession(context)) }))
    .WithMetadata(new PanelAccess(false));
app.MapPost("/api/approvals/{approvalId:guid}/approve", async (Guid approvalId, HttpContext context, Pilot pilot) =>
{
    await PanelApprovalRequests.ValidateApproveAsync(context);
    pilot.ApprovePanelApproval(PanelApprovalSession(context), approvalId);
    return Results.NoContent();
}).WithMetadata(new PanelAccess(false));
app.MapPost("/api/approvals/{approvalId:guid}/reject", async (Guid approvalId, HttpContext context, Pilot pilot) =>
{
    var reason = await PanelApprovalRequests.ParseRejectAsync(context);
    pilot.RejectPanelApproval(PanelApprovalSession(context), approvalId, reason);
    return Results.NoContent();
}).WithMetadata(new PanelAccess(false));

app.MapGet("/api/state", (HttpContext context, Pilot pilot, Telegram telegram, MessageReader reader) =>
{
    var actor = Actor(context);
    var health = telegram.ReceiveHealth;
    if (actor.Role is StaffRole.Support or StaffRole.Manager)
        return (object)new { role = actor.Role.ToString().ToLowerInvariant(), receive = new { readerState = telegram.ReaderState(health) } };
    var snapshot = pilot.ScopedSnapshot(actor);
    var isOwner = actor.Role == StaffRole.Owner;
    return (object)new
    {
        role = actor.Role.ToString().ToLowerInvariant(),
        state = new { snapshot.Owner, snapshot.Groups, snapshot.Messages, snapshot.Orders, snapshot.Entries, snapshot.Activity, receiveRequests = snapshot.ReceiveRequests.Select(Pilot.ReceiveView), bindings = isOwner ? snapshot.Bindings : null },
        customerCodes = isOwner ? pilot.CustomerCodes : null,
        memberAlerts = actor.Role is StaffRole.Owner or StaffRole.Operator ? pilot.UnacknowledgedMemberAlertCount(actor) : (int?)null,
        telegram = isOwner ? telegram.Status : null, bot = isOwner ? telegram.Username : null, model = isOwner ? reader.Model : null, proposalFilling = settings.Ollama.ProposalFilling, receiveApprovalsEnabled = settings.ReceiveApprovalsEnabled, allocationEnabled = isOwner && settings.AllocationEnabled,
        instructionDispatchEnabled = isOwner && settings.InstructionDispatchEnabled,
        receive = isOwner ? new
        {
            health.LastPoll, health.Error, pending = snapshot.PendingTelegram.Count,
            health.ReceivedAt,
            persistedAt = snapshot.Activity.LastOrDefault(x => x.Outcome == "دریافت شد")?.At,
            lastAnalysisAt = snapshot.Activity.LastOrDefault(x => x.Kind == "analysis")?.At,
            backlogCount = snapshot.PendingTelegram.Count,
            lastSafeError = health.Error,
            readerState = telegram.ReaderState(health)
        } : null
    };
}).WithMetadata(new PanelAccess(false));
var policyReaders = new PanelAccess(false, StaffRole.Owner, StaffRole.Manager, StaffRole.Operator, StaffRole.Accountant);
app.MapGet("/api/dashboard", (string? customer, DateOnly? from, DateOnly? to, string? metric, int? page, int? pageSize,
    HttpContext context, Pilot pilot) => pilot.Dashboard(Actor(context), customer, from, to, metric, page ?? 1, pageSize ?? 25)).WithMetadata(policyReaders);
app.MapGet("/api/manager-reports", (DateOnly? day, HttpContext context, Pilot pilot) =>
    pilot.ManagerReportView(Actor(context), day)).WithMetadata(new PanelAccess(false, StaffRole.Owner, StaffRole.Manager));
// D07U — S-11 fixed six-field creditor copy preview (Q-11/C-01): read-only, existing Owner/Manager
// role gate + existing customer scope only; no policy settings route, no financial effect.
app.MapGet("/api/creditor-copy/preview", (string? customer, HttpContext context, Pilot pilot) =>
    pilot.CreditorCopyPreview(Actor(context), customer)).WithMetadata(new PanelAccess(false, StaffRole.Owner, StaffRole.Manager));
var commandAccess = new PanelAccess(false, StaffRole.Manager);
app.MapPost("/api/policies/text-preview", (ManagerCommandInput input, HttpContext context, Pilot pilot) =>
    pilot.PreviewManagerText(Actor(context), input)).WithMetadata(commandAccess);
app.MapPost("/api/policies/voice-transcript", (ManagerVoiceInput input, HttpContext context, Pilot pilot,
    MessageReader reader, CancellationToken ct) => pilot.ReadManagerVoice(Actor(context), input, reader, ct))
    .WithMetadata(commandAccess, new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(2_900_000));
app.MapGet("/api/policies", (string customer, DateOnly due, HttpContext context, Pilot pilot) =>
    pilot.PolicyStatus(Actor(context), customer, due)).WithMetadata(policyReaders);
app.MapGet("/api/balances", (string customer, DateOnly due, KimiaAsset asset, HttpContext context, Pilot pilot, CancellationToken ct) =>
{
    if (!Enum.IsDefined(asset)) throw new PilotException("نوع دارایی معتبر نیست.");
    return pilot.BalanceStatus(Actor(context), customer, new(due, asset), ct);
}).WithMetadata(policyReaders);
app.MapPost("/api/policies/preview", (PolicyDraft input, HttpContext context, Pilot pilot) =>
    pilot.PreviewPolicy(Actor(context), input)).WithMetadata(new PanelAccess(false, StaffRole.Manager));
app.MapPost("/api/policies/confirm", (PolicyConfirmation input, HttpContext context, Pilot pilot) =>
    pilot.ConfirmPolicy(Actor(context), input.Preview)).WithMetadata(new PanelAccess(true, StaffRole.Manager),
        new PanelOperation("تأیید فرمان مدیر"));
app.MapGet("/api/customers", ([AsParameters] CustomerListFilter filter, HttpContext context, Pilot pilot) =>
    pilot.ListCustomers(Actor(context), filter)).WithMetadata(owner);
app.MapGet("/api/customers/{id:guid}", (Guid id, HttpContext context, Pilot pilot) =>
    pilot.GetCustomer(Actor(context), id)).WithMetadata(owner);
app.MapPost("/api/customers", (CustomerDraft input, HttpContext context, Pilot pilot) =>
    pilot.CreateCustomer(Actor(context), input)).WithMetadata(owner);
app.MapPut("/api/customers/{id:guid}", (Guid id, CustomerDraft input, HttpContext context, Pilot pilot) =>
    pilot.EditCustomer(Actor(context), id, input)).WithMetadata(owner);
app.MapPost("/api/customers/{id:guid}/status", (Guid id, CustomerStatusInput input, HttpContext context, Pilot pilot) =>
    pilot.WithCustomerApproval(context, id, () => pilot.ChangeCustomerStatus(Actor(context), id, input)))
    .WithMetadata(ownerSensitive, new CustomerApprovalScope(CustomerApprovalAction.Status));
app.MapPost("/api/customers/{id:guid}/approval/{approvalId:guid}/cancel", (Guid id, Guid approvalId, HttpContext context, Pilot pilot) =>
{
    pilot.CancelCustomerApproval(Actor(context), id, approvalId);
    return Results.NoContent();
}).WithMetadata(owner);
app.MapGet("/api/customers/{id:guid}/groups", (Guid id, HttpContext context, Pilot pilot) =>
    pilot.CustomerGroups(Actor(context), id)).WithMetadata(owner);
app.MapPost("/api/customers/{id:guid}/groups/link", (Guid id, GroupInput input, HttpContext context, Pilot pilot) =>
    new { code = pilot.CustomerLink(Actor(context), id, input.ChatId), expiresIn = 300 }).WithMetadata(owner);
app.MapPost("/api/customers/{id:guid}/groups/revoke", (Guid id, GroupInput input, HttpContext context, Pilot pilot) =>
{
    return pilot.WithCustomerApproval(context, id, () =>
    {
        pilot.CustomerRevoke(Actor(context), id, input.ChatId, input.ExpectedVersion);
        return Results.NoContent();
    });
}).WithMetadata(ownerSensitive, new CustomerApprovalScope(CustomerApprovalAction.GroupRevoke));
app.MapPost("/api/customers/{id:guid}/groups/discovery", (Guid id, HttpContext context, Pilot pilot, Telegram telegram) =>
    telegram.Enabled ? pilot.StartDiscovery(Actor(context), id) : throw new PilotException("تلگرام آفلاین است؛ اتصال ربات را بررسی کنید.")).WithMetadata(owner);
app.MapGet("/api/customers/{id:guid}/groups/discovery/{discoveryId:guid}", (Guid id, Guid discoveryId, HttpContext context, Pilot pilot) =>
    pilot.ReadDiscovery(Actor(context), id, discoveryId)).WithMetadata(owner);
app.MapPost("/api/customers/{id:guid}/groups/discovery/{discoveryId:guid}/confirm", (Guid id, Guid discoveryId, HttpContext context, Pilot pilot) =>
    pilot.ConfirmDiscovery(Actor(context), id, discoveryId)).WithMetadata(owner);
app.MapGet("/api/customers/{id:guid}/representatives", (Guid id, HttpContext context, Pilot pilot) =>
    pilot.RepresentativesFor(Actor(context), id)).WithMetadata(owner);
app.MapPost("/api/customers/{id:guid}/representatives", (Guid id, RepresentativeDraft input, HttpContext context, Pilot pilot) =>
    pilot.CreateRepresentative(Actor(context), id, input)).WithMetadata(owner);
app.MapPut("/api/customers/{id:guid}/representatives/{repId:guid}", (Guid id, Guid repId, RepresentativeDraft input, HttpContext context, Pilot pilot) =>
    pilot.WithCustomerApproval(context, id, () => pilot.EditRepresentative(Actor(context), id, repId, input)))
    .WithMetadata(ownerSensitive, new CustomerApprovalScope(CustomerApprovalAction.RepresentativeEdit));
app.MapPost("/api/customers/{id:guid}/representatives/{repId:guid}/grant", (Guid id, Guid repId, RepresentativeCommand input, HttpContext context, Pilot pilot) =>
    pilot.WithCustomerApproval(context, id, () => pilot.ChangeRepresentativeAccess(Actor(context), id, repId, input, true)))
    .WithMetadata(ownerSensitive, new CustomerApprovalScope(CustomerApprovalAction.RepresentativeGrant));
app.MapPost("/api/customers/{id:guid}/representatives/{repId:guid}/revoke", (Guid id, Guid repId, RepresentativeCommand input, HttpContext context, Pilot pilot) =>
    pilot.WithCustomerApproval(context, id, () => pilot.ChangeRepresentativeAccess(Actor(context), id, repId, input, false)))
    .WithMetadata(ownerSensitive, new CustomerApprovalScope(CustomerApprovalAction.RepresentativeRevoke));
app.MapGet("/api/customers/{id:guid}/history", (Guid id, [AsParameters] CustomerHistoryFilter filter, HttpContext context, Pilot pilot) =>
    pilot.CustomerHistory(Actor(context), id, filter, audit: true)).WithMetadata(owner);
var dossier = app.MapGroup("/api/customers/{id:guid}/dossier").WithMetadata(owner);
dossier.MapGet("", (Guid id, [AsParameters] DossierFilter filter, HttpContext context, Pilot pilot, DossierLinks links, PilotSettings settings) =>
    pilot.ReadDossier(Actor(context), id, filter, links) with { ExportsEnabled = settings.DossierExportsEnabled });
dossier.MapGet("/export", (Guid id, [AsParameters] DossierFilter filter, string format, HttpContext context, Pilot pilot, PilotSettings settings) =>
{
    var file = pilot.ExportDossier(Actor(context), id, filter, format, settings.DossierExportsEnabled);
    return Results.File(file.Bytes, file.ContentType, file.Name);
});
dossier.MapGet("/evidence", async (Guid id, string ticket, HttpContext context, Pilot pilot, DossierLinks links, ISensitiveApproval approval) =>
{
    var actor = Actor(context);
    var reference = links.Open(ticket);
    pilot.ReadDossierEvidence(actor, id, reference, download: false);
    if (!await approval.AuthorizeAsync(context, actor))
        return context.Response.HasStarted ? Results.Empty : Results.StatusCode(403);
    return pilot.WithPanelApproval(context, () => pilot.ReadDossierEvidence(actor, id, reference, download: true));
}).WithMetadata(new PanelOperation("مشاهدهٔ اصل مدرک پرونده"));
app.MapGet("/api/customers/{id:guid}/balances", (Guid id, DateOnly due, HttpContext context, Pilot pilot, CancellationToken ct) =>
    pilot.CustomerBalances(Actor(context), id, due, ct)).WithMetadata(owner);
app.MapPost("/api/link", (CustomerInput input, HttpContext context, Pilot pilot) =>
    new { code = pilot.LinkCode(Actor(context), input.Customer, CustomerIdentifiers.GroupId(input.ChatId)) }).WithMetadata(owner);
app.MapPost("/api/allow", (MemberInput input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.Allow(Actor(context), input.ChatId, input.UserId, input.Role))).WithMetadata(ownerSensitive, new PanelOperation("عضویت کارکنان"));
app.MapPost("/api/customer-sender", (CustomerSenderInput input, HttpContext context, Pilot pilot) =>
{
    pilot.WithPanelApproval(context, () => pilot.SetCustomerSender(Actor(context), input.ChatId, input.UserId, input.Enabled));
    return Results.Ok();
}).WithMetadata(ownerSensitive, new PanelOperation("دسترسی فرستنده"));
var memberReaders = new PanelAccess(false, StaffRole.Owner, StaffRole.Operator);
app.MapGet("/api/groups/{chatId:long}/members", (long chatId, string? search, string? status, string? page, string? pageSize,
    HttpContext context, Pilot pilot) =>
    pilot.ListMembers(Actor(context), chatId, search, status,
        int.TryParse(page, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pageNumber) ? pageNumber : 1,
        int.TryParse(pageSize, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sizeNumber) ? sizeNumber : 25)).WithMetadata(memberReaders);
// C11D — read-only member identity classification and three-plane access read model. No mutation,
// no access granted; the Owner-only access route never exposes token hashes, keys or credentials.
app.MapGet("/api/groups/{chatId:long}/members/{userId:long}/access", (long chatId, long userId,
    HttpContext context, Pilot pilot) => pilot.MemberAccess(Actor(context), chatId, userId)).WithMetadata(owner);
app.MapGet("/api/access/roles", () => Pilot.AccessRolesCatalog())
    .WithMetadata(new PanelAccess(false, StaffRole.Owner, StaffRole.Operator));
app.MapPost("/api/groups/{chatId:long}/members/refresh", async (long chatId, HttpContext context, Pilot pilot, Telegram telegram, CancellationToken ct) =>
{
    var actor = Actor(context);
    pilot.RequireMemberGroupOwner(actor, chatId);
    JsonElement admins;
    try { admins = await telegram.Call("getChatAdministrators", new { chat_id = chatId }, ct); }
    catch (TelegramFailure) { throw new PilotException("دریافت فهرست مدیران از تلگرام ناموفق بود."); }
    return pilot.ApplyMemberRefresh(actor, chatId, admins);
}).WithMetadata(owner);
app.MapPost("/api/groups/{chatId:long}/members/{userId:long}/role", (long chatId, long userId, MemberRoleInput input,
    HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.AssignMemberRole(Actor(context), chatId, userId, input.Role)))
    .WithMetadata(ownerSensitive, new PanelOperation("تعیین نقش عضو"));
app.MapPost("/api/groups/{chatId:long}/members/{userId:long}/sender-access", (long chatId, long userId, MemberSenderInput input,
    HttpContext context, Pilot pilot) =>
{
    pilot.WithPanelApproval(context, () => pilot.SetMemberSenderAccess(Actor(context), chatId, userId, input.Enabled));
    return Results.Ok();
}).WithMetadata(ownerSensitive, new PanelOperation("دسترسی فرستنده"));
app.MapGet("/api/member-events", (string? unacknowledged, HttpContext context, Pilot pilot) =>
    pilot.ListMemberEvents(Actor(context), bool.TryParse(unacknowledged, out var onlyUnacknowledged) ? onlyUnacknowledged : null)).WithMetadata(memberReaders);
app.MapPost("/api/member-events/{id:guid}/ack", (Guid id, HttpContext context, Pilot pilot) =>
    pilot.AcknowledgeMemberEvent(Actor(context), id)).WithMetadata(memberReaders);
app.MapPost("/api/groups/{chatId:long}/members/{userId:long}/customer-link", (long chatId, long userId, MemberLinkInput input,
    HttpContext context, Pilot pilot) =>
    pilot.LinkMemberCustomer(Actor(context), chatId, userId, input.CustomerId, input.ExpectedVersion)).WithMetadata(owner);
app.MapPost("/api/groups/{chatId:long}/members/{userId:long}/representative", (long chatId, long userId, RepresentativeDraft input,
    HttpContext context, Pilot pilot) =>
    pilot.RegisterMemberRepresentative(Actor(context), chatId, userId, input)).WithMetadata(owner);
// C11E — member-scoped representative access grant/revoke through the existing Telegram-based
// independent approval challenge (grant/revoke scope selected from the body action). Existing
// representative semantics/audit/history are preserved; conflict members fail closed.
app.MapPost("/api/groups/{chatId:long}/members/{userId:long}/representative-access",
    (long chatId, long userId, MemberRepresentativeAccessInput input, HttpContext context, Pilot pilot) =>
    {
        var actor = Actor(context);
        var customerId = pilot.RequireMemberRouteCustomer(actor, chatId);
        return pilot.WithCustomerApproval(context, customerId,
            () => pilot.ChangeMemberRepresentativeAccess(actor, chatId, userId, input));
    })
    .WithMetadata(ownerSensitive, new CustomerApprovalScope(CustomerApprovalAction.RepresentativeGrant));
app.MapPost("/api/groups/{chatId:long}/member-enrollment", (long chatId, HttpContext context, Pilot pilot) =>
    pilot.StartMemberEnrollment(Actor(context), chatId)).WithMetadata(owner);
app.MapPost("/api/intake/manual", (ManualInput input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.Import(Actor(context), input))).WithMetadata(reviewSensitive, new PanelOperation("ورود دستی مدرک"));
app.MapPost("/api/message/{id:int}/retry-original", (int id, HttpContext context, Pilot pilot) =>
{
    pilot.RetryMedia(Actor(context), id);
    return Results.Ok();
}).WithMetadata(reviewSensitive, new PanelOperation("دریافت دوباره مدرک"));
app.MapPost("/api/binding/revoke", (BindingInput input, HttpContext context, Pilot pilot) =>
{
    pilot.WithPanelApproval(context, () => pilot.Revoke(Actor(context), input.ChatId));
    return Results.Ok();
}).WithMetadata(ownerSensitive, new PanelOperation("لغو اتصال گروه"));
// C11M — read-only single-active group conflict inspection and explicit Owner resolution with independent
// Telegram-based approval (WebAuthn/Passkey remains deferred with the authentication workstream).
app.MapGet("/api/groups/conflicts", (HttpContext context, Pilot pilot) =>
    pilot.GroupConflicts(Actor(context))).WithMetadata(owner);
// C11C — passive chat discovery inventory and panel group binding (single active group per customer;
// existing Telegram-based independent approval via WithPanelApproval).
app.MapGet("/api/groups/inventory", (HttpContext context, Pilot pilot, Telegram telegram) =>
    pilot.GroupInventory(Actor(context), telegram)).WithMetadata(owner);
app.MapPost("/api/groups/{chatId:long}/binding", (long chatId, GroupBindingInput input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.BindGroupFromPanel(Actor(context), chatId, input)))
    .WithMetadata(ownerSensitive, new PanelOperation("اتصال گروه به مشتری"));
app.MapPost("/api/groups/conflicts/{customerCode}/resolve", (string customerCode, GroupConflictResolveInput input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.ResolveGroupConflict(Actor(context), customerCode, input)))
    .WithMetadata(ownerSensitive, new PanelOperation("رفع تعارض اتصال گروه"));
app.MapPost("/api/message/{id:int}/analyse", async (int id, HttpContext context, Pilot pilot, MessageReader reader, CancellationToken ct) =>
{
    var (message, source) = pilot.WithMessage(Actor(context), id, _ =>
    {
        var row = pilot.TextForAnalysis(id);
        return (row, pilot.ProposalInput(row));
    });
    var result = await reader.Interpret(source, ct);
    return pilot.WithMessage(Actor(context), id, _ => pilot.SaveTextAnalysis(message, result));
}).WithMetadata(review);
app.MapPost("/api/message/{id:int}/analyse-receipt", async (int id, HttpContext context, Pilot pilot, ReceiptReader reader, CancellationToken ct) =>
{
    var actor = Actor(context);
    var (row, bytes) = pilot.ReceiptForAnalysis(actor, id);
    var reading = await reader.Read(bytes, row.Mime, row.Digest!, row.Revision, ct, row.Id);
    return pilot.SaveReceiptAnalysis(actor, row, reading);
}).WithMetadata(reviewSensitive, new PanelOperation("خواندن فیش"));
var receiveReaders = new PanelAccess(false, StaffRole.Owner, StaffRole.Operator);
var receiveWriters = new PanelAccess(true, StaffRole.Owner, StaffRole.Operator);
app.MapPost("/api/order", (OrderInput input, HttpContext context, Pilot pilot) =>
    pilot.SaveLegacyDraft(Actor(context), input)).WithMetadata(ownerSensitive);
app.MapGet("/api/receive-requests", (HttpContext context, Pilot pilot) =>
    new { requests = pilot.ReceiveRequestsFor(Actor(context)), approvalsEnabled = settings.ReceiveApprovalsEnabled })
    .WithMetadata(receiveReaders);
app.MapPost("/api/receive-requests", (ReceiveDraft input, HttpContext context, Pilot pilot) =>
    pilot.CreateReceiveRequest(Actor(context), input)).WithMetadata(receiveWriters, new PanelOperation("ثبت درخواست"));
app.MapPost("/api/receive-requests/{id:int}", (int id, ReceiveChange change, HttpContext context, Pilot pilot) =>
    pilot.ChangeReceiveRequest(Actor(context), id, change)).WithMetadata(receiveWriters, new PanelOperation("تغییر درخواست"));
app.MapPost("/api/receive-requests/{id:int}/allocation-proposal",
    (int id, AllocationProposalInput input, HttpContext context, Pilot pilot, CancellationToken ct) =>
        pilot.ProposeAllocations(Actor(context), id, input, ct)).WithMetadata(owner);
app.MapPost("/api/receive-requests/{id:int}/allocation-reservation",
    (int id, AllocationReserveInput input, HttpContext context, Pilot pilot, CancellationToken ct) =>
        pilot.ReserveAllocations(Actor(context), id, input, ct)).WithMetadata(ownerSensitive, new PanelOperation("رزرو تخصیص"));
// D02A — allocation criteria settings (Q-07/Q-24 approved 2026-12-25): fixed catalogue of three
// criteria whose priority order the Manager chooses; versioned/audited, Manager/Owner plus the
// existing panel approval pattern; stale ExpectedVersion 409. The proposal preview stops with a
// report when no approved settings exist instead of inventing a default order.
var allocationSettingsReaders = new PanelAccess(false, StaffRole.Owner, StaffRole.Manager, StaffRole.Operator, StaffRole.Accountant);
var allocationSettingsManagers = new PanelAccess(false, StaffRole.Owner, StaffRole.Manager);
var allocationSettingsSensitive = new PanelAccess(true, StaffRole.Owner, StaffRole.Manager);
app.MapGet("/api/allocation/settings", (HttpContext context, Pilot pilot) =>
    pilot.AllocationCriteriaSettingsView(Actor(context))).WithMetadata(allocationSettingsReaders);
app.MapPost("/api/allocation/settings/preview", (AllocationCriteriaDraft input, HttpContext context, Pilot pilot) =>
    pilot.PreviewAllocationCriteriaSettings(Actor(context), input)).WithMetadata(allocationSettingsManagers);
app.MapPost("/api/allocation/settings/confirm", (AllocationCriteriaConfirmation input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.ConfirmAllocationCriteriaSettings(Actor(context), input.Preview)))
    .WithMetadata(allocationSettingsSensitive, new PanelOperation("ثبت معیارهای تخصیص"));
app.MapPost("/api/order/{id:int}/send", (int id, HttpContext context, Pilot pilot) =>
    pilot.QueueInstruction(Actor(context), id)).WithMetadata(ownerSensitive, new PanelOperation("ارسال دستور"));
app.MapPost("/api/order/{id:int}/cancellation", (int id, InstructionCancellationInput input, HttpContext context, Pilot pilot) =>
    pilot.ChangeInstructionCancellation(Actor(context), id, input)).WithMetadata(ownerSensitive, new PanelOperation("لغو دستور"));
var queueReaders = new PanelAccess(false, StaffRole.Owner, StaffRole.Operator);
var queueSensitive = new PanelAccess(true, StaffRole.Owner, StaffRole.Operator);
app.MapGet("/api/settlement-day", (HttpContext context, Pilot pilot) =>
    pilot.SettlementDayView(Actor(context))).WithMetadata(new PanelAccess(false, StaffRole.Owner, StaffRole.Operator, StaffRole.Manager));
app.MapPost("/api/settlement-day/cases/{id}", (string id, TimingCaseCommand command, HttpContext context, Pilot pilot) =>
{
    pilot.ChangeTimingCase(Actor(context), id, command);
    return Results.NoContent();
}).WithMetadata(new PanelAccess(true, StaffRole.Owner, StaffRole.Operator, StaffRole.Manager), new PanelOperation("تعیین تکلیف زمانی"));
app.MapPost("/api/settlement-day/close", (CloseDayInput input, HttpContext context, Pilot pilot) =>
{
    var closure = pilot.CloseSettlementDay(Actor(context), input);
    return new { closure.Day, closure.ClosedAt };
}).WithMetadata(ownerSensitive, new PanelOperation("بستن روز"));
// D03A1 — carry-over selection backend (Q-25/C-03): Writer/Reader roles follow existing
// settlement-day panel permissions (Owner/Operator/Manager) and the existing panel approval flow.
var carryOverReaders = new PanelAccess(false, StaffRole.Owner, StaffRole.Operator, StaffRole.Manager);
var carryOverWriters = new PanelAccess(true, StaffRole.Owner, StaffRole.Operator, StaffRole.Manager);
app.MapGet("/api/settlement-day/carry-over", (string? day, HttpContext context, Pilot pilot) =>
    pilot.ReadCarryOver(Actor(context), day)).WithMetadata(carryOverReaders);
app.MapPost("/api/settlement-day/carry-over", (CarryOverInput input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.CreateCarryOver(Actor(context), input)))
    .WithMetadata(carryOverWriters, new PanelOperation("ثبت انتقال به روز بعد"));
var queueWarningManagers = new PanelAccess(false, StaffRole.Owner, StaffRole.Manager);
var queueWarningSensitive = new PanelAccess(true, StaffRole.Owner, StaffRole.Manager);
app.MapGet("/api/review/queue/settings", (HttpContext context, Pilot pilot) =>
    pilot.QueueWarningSettingsView(Actor(context))).WithMetadata(queueWarningManagers);
app.MapPost("/api/review/queue/settings/preview", (QueueInactivityWarningDraft input, HttpContext context, Pilot pilot) =>
    pilot.PreviewQueueWarningSettings(Actor(context), input)).WithMetadata(queueWarningManagers);
app.MapPost("/api/review/queue/settings/confirm", (QueueInactivityWarningConfirmation input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.ConfirmQueueWarningSettings(Actor(context), input.Preview)))
    .WithMetadata(queueWarningSensitive, new PanelOperation("ثبت مدت هشدار عدم فعالیت صف"));
app.MapGet("/api/review/queue", ([AsParameters] ReviewFilter filter, HttpContext context, Pilot pilot) =>
    pilot.Queue(Actor(context), filter)).WithMetadata(queueReaders);
app.MapPost("/api/review/queue/{id:int}", (int id, ReviewCommand command, HttpContext context, Pilot pilot) =>
    pilot.ChangeReview(Actor(context), id, command)).WithMetadata(queueSensitive, new PanelOperation("بررسی فیش"));
app.MapPost("/api/review/queue/{id:int}/split", (int id, SplitCommand command, HttpContext context, Pilot pilot) =>
    pilot.ProposeSplit(Actor(context), id, command)).WithMetadata(queueSensitive, new PanelOperation("پیشنهاد تقسیم"));
app.MapPost("/api/payment-splits/{paymentId:guid}", (Guid paymentId, SplitCommand command, HttpContext context, Pilot pilot) =>
    pilot.WithCustomerApproval(context, paymentId, () => pilot.ChangeSplit(Actor(context), paymentId, command))).WithMetadata(queueSensitive, new CustomerApprovalScope(CustomerApprovalAction.SplitReport), new PanelOperation("تأیید یا گزارش تقسیم"));
app.MapGet("/api/payment-splits/{paymentId:guid}", (Guid paymentId, HttpContext context, Pilot pilot) =>
    pilot.ReadSplit(Actor(context), paymentId)).WithMetadata(queueReaders);
// D06B1 — customer creditor balance backend (Q-10 APPROVED 2026-12-25 §J): the approved split's
// overpayment surplus becomes a customer creditor balance only after Accountant approval; the
// original SurplusCase stays record-only (no automatic netting, refund/disposition execution,
// credit-ceiling/MinimumCreditIrr change or second financial effect). GET readers Owner/Manager/
// Operator/Accountant; preview is read-only Accountant-only; confirm is Accountant-only with the
// existing sensitive panel approval/independence (Owner/Operator cannot self-approve: 403).
app.MapGet("/api/customers/{id:guid}/creditor-balance", (Guid id, HttpContext context, Pilot pilot) =>
    pilot.ReadCustomerCreditorBalance(Actor(context), id))
    .WithMetadata(new PanelAccess(false, StaffRole.Owner, StaffRole.Manager, StaffRole.Operator, StaffRole.Accountant));
app.MapPost("/api/payment-splits/{paymentId:guid}/creditor-balance/preview", (Guid paymentId, CreditorBalanceInput input, HttpContext context, Pilot pilot) =>
    pilot.PreviewCreditorBalance(Actor(context), paymentId, input)).WithMetadata(new PanelAccess(false, StaffRole.Accountant));
app.MapPost("/api/payment-splits/{paymentId:guid}/creditor-balance/confirm", (Guid paymentId, CreditorBalanceInput input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.ConfirmCreditorBalance(Actor(context), paymentId, input)))
    .WithMetadata(new PanelAccess(true, StaffRole.Accountant), new PanelOperation("تأیید مانده بستانکار مشتری"));
// D05A1 — read-only view of persisted obligation shares for one payment claim (pending until D05A2 posting).
app.MapGet("/api/payment-shares/{paymentId:guid}", (Guid paymentId, HttpContext context, Pilot pilot) =>
    pilot.ReadObligationShares(Actor(context), paymentId)).WithMetadata(queueReaders);
app.MapGet("/api/review/queue/{id:int}/crop", async (int id, string slipId, long version, HttpContext context,
    Pilot pilot, ReceiptReader reader, CancellationToken ct) =>
{
    var actor = Actor(context);
    var (slip, original) = pilot.ReviewCrop(actor, id, slipId, version, readOriginal: true);
    var crop = await reader.Crop(original!, slip, ct);
    pilot.ReviewCrop(actor, id, slipId, version, readOriginal: false);
    return Results.File(crop, "image/bmp");
}).WithMetadata(queueSensitive, new PanelOperation("مشاهده برش فیش"));
app.MapPost("/api/review", (ReviewInput input, HttpContext context, Pilot pilot) =>
    pilot.ChangeReview(Actor(context), input.MessageId, new(input.SlipId, input.ExpectedVersion, "recheck",
        Reason: input.Reason, OrderId: input.OrderId))).WithMetadata(queueSensitive);
// Legacy entries are historical; S19 consumes the verified summary outbox.
app.MapPost("/api/deliver", () => Results.Problem("سوابق قدیمی قابل ارسال نیستند.", statusCode: 409))
    .WithMetadata(ownerSensitive);
app.MapPost("/api/payments/{paymentId:guid}/non-payment", (Guid paymentId, NonPaymentInput input, HttpContext context, Pilot pilot) =>
    pilot.WithCustomerApproval(context, paymentId, () => pilot.ReportNonPayment(Actor(context), paymentId, input)))
    .WithMetadata(new PanelAccess(true, StaffRole.Operator), new CustomerApprovalScope(CustomerApprovalAction.NonPayment));
// D06A1 read-only non-collection/reconciliation view (Q-09; Owner/Operator/Accountant readers;
// allowlisted posting/summary status plus report/correction audit; no positive collection confirmation).
app.MapGet("/api/payments/{paymentId:guid}/collection", (Guid paymentId, HttpContext context, Pilot pilot) =>
    pilot.ReadCollection(Actor(context), paymentId))
    .WithMetadata(new PanelAccess(false, StaffRole.Owner, StaffRole.Operator, StaffRole.Accountant));
app.MapPost("/api/question", async (QuestionInput input, HttpContext context, Pilot pilot, Telegram telegram, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(input.Text) || input.Text.Length > 500)
        throw new PilotException("پرسش باید بین ۱ تا ۵۰۰ نویسه باشد.");
    try
    {
        var send = pilot.WithMessage(Actor(context), input.MessageId, _ =>
        {
            var row = pilot.QuestionTarget(input.MessageId);
            var result = telegram.Call("sendMessage", new {
                chat_id = row.ChatId, text = input.Text.Trim(),
                reply_parameters = new { message_id = row.MessageId }
            }, ct);
            return (Row: row, Result: result);
        });
        pilot.QuestionSent(send.Row.ChatId, (await send.Result).GetProperty("message_id").GetInt64(), send.Row.Id);
        return Results.Ok();
    }
    catch (TelegramFailure problem) { throw new PilotException(problem.Message); }
}).WithMetadata(reviewSensitive, new PanelOperation("ارسال پرسش به گروه"));
app.MapPost("/api/demo", (Pilot pilot) => pilot.AddOfflineSample()).WithMetadata(owner);
var releaseReaders = new PanelAccess(false, StaffRole.Owner, StaffRole.Manager, StaffRole.Operator, StaffRole.Accountant);
var releaseManagers = new PanelAccess(false, StaffRole.Manager);
app.MapGet("/api/release/status", (HttpContext context, Pilot pilot) =>
    pilot.ReleaseStatus(Actor(context))).WithMetadata(releaseReaders);
app.MapPost("/api/release/flags", (ReleaseFlagInput input, HttpContext context, Pilot pilot) =>
    pilot.RequestReleaseFlag(Actor(context), input)).WithMetadata(new PanelAccess(false, StaffRole.Owner, StaffRole.Manager, StaffRole.Operator));
app.MapPost("/api/release/flags/{id:guid}/approve", (Guid id, ReleaseApprovalInput input, HttpContext context, Pilot pilot) =>
    pilot.ApproveReleaseFlag(Actor(context), id, input)).WithMetadata(releaseManagers);
app.MapPost("/api/release/flags/{id:guid}/reject", (Guid id, ReleaseApprovalInput input, HttpContext context, Pilot pilot) =>
    pilot.RejectReleaseFlag(Actor(context), id, input)).WithMetadata(releaseManagers);
app.MapPost("/api/release/stop", (ReleaseStopInput input, HttpContext context, Pilot pilot) =>
    pilot.StopRelease(Actor(context), input)).WithMetadata(new PanelAccess(false, StaffRole.Owner, StaffRole.Manager));
app.MapPost("/api/release/resume", (ReleaseResumeInput input, HttpContext context, Pilot pilot) =>
    pilot.ResumeRelease(Actor(context), input)).WithMetadata(releaseManagers);
app.MapPost("/api/release/rollback", (ReleaseRollbackInput input, HttpContext context, Pilot pilot) =>
    pilot.RollbackRelease(Actor(context), input)).WithMetadata(releaseManagers);
app.MapPost("/api/release/decisions", (ReleaseDecisionInput input, HttpContext context, Pilot pilot) =>
    pilot.RecordReleaseDecision(Actor(context), input)).WithMetadata(releaseManagers);
app.MapPost("/api/release/shadow/{id:guid}/compare", (Guid id, ShadowReferenceInput input, HttpContext context, Pilot pilot) =>
    pilot.CompareShadowDecision(Actor(context), id, input)).WithMetadata(releaseReaders);
app.MapPost("/api/release/shadow/{id:guid}/resolve", (Guid id, ShadowResolutionInput input, HttpContext context, Pilot pilot) =>
    pilot.ResolveShadowDiscrepancy(Actor(context), id, input)).WithMetadata(new PanelAccess(false, StaffRole.Owner, StaffRole.Manager));
app.MapGet("/api/file/{id:int}", (int id, HttpContext context, Pilot pilot) =>
    pilot.WithMessage<IResult>(Actor(context), id, pilot.OriginalFile))
    .WithMetadata(reviewSensitive, new PanelOperation("دریافت مدرک"));
var tradeReaders = new PanelAccess(false, StaffRole.Owner, StaffRole.Manager, StaffRole.Operator, StaffRole.Accountant);
app.MapGet("/api/trades", (HttpContext context, Pilot pilot) => pilot.ListTrades(Actor(context))).WithMetadata(tradeReaders);
// D01U additive: permitted trade-writer customer selector (code + display name only; never owner-only /api/customers).
app.MapGet("/api/trades/customers", (HttpContext context, Pilot pilot) =>
    pilot.ListTradeCustomers(Actor(context))).WithMetadata(review);
app.MapGet("/api/trades/{id:guid}", (Guid id, HttpContext context, Pilot pilot) =>
    pilot.GetTrade(Actor(context), id)).WithMetadata(tradeReaders);
app.MapPost("/api/trades", (TradeDraft input, HttpContext context, Pilot pilot) =>
    pilot.CreateTrade(Actor(context), input)).WithMetadata(review);
app.MapPut("/api/trades/{id:guid}", (Guid id, TradeDraft input, HttpContext context, Pilot pilot) =>
    pilot.EditTradeDraft(Actor(context), id, input)).WithMetadata(review);
app.MapPost("/api/trades/{id:guid}/submit", (Guid id, TradeAction input, HttpContext context, Pilot pilot) =>
    pilot.SubmitTrade(Actor(context), id, input)).WithMetadata(review);
app.MapPost("/api/trades/{id:guid}/valuation", (Guid id, TradeValuationInput input, HttpContext context, Pilot pilot) =>
    pilot.ValueTrade(Actor(context), id, input)).WithMetadata(review);
app.MapPost("/api/trades/{id:guid}/approve", (Guid id, TradeAction input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.ApproveTrade(Actor(context), id, input)))
    .WithMetadata(reviewSensitive, new PanelOperation("تأیید معامله"));
app.MapPost("/api/trades/{id:guid}/reject", (Guid id, TradeRejection input, HttpContext context, Pilot pilot) =>
    pilot.RejectTrade(Actor(context), id, input)).WithMetadata(review);
// D01C — obligation creation and mock-Kimia trade posting (sensitive, independent Telegram approval).
app.MapGet("/api/obligations", (string? customer, HttpContext context, Pilot pilot) =>
    pilot.ListObligations(Actor(context), customer)).WithMetadata(tradeReaders);
app.MapPost("/api/trades/{id:guid}/obligation", (Guid id, TradeAction input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.CreateObligation(Actor(context), id, input)))
    .WithMetadata(reviewSensitive, new PanelOperation("ایجاد تعهد"));
app.MapPost("/api/trades/{id:guid}/post", (Guid id, TradeAction input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.PostTrade(Actor(context), id, input)))
    .WithMetadata(reviewSensitive, new PanelOperation("ثبت در کیمیا (ماک)"));
// D08A1 — credit ceiling configuration + Kimia-authoritative balance API (Q-03 approved 2026-12-25).
// GET uses the existing TradeReader roles; ceiling set is Owner/Manager with the existing panel approval
// and independence pattern; reconciliation is Accountant (or Manager only when no active Accountant).
var creditCeilingManagers = new PanelAccess(false, StaffRole.Owner, StaffRole.Manager);
var creditCeilingSensitive = new PanelAccess(true, StaffRole.Owner, StaffRole.Manager);
var creditReconcilers = new PanelAccess(false, StaffRole.Accountant, StaffRole.Manager);
app.MapGet("/api/customers/{id:guid}/credit", async (Guid id, HttpContext context, Pilot pilot, CancellationToken ct) =>
    await pilot.ReadCredit(Actor(context), id, ct)).WithMetadata(tradeReaders);
app.MapPost("/api/customers/{id:guid}/credit-ceiling/preview", (Guid id, CreditCeilingInput input, HttpContext context, Pilot pilot) =>
    pilot.PreviewCreditCeiling(Actor(context), id, input)).WithMetadata(creditCeilingManagers);
app.MapPost("/api/customers/{id:guid}/credit-ceiling/confirm", (Guid id, CreditCeilingConfirmation input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.ConfirmCreditCeiling(Actor(context), id, input.Preview)))
    .WithMetadata(creditCeilingSensitive, new PanelOperation("تعیین سقف اعتبار مشتری"));
app.MapPost("/api/customers/{id:guid}/credit/reconcile", async (Guid id, CreditReconcileInput input, HttpContext context, Pilot pilot, CancellationToken ct) =>
    await pilot.ReconcileCredit(Actor(context), id, input, ct)).WithMetadata(creditReconcilers);
// D08B1 — manual free-portion netting backend (Q-12 approved 2026-12-25; B-10/OI-16 approved 2026-12-23).
// Reader roles follow the existing trade readers; proposal/decision/apply are writer roles
// (Owner/Operator/Accountant) with the existing panel approval/independence flow; approve/reject
// additionally require the existing configured SplitApprovers authority and an independent actor
// (creator cannot self-approve). No new authority or external/financial call is added.
var nettingWriters = new PanelAccess(true, StaffRole.Owner, StaffRole.Operator, StaffRole.Accountant);
app.MapGet("/api/netting-proposals", (string? customer, string? status, HttpContext context, Pilot pilot) =>
    pilot.ListNettingProposals(Actor(context), customer, status)).WithMetadata(tradeReaders);
app.MapGet("/api/netting-proposals/{id:guid}", (Guid id, HttpContext context, Pilot pilot) =>
    pilot.ReadNettingProposal(Actor(context), id)).WithMetadata(tradeReaders);
app.MapPost("/api/netting-proposals", (NettingDraft input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.CreateNettingProposal(Actor(context), input)))
    .WithMetadata(nettingWriters, new PanelOperation("ثبت پیشنهاد تهاتر"));
app.MapPost("/api/netting-proposals/{id:guid}/approve", (Guid id, NettingDecision input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.DecideNettingProposal(Actor(context), id, input)))
    .WithMetadata(nettingWriters, new PanelOperation("تأیید یا رد پیشنهاد تهاتر"));
app.MapPost("/api/netting-proposals/{id:guid}/apply", (Guid id, NettingApply input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.ApplyNettingProposal(Actor(context), id, input)))
    .WithMetadata(nettingWriters, new PanelOperation("اعمال تهاتر"));
// AUTH-04 (revision 4.17): panel-account credential lifecycle, additional non-Owner roles and
// explicit customer/group scope admin backend. Owner-only, like the existing staff directory; every
// mutation goes through the existing exact-intent approval middleware and the in-panel independent
// Manager channel (APR-01 second actor panel session, no Passkey, no self-approval). No legacy
// 64-character access key is issued for panel accounts; the legacy /api/staff routes below and the
// business Telegram/customer-app paths are unchanged until AUTH-08. The one-time temporary password
// is returned once by the issuing response only and never listed or audited.
var panelAccountOwner = new PanelAccess(false, StaffRole.Owner);
var panelAccountOwnerSensitive = new PanelAccess(true, StaffRole.Owner);
app.MapGet("/api/panel-accounts", (HttpContext context, Pilot pilot) =>
    Results.Json(pilot.ListPanelAccounts(Actor(context)))).WithMetadata(panelAccountOwner);
app.MapPost("/api/panel-accounts", async (HttpContext context, Pilot pilot) =>
{
    var input = PanelAccountRequests.ParseCreate(await PanelAuthRequests.ReadObjectAsync(context));
    var result = pilot.WithPanelApproval(context, () => pilot.CreatePanelAccount(Actor(context), input));
    return Results.Json(result, statusCode: StatusCodes.Status201Created);
}).WithMetadata(panelAccountOwnerSensitive, new PanelOperation("ایجاد حساب پنل"));
app.MapPut("/api/panel-accounts/{accountId:guid}", async (Guid accountId, HttpContext context, Pilot pilot) =>
{
    var input = PanelAccountRequests.ParseUpdate(await PanelAuthRequests.ReadObjectAsync(context));
    return Results.Json(pilot.WithPanelApproval(context, () => pilot.UpdatePanelAccount(Actor(context), accountId, input)));
}).WithMetadata(panelAccountOwnerSensitive, new PanelOperation("ویرایش حساب پنل"));
app.MapPost("/api/panel-accounts/{accountId:guid}/credential/reset", async (Guid accountId, HttpContext context, Pilot pilot) =>
{
    var input = PanelAccountRequests.ParseVersion(await PanelAuthRequests.ReadObjectAsync(context));
    return Results.Json(pilot.WithPanelApproval(context, () => pilot.ResetPanelAccountCredential(Actor(context), accountId, input)));
}).WithMetadata(panelAccountOwnerSensitive, new PanelOperation("بازنشانی گذرواژهٔ حساب پنل"));
app.MapPost("/api/panel-accounts/{accountId:guid}/disable", async (Guid accountId, HttpContext context, Pilot pilot) =>
{
    var input = PanelAccountRequests.ParseVersion(await PanelAuthRequests.ReadObjectAsync(context));
    return Results.Json(pilot.WithPanelApproval(context, () => pilot.DisablePanelAccount(Actor(context), accountId, input)));
}).WithMetadata(panelAccountOwnerSensitive, new PanelOperation("غیرفعال‌سازی حساب پنل"));
app.MapPost("/api/panel-accounts/{accountId:guid}/enable", async (Guid accountId, HttpContext context, Pilot pilot) =>
{
    var input = PanelAccountRequests.ParseVersion(await PanelAuthRequests.ReadObjectAsync(context));
    return Results.Json(pilot.WithPanelApproval(context, () => pilot.EnablePanelAccount(Actor(context), accountId, input)));
}).WithMetadata(panelAccountOwnerSensitive, new PanelOperation("فعال‌سازی حساب پنل"));
// C11B — Owner-only panel staff directory, roles/Manager scope and existing-format access keys.
// GET is owner-only without approval; every mutation uses the existing Telegram-based approval challenge.
app.MapGet("/api/staff", (HttpContext context, Pilot pilot) => pilot.ListStaff(Actor(context))).WithMetadata(owner);
app.MapPost("/api/staff", (StaffCreateInput input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.CreateStaff(Actor(context), input)))
    .WithMetadata(ownerSensitive, new PanelOperation("ایجاد کاربر پنل"));
app.MapPut("/api/staff/{telegramUserId:long}", (long telegramUserId, StaffUpdateInput input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.UpdateStaff(Actor(context), telegramUserId, input)))
    .WithMetadata(ownerSensitive, new PanelOperation("ویرایش کاربر پنل"));
app.MapPost("/api/staff/{telegramUserId:long}/deactivate", (long telegramUserId, StaffVersionInput input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.DeactivateStaff(Actor(context), telegramUserId, input)))
    .WithMetadata(ownerSensitive, new PanelOperation("غیرفعال‌سازی کاربر پنل"));
app.MapPost("/api/staff/{telegramUserId:long}/reactivate", (long telegramUserId, StaffVersionInput input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.ReactivateStaff(Actor(context), telegramUserId, input)))
    .WithMetadata(ownerSensitive, new PanelOperation("فعال‌سازی کاربر پنل"));
app.MapPost("/api/staff/{telegramUserId:long}/access-key/issue", (long telegramUserId, StaffVersionInput input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.IssueStaffKey(Actor(context), telegramUserId, input)))
    .WithMetadata(ownerSensitive, new PanelOperation("صدور کلید دسترسی"));
app.MapPost("/api/staff/{telegramUserId:long}/access-key/revoke", (long telegramUserId, StaffVersionInput input, HttpContext context, Pilot pilot) =>
    pilot.WithPanelApproval(context, () => pilot.RevokeStaffKey(Actor(context), telegramUserId, input)))
    .WithMetadata(ownerSensitive, new PanelOperation("ابطال کلید دسترسی"));
try { app.Run(); }
catch (Exception error) when (settings.Operations.Managed)
{
    Console.Error.WriteLine($"Service stopped ({error.GetType().Name}).");
    Environment.ExitCode = 1;
}

record CustomerInput(string? Customer, JsonElement ChatId);
record GroupInput(JsonElement ChatId, int? ExpectedVersion = null);
record MemberInput(long ChatId, long UserId, StaffRole? Role);
record MemberRoleInput(StaffRole? Role);
record MemberSenderInput(bool Enabled);
record MemberLinkInput(Guid CustomerId, long? ExpectedVersion = null);
record CustomerSenderInput(long ChatId, long UserId, bool Enabled);
record ManualInput(long ChatId, string Customer, string Source, string? Text, DateTimeOffset SentAt, string? ContentBase64 = null, string? Mime = null);
record BindingInput(long ChatId);
record GroupBindingInput(Guid? CustomerId = null, string? CustomerCode = null);
record GroupConflictResolveInput(string? ConflictVersion, JsonElement? KeepChatId = null, JsonElement[]? RevokeChatIds = null,
    JsonElement[]? ArchiveChatIds = null, bool Acknowledge = false);
record OrderInput(int MessageId, string Day, long AmountToman, string Destination, long? PayerChatId = null);
record ReviewInput(int MessageId, int? OrderId, string? SlipId, long ExpectedVersion, string? Reason);

sealed class RecoveryAction;

record QuestionInput(int MessageId, string Text);

// Entry point for the isolated integration test host.
public partial class Program { }
