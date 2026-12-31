using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

// D09B — queue inactivity warning duration backend (Q-14 approved).
// Actual E2E (L2 real host/API + disposable PostgreSQL, [StageFact]); synthetic data only.
public sealed partial class BaselineTests
{
    private static readonly string D09BManagerToken = new('m', 64);
    private static readonly string D09BManager2Token = new('n', 64);
    private static readonly string D09BOperatorToken = new('b', 64);
    private static readonly string D09BOperator2Token = new('c', 64);
    private static readonly string D09BSupportToken = new('e', 64);
    private static readonly StaffAccount D09BManager = Account(109, StaffRole.Manager, D09BManagerToken);
    private static readonly StaffAccount D09BManager2 = Account(110, StaffRole.Manager, D09BManager2Token);
    private static readonly StaffAccount D09BOperator = Account(302, StaffRole.Operator, D09BOperatorToken);
    private static readonly StaffAccount D09BOperator2 = Account(303, StaffRole.Operator, D09BOperator2Token);
    private static readonly StaffAccount D09BSupport = Account(105, StaffRole.Support, D09BSupportToken);
    private static readonly ManagerPolicySettings D09BPolicySettings = new(300, 60, 2, new()
    {
        [109] = new(["12"]),
        [110] = new(["12"])
    });
    private static readonly ReviewPolicy D09BReviewPolicy = new(true, 7200, new()
    {
        [Owner] = 4, [302] = 1, [303] = 1
    });
    private static readonly JsonSerializerOptions D09BJson = new(JsonSerializerDefaults.Web);
    private const string D09BConfirmPath = "/api/review/queue/settings/confirm";
    private const string D09BPreviewPath = "/api/review/queue/settings/preview";
    private const string D09BSettingsPath = "/api/review/queue/settings";
    private const string D09BConfirmLabel = "ثبت مدت هشدار عدم فعالیت صف";

    private static HttpClient D09BClient(WebApplicationFactory<Program> host, string token)
    {
        var client = host.CreateClient(new() { BaseAddress = new Uri("http://localhost") });
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    private static async Task<JsonElement> D09BQueueJson(HttpClient client) =>
        await client.GetFromJsonAsync<JsonElement>("/api/review/queue");

    private static JsonElement D09BQueueItem(JsonElement queue, int messageId) =>
        queue.EnumerateArray().Single(item => item.GetProperty("messageId").GetInt32() == messageId);

    private static async Task<JsonElement> D09BSettings(HttpClient client)
    {
        using var response = await client.GetAsync(D09BSettingsPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> D09BPreview(HttpClient client, int? warningMinutes, long expectedVersion)
    {
        using var response = await client.PostAsJsonAsync(D09BPreviewPath,
            new { warningMinutes, expectedVersion });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> D09BConfirmApproved(HttpClient owner, FakeTelegram telegram, HttpClient actor,
        long actorId, string body, long update)
    {
        using var start = await CMApprovalRequest(actor, D09BConfirmPath, body);
        Assert.Equal(HttpStatusCode.Forbidden, start.StatusCode);
        var startJson = await start.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(startJson.GetProperty("approvalRequired").GetBoolean());
        var prompt = startJson.GetProperty("approval");
        Assert.Equal(D09BConfirmLabel, prompt.GetProperty("action").GetString());
        var approvalId = prompt.GetProperty("id").GetGuid();
        var command = prompt.GetProperty("command").GetString()!;
        telegram.Enqueue(Update(update, actorId, 30000 + update, command, "private", actorId));
        await Until(owner, state => state.GetProperty("state").GetProperty("activity").EnumerateArray().Any(activity =>
            activity.GetProperty("kind").GetString() == "sensitive_approval" &&
            activity.GetProperty("outcome").GetString()!.Contains(approvalId.ToString()) &&
            activity.GetProperty("outcome").GetString()!.EndsWith("outcome=confirmed")));
        using var response = await CMApprovalRequest(actor, D09BConfirmPath, body, approvalId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> D09BConfirm(HttpClient client, Guid preview)
    {
        using var response = await client.PostAsJsonAsync(D09BConfirmPath, new { preview });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static JsonElement[] D09BActivity(JsonElement state, string kind) =>
        state.GetProperty("state").GetProperty("activity").EnumerateArray()
            .Where(activity => activity.GetProperty("kind").GetString() == kind).ToArray();

    // E2E-D09B-1: Manager configures duration via the real approval flow, reads it back/versioned,
    // retries the same confirm idempotently, rejects stale versions and disable (null), and blocks
    // unauthorized roles.
    [StageFact]
    public async Task D09B_1_ManagerConfiguresDurationViaApprovedFlowAndReadsBackVersioned()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D09BManager, D09BManager2, D09BOperator, D09BOperator2, D09BSupport],
            managerPolicy: D09BPolicySettings);
        sandbox.Activate(db.Connection);
        var clock = new TestClock { Now = DateTimeOffset.Parse("2026-01-15T10:00:00+03:30") };
        var telegram = new FakeTelegram();
        using var host = sandbox.Host(telegram, new FakeModel(), approve: false, clock: clock);
        using var owner = Client(host);
        using var manager = D09BClient(host, D09BManagerToken);
        using var manager2 = D09BClient(host, D09BManager2Token);
        using var op = D09BClient(host, D09BOperatorToken);
        using var support = D09BClient(host, D09BSupportToken);
        long update = 0;

        var initial = await D09BSettings(manager);
        Assert.Equal(JsonValueKind.Null, initial.GetProperty("warningMinutes").ValueKind);
        Assert.Equal(0, initial.GetProperty("version").GetInt64());
        Assert.Equal(0, initial.GetProperty("history").GetArrayLength());
        Assert.Equal(0, initial.GetProperty("warnings").GetArrayLength());

        Assert.Equal(HttpStatusCode.Forbidden, (await op.GetAsync(D09BSettingsPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync(D09BSettingsPath)).StatusCode);
        using (var opPreview = await op.PostAsJsonAsync(D09BPreviewPath, new { warningMinutes = 30, expectedVersion = 0 }))
            Assert.Equal(HttpStatusCode.Forbidden, opPreview.StatusCode);
        using (var supportConfirm = await support.PostAsJsonAsync(D09BConfirmPath, new { preview = Guid.NewGuid() }))
            Assert.Equal(HttpStatusCode.Forbidden, supportConfirm.StatusCode);

        using (var zero = await manager.PostAsJsonAsync(D09BPreviewPath, new { warningMinutes = 0, expectedVersion = 0 }))
            Assert.Equal(HttpStatusCode.BadRequest, zero.StatusCode);
        using (var negative = await manager.PostAsJsonAsync(D09BPreviewPath, new { warningMinutes = -5, expectedVersion = 0 }))
            Assert.Equal(HttpStatusCode.BadRequest, negative.StatusCode);
        using (var stalePreview = await manager.PostAsJsonAsync(D09BPreviewPath, new { warningMinutes = 30, expectedVersion = 5 }))
            Assert.Equal(HttpStatusCode.Conflict, stalePreview.StatusCode);

        var preview = await D09BPreview(manager, 30, 0);
        var previewId = preview.GetProperty("preview").GetGuid();
        Assert.Equal(30, preview.GetProperty("warningMinutes").GetInt32());
        Assert.Equal(0, preview.GetProperty("baseVersion").GetInt64());
        Assert.Equal(0, preview.GetProperty("current").GetProperty("version").GetInt64());
        Assert.True(preview.GetProperty("confirmBefore").GetDateTimeOffset() > clock.Now);
        var confirmBody = JsonSerializer.Serialize(new { preview = previewId }, D09BJson);

        using (var missing = await CMApprovalRequest(manager, D09BConfirmPath, confirmBody))
        {
            Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
            var missingJson = await missing.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(missingJson.GetProperty("approvalRequired").GetBoolean());
            Assert.Equal(D09BConfirmLabel, missingJson.GetProperty("approval").GetProperty("action").GetString());
        }
        Assert.Equal(0, (await D09BSettings(manager)).GetProperty("version").GetInt64());

        var confirmed = await D09BConfirmApproved(owner, telegram, manager, 109, confirmBody, ++update);
        Assert.Equal(30, confirmed.GetProperty("warningMinutes").GetInt32());
        Assert.Equal(1, confirmed.GetProperty("version").GetInt64());
        Assert.Equal("109", confirmed.GetProperty("updatedBy").GetString());
        Assert.Equal(clock.Now, confirmed.GetProperty("updatedAt").GetDateTimeOffset());
        var saved = await D09BSettings(manager);
        Assert.Equal(30, saved.GetProperty("warningMinutes").GetInt32());
        Assert.Equal(1, saved.GetProperty("version").GetInt64());
        Assert.Equal(1, saved.GetProperty("history").GetArrayLength());
        Assert.Equal(1, saved.GetProperty("history")[0].GetProperty("version").GetInt64());
        Assert.Equal(30, saved.GetProperty("history")[0].GetProperty("warningMinutes").GetInt32());
        Assert.Single(D09BActivity(await State(owner), "queue_warning_settings"));
        Assert.Contains("actor=109;version=1;warningMinutes=30",
            D09BActivity(await State(owner), "queue_warning_settings")[0].GetProperty("outcome").GetString());

        // Same preview retry is idempotent per version and does not add a new version/audit.
        using (var retryStart = await CMApprovalRequest(manager, D09BConfirmPath, confirmBody))
        {
            Assert.Equal(HttpStatusCode.Forbidden, retryStart.StatusCode);
            var retryPrompt = (await retryStart.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("approval");
            var retryApproval = retryPrompt.GetProperty("id").GetGuid();
            telegram.Enqueue(Update(++update, 109, 30000 + update, retryPrompt.GetProperty("command").GetString()!,
                "private", 109));
            await Until(owner, state => state.GetProperty("state").GetProperty("activity").EnumerateArray().Any(activity =>
                activity.GetProperty("kind").GetString() == "sensitive_approval" &&
                activity.GetProperty("outcome").GetString()!.Contains(retryApproval.ToString()) &&
                activity.GetProperty("outcome").GetString()!.EndsWith("outcome=confirmed")));
            using var retry = await CMApprovalRequest(manager, D09BConfirmPath, confirmBody, retryApproval);
            Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
            var retried = await retry.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(1, retried.GetProperty("version").GetInt64());
            Assert.Equal(30, retried.GetProperty("warningMinutes").GetInt32());
        }
        var afterRetry = await D09BSettings(manager);
        Assert.Equal(1, afterRetry.GetProperty("version").GetInt64());
        Assert.Equal(1, afterRetry.GetProperty("history").GetArrayLength());
        Assert.Single(D09BActivity(await State(owner), "queue_warning_settings"));

        // A newer version makes the older pending preview stale (409).
        var oldPreview = await D09BPreview(manager, 45, 1);
        var oldPreviewId = oldPreview.GetProperty("preview").GetGuid();
        var otherPreview = await D09BPreview(manager2, 25, 1);
        var otherPreviewId = otherPreview.GetProperty("preview").GetGuid();
        var otherBody = JsonSerializer.Serialize(new { preview = otherPreviewId }, D09BJson);
        var otherConfirmed = await D09BConfirmApproved(owner, telegram, manager2, 110, otherBody, ++update);
        Assert.Equal(2, otherConfirmed.GetProperty("version").GetInt64());
        Assert.Equal(25, otherConfirmed.GetProperty("warningMinutes").GetInt32());
        var oldBody = JsonSerializer.Serialize(new { preview = oldPreviewId }, D09BJson);
        using (var oldStart = await CMApprovalRequest(manager, D09BConfirmPath, oldBody))
        {
            Assert.Equal(HttpStatusCode.Forbidden, oldStart.StatusCode);
            var oldPrompt = (await oldStart.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("approval");
            var oldApproval = oldPrompt.GetProperty("id").GetGuid();
            telegram.Enqueue(Update(++update, 109, 30000 + update, oldPrompt.GetProperty("command").GetString()!,
                "private", 109));
            await Until(owner, state => state.GetProperty("state").GetProperty("activity").EnumerateArray().Any(activity =>
                activity.GetProperty("kind").GetString() == "sensitive_approval" &&
                activity.GetProperty("outcome").GetString()!.Contains(oldApproval.ToString()) &&
                activity.GetProperty("outcome").GetString()!.EndsWith("outcome=confirmed")));
            using var staleConfirm = await CMApprovalRequest(manager, D09BConfirmPath, oldBody, oldApproval);
            Assert.Equal(HttpStatusCode.Conflict, staleConfirm.StatusCode);
        }
        using (var staleAgain = await manager.PostAsJsonAsync(D09BPreviewPath, new { warningMinutes = 40, expectedVersion = 1 }))
            Assert.Equal(HttpStatusCode.Conflict, staleAgain.StatusCode);

        // null disables the warning and is versioned/audited; Owner may configure it too.
        var disablePreview = await D09BPreview(manager, null, 2);
        var disableBody = JsonSerializer.Serialize(new { preview = disablePreview.GetProperty("preview").GetGuid() }, D09BJson);
        var disabled = await D09BConfirmApproved(owner, telegram, manager, 109, disableBody, ++update);
        Assert.Equal(JsonValueKind.Null, disabled.GetProperty("warningMinutes").ValueKind);
        Assert.Equal(3, disabled.GetProperty("version").GetInt64());
        var disabledRead = await D09BSettings(manager);
        Assert.Equal(JsonValueKind.Null, disabledRead.GetProperty("warningMinutes").ValueKind);
        Assert.Equal(3, disabledRead.GetProperty("version").GetInt64());
        Assert.Equal(3, disabledRead.GetProperty("history").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, disabledRead.GetProperty("history")[2].GetProperty("warningMinutes").ValueKind);

        var ownerPreview = await D09BPreview(owner, 10, 3);
        var ownerBody = JsonSerializer.Serialize(new { preview = ownerPreview.GetProperty("preview").GetGuid() }, D09BJson);
        var ownerConfirmed = await D09BConfirmApproved(owner, telegram, owner, Owner, ownerBody, ++update);
        Assert.Equal(4, ownerConfirmed.GetProperty("version").GetInt64());
        Assert.Equal(10, ownerConfirmed.GetProperty("warningMinutes").GetInt32());
        Assert.Equal("101", ownerConfirmed.GetProperty("updatedBy").GetString());
    }

    // E2E-D09B-2: a claimed case past the configured threshold raises exactly one warning/escalation
    // audit/notification; repeated evaluations are idempotent.
    [StageFact]
    public async Task D09B_2_ClaimedCasePastThresholdWarnsOnceWithAudit()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D09BManager, D09BManager2, D09BOperator, D09BOperator2],
            reviewPolicy: D09BReviewPolicy,
            managerPolicy: D09BPolicySettings);
        sandbox.Activate(db.Connection);
        var clock = new TestClock { Now = DateTimeOffset.Parse("2026-01-15T19:00:00+03:30") };
        var claimAt = clock.Now;
        using (var seed = new Pilot(PilotSettings.Load(AppContext.BaseDirectory), clock))
        {
            SeedReview(seed, Group12, 801, "17:30", "00041");
            seed.Allow(OwnerAccount, Group12, D09BOperator.TelegramId, StaffRole.Operator);
        }
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel(), approve: true, clock: clock, backgroundWorkers: false);
        using var owner = Client(host);
        using var manager = D09BClient(host, D09BManagerToken);
        using var op = D09BClient(host, D09BOperatorToken);

        var configured = await D09BPreview(manager, 30, 0);
        await D09BConfirm(manager, configured.GetProperty("preview").GetGuid());

        var item = Assert.Single(await Queue(op));
        var claimed = await Change(op, item, "claim");
        Assert.Equal("302", claimed.Owner);
        var claimExpires = claimed.ClaimExpires;

        clock.Now = claimAt.AddMinutes(25);
        var notYet = D09BQueueItem(await D09BQueueJson(op), item.MessageId).GetProperty("queueWarning");
        Assert.Equal(30, notYet.GetProperty("thresholdMinutes").GetInt32());
        Assert.False(notYet.GetProperty("warned").GetBoolean());
        Assert.Equal(JsonValueKind.Null, notYet.GetProperty("escalatedTo").ValueKind);
        Assert.Equal(25, notYet.GetProperty("ageMinutes").GetInt32());
        Assert.Equal(claimAt, notYet.GetProperty("claimedAt").GetDateTimeOffset());
        Assert.Equal(claimAt, notYet.GetProperty("lastActivityAt").GetDateTimeOffset());
        Assert.Empty(D09BActivity(await State(owner), "queue_warning"));

        clock.Now = claimAt.AddMinutes(31);
        var warnedItem = D09BQueueItem(await D09BQueueJson(op), item.MessageId);
        var warning = warnedItem.GetProperty("queueWarning");
        Assert.Equal(30, warning.GetProperty("thresholdMinutes").GetInt32());
        Assert.True(warning.GetProperty("warned").GetBoolean());
        Assert.Equal("101", warning.GetProperty("escalatedTo").GetString());
        Assert.Equal(31, warning.GetProperty("ageMinutes").GetInt32());
        Assert.Equal(claimAt, warning.GetProperty("claimedAt").GetDateTimeOffset());
        Assert.Equal(claimAt, warning.GetProperty("lastActivityAt").GetDateTimeOffset());
        // Advisory only: no ownership/status/lease change.
        Assert.Equal("302", warnedItem.GetProperty("owner").GetString());
        Assert.Equal("open", warnedItem.GetProperty("status").GetString());
        Assert.Equal(claimExpires, warnedItem.GetProperty("claimExpires").GetDateTimeOffset());

        var activity = D09BActivity(await State(owner), "queue_warning");
        var single = Assert.Single(activity);
        var outcome = single.GetProperty("outcome").GetString()!;
        Assert.Contains("threshold=30", outcome);
        Assert.Contains("owner=302", outcome);
        Assert.Contains("escalatedTo=101", outcome);
        Assert.Contains("settingsVersion=1", outcome);
        var warnings = (await D09BSettings(manager)).GetProperty("warnings");
        var audit = Assert.Single(warnings.EnumerateArray());
        Assert.Equal(item.MessageId, audit.GetProperty("messageId").GetInt32());
        Assert.Equal("302", audit.GetProperty("owner").GetString());
        Assert.Equal("101", audit.GetProperty("escalatedTo").GetString());
        Assert.Equal(30, audit.GetProperty("thresholdMinutes").GetInt32());
        Assert.Equal(31, audit.GetProperty("ageMinutes").GetInt32());
        Assert.Equal(clock.Now, audit.GetProperty("warnedAt").GetDateTimeOffset());
        Assert.Equal(claimAt, audit.GetProperty("lastActivityAt").GetDateTimeOffset());
        Assert.Equal(1, audit.GetProperty("settingsVersion").GetInt64());
        Assert.Equal("warned", audit.GetProperty("status").GetString());

        // Repeated evaluation/read is idempotent: still one warning and one audit row.
        _ = await D09BQueueJson(op);
        _ = await D09BSettings(manager);
        Assert.Single(D09BActivity(await State(owner), "queue_warning"));
        Assert.Single((await D09BSettings(manager)).GetProperty("warnings").EnumerateArray());
    }

    // E2E-D09B-3: activity and transfer reset the inactivity clock; no duplicate warning for the
    // same case/activity/threshold crossing; a new crossing may warn once.
    [StageFact]
    public async Task D09B_3_ActivityAndTransferResetClockAndNoDuplicateWarning()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D09BManager, D09BManager2, D09BOperator, D09BOperator2],
            reviewPolicy: D09BReviewPolicy,
            managerPolicy: D09BPolicySettings);
        sandbox.Activate(db.Connection);
        var clock = new TestClock { Now = DateTimeOffset.Parse("2026-01-15T19:00:00+03:30") };
        var claimAt = clock.Now;
        using (var seed = new Pilot(PilotSettings.Load(AppContext.BaseDirectory), clock))
        {
            SeedReview(seed, Group12, 801, "17:30", "00041");
            seed.Allow(OwnerAccount, Group12, D09BOperator.TelegramId, StaffRole.Operator);
            seed.Allow(OwnerAccount, Group12, D09BOperator2.TelegramId, StaffRole.Operator);
        }
        using var host = sandbox.Host(new FakeTelegram(), new FakeModel(), approve: true, clock: clock, backgroundWorkers: false);
        using var owner = Client(host);
        using var manager = D09BClient(host, D09BManagerToken);
        using var op = D09BClient(host, D09BOperatorToken);

        var configured = await D09BPreview(manager, 30, 0);
        await D09BConfirm(manager, configured.GetProperty("preview").GetGuid());
        var item = Assert.Single(await Queue(op));
        var claimed = await Change(op, item, "claim");

        clock.Now = claimAt.AddMinutes(20);
        var updated = await Change(op, claimed, "save_field", "depositor", "synthetic depositor");
        var activityAt = clock.Now;
        Assert.True(updated.Version > claimed.Version);

        clock.Now = claimAt.AddMinutes(31);
        var afterActivity = D09BQueueItem(await D09BQueueJson(op), item.MessageId).GetProperty("queueWarning");
        Assert.False(afterActivity.GetProperty("warned").GetBoolean());
        Assert.Equal(11, afterActivity.GetProperty("ageMinutes").GetInt32());
        Assert.Equal(activityAt, afterActivity.GetProperty("lastActivityAt").GetDateTimeOffset());
        Assert.Empty(D09BActivity(await State(owner), "queue_warning"));

        // Exactly 30 minutes idle is not "past" the threshold; 31 minutes crosses it once.
        clock.Now = activityAt.AddMinutes(30);
        var boundary = D09BQueueItem(await D09BQueueJson(op), item.MessageId).GetProperty("queueWarning");
        Assert.False(boundary.GetProperty("warned").GetBoolean());
        Assert.Equal(30, boundary.GetProperty("ageMinutes").GetInt32());
        Assert.Empty(D09BActivity(await State(owner), "queue_warning"));

        clock.Now = activityAt.AddMinutes(31);
        var crossed = D09BQueueItem(await D09BQueueJson(op), item.MessageId).GetProperty("queueWarning");
        Assert.True(crossed.GetProperty("warned").GetBoolean());
        Assert.Equal(31, crossed.GetProperty("ageMinutes").GetInt32());
        Assert.Equal(activityAt, crossed.GetProperty("lastActivityAt").GetDateTimeOffset());
        Assert.Equal(claimAt, crossed.GetProperty("claimedAt").GetDateTimeOffset());
        Assert.Single(D09BActivity(await State(owner), "queue_warning"));
        _ = await D09BQueueJson(op);
        Assert.Single(D09BActivity(await State(owner), "queue_warning"));

        // Transfer at +55 resets the clock and starts a new ownership cycle.
        clock.Now = claimAt.AddMinutes(55);
        var current = Assert.Single(await Queue(op));
        using var transferResponse = await PostCommand(op, current, "transfer", target: "303");
        Assert.True(transferResponse.IsSuccessStatusCode, await transferResponse.Content.ReadAsStringAsync());
        var transferred = (await transferResponse.Content.ReadFromJsonAsync<ReviewItem>())!;
        Assert.Equal("303", transferred.Owner);
        Assert.False(transferred.QueueWarning!.Warned);
        Assert.Equal(0, transferred.QueueWarning.AgeMinutes);

        clock.Now = claimAt.AddMinutes(55 + 26);
        var afterTransferIdle = D09BQueueItem(await D09BQueueJson(op), item.MessageId).GetProperty("queueWarning");
        Assert.False(afterTransferIdle.GetProperty("warned").GetBoolean());
        Assert.Equal(26, afterTransferIdle.GetProperty("ageMinutes").GetInt32());
        Assert.Equal(claimAt.AddMinutes(55), afterTransferIdle.GetProperty("lastActivityAt").GetDateTimeOffset());
        Assert.Single(D09BActivity(await State(owner), "queue_warning"));

        clock.Now = claimAt.AddMinutes(55 + 31);
        var secondWarning = D09BQueueItem(await D09BQueueJson(op), item.MessageId).GetProperty("queueWarning");
        Assert.True(secondWarning.GetProperty("warned").GetBoolean());
        Assert.Equal(31, secondWarning.GetProperty("ageMinutes").GetInt32());
        Assert.Equal("101", secondWarning.GetProperty("escalatedTo").GetString());
        Assert.Equal(claimAt.AddMinutes(55), secondWarning.GetProperty("lastActivityAt").GetDateTimeOffset());
        Assert.Equal(claimAt.AddMinutes(55), secondWarning.GetProperty("claimedAt").GetDateTimeOffset());
        Assert.Equal(2, D09BActivity(await State(owner), "queue_warning").Length);
        var auditWarnings = (await D09BSettings(manager)).GetProperty("warnings").EnumerateArray().ToArray();
        Assert.Equal(2, auditWarnings.Length);
        Assert.Equal(new[] { "302", "303" }, auditWarnings.Select(x => x.GetProperty("owner").GetString()).ToArray());
        _ = await D09BQueueJson(op);
        Assert.Equal(2, D09BActivity(await State(owner), "queue_warning").Length);
    }

    // E2E-D09B-4: warning is advisory (no auto-release); lease release/expiry lets another claim;
    // settings/warnings/audit persist across restart; null disables; unauthorized roles get 403.
    [StageFact]
    public async Task D09B_4_ReturnReleaseLetsAnotherClaimUnauthorized403AndRestartPersistence()
    {
        using var db = new StageTests.StageSandbox();
        using var sandbox = new Sandbox(
            additionalStaff: [D09BManager, D09BManager2, D09BOperator, D09BOperator2, D09BSupport],
            reviewPolicy: D09BReviewPolicy,
            managerPolicy: D09BPolicySettings);
        sandbox.Activate(db.Connection);
        var clock = new TestClock { Now = DateTimeOffset.Parse("2026-01-15T19:00:00+03:30") };
        var claimAt = clock.Now;
        using (var seed = new Pilot(PilotSettings.Load(AppContext.BaseDirectory), clock))
        {
            SeedReview(seed, Group12, 801, "17:30", "00041");
            seed.Allow(OwnerAccount, Group12, D09BOperator.TelegramId, StaffRole.Operator);
            seed.Allow(OwnerAccount, Group12, D09BOperator2.TelegramId, StaffRole.Operator);
        }
        int messageId;
        DateTimeOffset firstClaimExpires;
        using (var host = sandbox.Host(new FakeTelegram(), new FakeModel(), approve: true, clock: clock, backgroundWorkers: false))
        using (var owner = Client(host))
        using (var manager = D09BClient(host, D09BManagerToken))
        using (var op = D09BClient(host, D09BOperatorToken))
        using (var op2 = D09BClient(host, D09BOperator2Token))
        using (var support = D09BClient(host, D09BSupportToken))
        {
            var configured = await D09BPreview(manager, 30, 0);
            await D09BConfirm(manager, configured.GetProperty("preview").GetGuid());
            var item = Assert.Single(await Queue(op));
            messageId = item.MessageId;
            var claimed = await Change(op, item, "claim");
            firstClaimExpires = claimed.ClaimExpires!.Value;

            clock.Now = claimAt.AddMinutes(31);
            var warned = D09BQueueItem(await D09BQueueJson(op2), messageId);
            Assert.True(warned.GetProperty("queueWarning").GetProperty("warned").GetBoolean());
            Assert.Equal("302", warned.GetProperty("owner").GetString());
            Assert.False(warned.GetProperty("canClaim").GetBoolean());
            Assert.Equal(firstClaimExpires, warned.GetProperty("claimExpires").GetDateTimeOffset());
            Assert.Single(D09BActivity(await State(owner), "queue_warning"));

            // Lease expiry releases the case; warning evaluation does not warn an inactive claim.
            clock.Now = claimAt.AddMinutes(121);
            var released = D09BQueueItem(await D09BQueueJson(op2), messageId);
            Assert.Equal(JsonValueKind.Null, released.GetProperty("owner").ValueKind);
            Assert.True(released.GetProperty("canClaim").GetBoolean());
            Assert.Single(D09BActivity(await State(owner), "queue_warning"));

            var reclaimed = (await Change(op2, (await Queue(op2)).Single(), "claim"));
            Assert.Equal("303", reclaimed.Owner);
            var reclaimAt = clock.Now;
            clock.Now = reclaimAt.AddMinutes(31);
            var second = D09BQueueItem(await D09BQueueJson(op2), messageId).GetProperty("queueWarning");
            Assert.True(second.GetProperty("warned").GetBoolean());
            Assert.Equal(31, second.GetProperty("ageMinutes").GetInt32());
            Assert.Equal("101", second.GetProperty("escalatedTo").GetString());
            var activity = D09BActivity(await State(owner), "queue_warning");
            Assert.Equal(2, activity.Length);
            var warnings = (await D09BSettings(manager)).GetProperty("warnings").EnumerateArray().ToArray();
            Assert.Equal(new[] { "302", "303" }, warnings.Select(x => x.GetProperty("owner").GetString()).ToArray());
        }

        using (var restarted = sandbox.Host(new FakeTelegram { StopPolling = true }, new FakeModel(), approve: true,
            clock: clock, backgroundWorkers: false))
        using (var owner = Client(restarted))
        using (var manager = D09BClient(restarted, D09BManagerToken))
        using (var op2 = D09BClient(restarted, D09BOperator2Token))
        using (var op = D09BClient(restarted, D09BOperatorToken))
        using (var support = D09BClient(restarted, D09BSupportToken))
        {
            var persisted = await D09BSettings(manager);
            Assert.Equal(30, persisted.GetProperty("warningMinutes").GetInt32());
            Assert.Equal(1, persisted.GetProperty("version").GetInt64());
            Assert.Equal(1, persisted.GetProperty("history").GetArrayLength());
            Assert.Equal(2, persisted.GetProperty("warnings").GetArrayLength());
            var item = D09BQueueItem(await D09BQueueJson(op2), messageId);
            Assert.Equal("303", item.GetProperty("owner").GetString());
            Assert.True(item.GetProperty("queueWarning").GetProperty("warned").GetBoolean());
            Assert.Equal(2, D09BActivity(await State(owner), "queue_warning").Length);

            // null disables subsequent warning display/evaluation; existing audit history stays.
            var disable = await D09BPreview(manager, null, 1);
            await D09BConfirm(manager, disable.GetProperty("preview").GetGuid());
            var disabled = await D09BSettings(manager);
            Assert.Equal(JsonValueKind.Null, disabled.GetProperty("warningMinutes").ValueKind);
            Assert.Equal(2, disabled.GetProperty("version").GetInt64());
            Assert.Equal(2, disabled.GetProperty("warnings").GetArrayLength());
            clock.Now = clock.Now.AddMinutes(60);
            var noWarning = D09BQueueItem(await D09BQueueJson(op2), messageId);
            Assert.Equal(JsonValueKind.Null, noWarning.GetProperty("queueWarning").ValueKind);
            Assert.Equal(2, D09BActivity(await State(owner), "queue_warning").Length);

            Assert.Equal(HttpStatusCode.Forbidden, (await op.GetAsync(D09BSettingsPath)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync(D09BSettingsPath)).StatusCode);
            using var opPreview = await op.PostAsJsonAsync(D09BPreviewPath, new { warningMinutes = 20, expectedVersion = 2 });
            Assert.Equal(HttpStatusCode.Forbidden, opPreview.StatusCode);
            using var supportConfirm = await support.PostAsJsonAsync(D09BConfirmPath, new { preview = Guid.NewGuid() });
            Assert.Equal(HttpStatusCode.Forbidden, supportConfirm.StatusCode);
        }
    }
}
