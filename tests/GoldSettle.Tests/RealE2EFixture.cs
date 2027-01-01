using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using Xunit;

// E01 — real browser→API→PostgreSQL E2E fixture generator.
//
// Gated by GOLDSETTLE_REAL_E2E_FIXTURE (a private temporary directory outside the
// repository). When set, this generator:
//   1. creates a disposable goldsettle_stage_* database on the server named by
//      GOLDSETTLE_TEST_PG (never a production database),
//   2. writes a synthetic PilotState snapshot (no real customer data) and stages it
//      with the existing LegacyStage.Import path,
//   3. writes config.json for a real compiled panel backed by that database, with
//      synthetic fixture-only staff tokens (owner 'a'*64, operator 'b'*64, manager 'c'*64)
//      and a seeded D11 manager daily report visible to owner and manager,
//   4. writes fixture.json describing the temp instance.
// Without the environment variable this test is a no-op, so normal test runs and the
// default build stay inert. Run with GOLDSETTLE_REAL_E2E_CLEANUP=1 to drop the
// disposable database recorded in fixture.json.
public sealed class RealE2EFixture
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string OwnerToken = new('a', 64);
    private static readonly string ManagerToken = new('c', 64);
    private static readonly string OperatorToken = new('b', 64);
    private static readonly string AccountantToken = new('e', 64);
    private static readonly string AppToken = new('2', 64);
    private static readonly string SupportToken = new('d', 64);
    // AUTH-05: synthetic panel accounts/credentials for the S-17 username/password + first-screen
    // role login real-browser E2E. Independent of Telegram/config staff; fixture-only synthetic
    // values (never production credentials); five primary-role accounts plus one forced-change
    // temporary-password account. Only salted PBKDF2 hashes are persisted.
    private const string PanelOwnerUsername = "owner.panel";
    private const string PanelOwnerPassword = "AUTH05-Synthetic-Owner-Pass-1a";
    private const string PanelManagerUsername = "manager.panel";
    private const string PanelManagerPassword = "AUTH05-Synthetic-Manager-Pass-2b";
    private const string PanelOperatorUsername = "operator.panel";
    private const string PanelOperatorPassword = "AUTH05-Synthetic-Operator-Pass-3c";
    private const string PanelAccountantUsername = "accountant.panel";
    private const string PanelAccountantPassword = "AUTH05-Synthetic-Accountant-Pass-4d";
    private const string PanelSupportUsername = "support.panel";
    private const string PanelSupportPassword = "AUTH05-Synthetic-Support-Pass-5e";
    private const string PanelTempOperatorUsername = "operator.temp";
    private const string PanelTempOperatorPassword = "AUTH05-Synthetic-Temp-Pass-6f";
    private static readonly Guid PanelOwnerAccountId = Guid.Parse("20260115-0000-0000-0000-0000000a0501");
    private static readonly Guid PanelManagerAccountId = Guid.Parse("20260115-0000-0000-0000-0000000a0502");
    private static readonly Guid PanelOperatorAccountId = Guid.Parse("20260115-0000-0000-0000-0000000a0503");
    private static readonly Guid PanelAccountantAccountId = Guid.Parse("20260115-0000-0000-0000-0000000a0504");
    private static readonly Guid PanelSupportAccountId = Guid.Parse("20260115-0000-0000-0000-0000000a0505");
    private static readonly Guid PanelTempOperatorAccountId = Guid.Parse("20260115-0000-0000-0000-0000000a0506");
    // AUTH-07 (tests/e2e-real/57-auth-role-negative.cjs): optional additive synthetic multi-role
    // panel account with explicit customer/group scope and no Telegram numeric id (primary Operator,
    // additional non-Owner roles Manager + Accountant). Off by default so every other fixture keeps
    // its exact six-account set; enabled only by the AUTH-07 negative-matrix script.
    private static bool Auth07Enabled() =>
        Environment.GetEnvironmentVariable("GOLDSETTLE_REAL_E2E_AUTH07") == "1";
    private const string PanelMatrixUsername = "matrix.roles";
    private const string PanelMatrixPassword = "AUTH07-Synthetic-Matrix-Pass-8h";
    private static readonly Guid PanelMatrixAccountId = Guid.Parse("20260115-0000-0000-0000-0000000a0701");
    private const long OwnerId = 101;
    private const long OperatorId = 102;
    private const long ManagerId = 103;
    private const long SupportId = 104;
    private const long AccountantId = 105;
    private const long ObservedMemberId = 777001;
    private const long LeftMemberId = 777002;
    private const long CustomerLinkMemberId = 777003;
    private const long RepresentativeCandidateId = 777004;
    private const long RowRoleMemberId = 777005;
    private const long GroupChatId = -1201;
    private static readonly Guid LeaveEventId = Guid.Parse("20260115-0000-0000-0000-000000077702");
    private static readonly Guid CustomerLinkProfileId = Guid.Parse("20260115-0000-0000-0000-000000000021");
    private const string SeededDay = "2026-01-15";
    private const int AppOrderId = 1;
    private const long AppChannelId = long.MaxValue - 12;
    private static readonly Guid AppCustomerId = Guid.Parse("20260115-0000-0000-0000-000000000012");
    private static readonly Guid AppSuccessfulPaymentId = Guid.Parse("20260115-0000-0000-0000-000000000101");
    private static readonly Guid AppCorrectedPaymentId = Guid.Parse("20260115-0000-0000-0000-000000000102");

    // C11U3 (S-14 L3-real, tests/e2e-real/40-group-access.cjs): optional synthetic extra customers
    // (31/32), three observed legacy discovery challenges and a persisted legacy conflict for customer
    // 21 (two active bindings + two group rows). Off by default so every other fixture stays unchanged.
    private static bool C11U3Enabled() =>
        Environment.GetEnvironmentVariable("GOLDSETTLE_REAL_E2E_C11U3_CONFLICT") == "1";
    private static readonly Guid C11U3Profile31Id = Guid.Parse("20260115-0000-0000-0000-000000000031");
    private static readonly Guid C11U3Profile32Id = Guid.Parse("20260115-0000-0000-0000-000000000032");
    private static readonly Guid C11U3Discovery12Id = Guid.Parse("20260115-0000-0000-0000-0000000001d1");
    private static readonly Guid C11U3Discovery21Id = Guid.Parse("20260115-0000-0000-0000-0000000001d2");
    private static readonly Guid C11U3Discovery32Id = Guid.Parse("20260115-0000-0000-0000-0000000001d3");
    private const long C11U3ConflictChatA = -1402;
    private const long C11U3ConflictChatB = -1403;
    private const long C11U3DiscoveryChat12 = -1406;
    private const long C11U3DiscoveryChat21 = -1405;
    private const long C11U3DiscoveryChat32 = -1407;

    // D07U (S-11 L3-real, tests/e2e-real/49-creditor-copy-preview.cjs): optional synthetic verified
    // ordinary posting with the fixed six-field summary, an authorized summary delivery to the
    // receiver group and a sealed original receipt. Off by default so every other fixture stays unchanged.
    private static bool D07UEnabled() =>
        Environment.GetEnvironmentVariable("GOLDSETTLE_REAL_E2E_D07U") == "1";
    private const int D07UOrderId = 2;
    private const int D07UMessageSourceId = 5;
    private const int D07UMessageReceiptId = 6;
    private const long D07UPayerChatId = -2101;
    private const long D07UAmountIrr = 1_000_000_000;
    private const string D07UBank = "Test A";
    private const string D07UIdentifier = "001234";
    private const int D07UClaimReviewVersion = 1;
    private static readonly Guid D07UPlanId = Guid.Parse("20260115-0000-0000-0000-0000000000d7");
    private static readonly Guid D07UPlanKey = Guid.Parse("20260115-0000-0000-0000-0000000000d8");
    private static readonly Guid D07UClaimId = Guid.Parse("20260115-0000-0000-0000-0000000000c7");
    private static SavedOriginal? D07UOriginal;

    // D06AU (S-09 L3-real, tests/e2e-real/51-non-collection.cjs): optional synthetic non-collection
    // fixtures — one on-time verified posting whose bank day / slip day is the fixture-generated
    // Tehran day (reporting before 18:00 Tehran queues the existing correction once) and one late
    // verified posting whose bank day / slip day is the previous Tehran day (late report is flagged
    // for reconciliation review with no automatic correction). Off by default so every other fixture
    // stays unchanged. Test-only synthetic state on the disposable database; no product path changed.
    private static bool D06AUEnabled() =>
        Environment.GetEnvironmentVariable("GOLDSETTLE_REAL_E2E_D06AU") == "1";
    private const int D06AUMessageOnTime = 5;
    private const int D06AUMessageLate = 6;
    private const int D06AUOnOrderId = 2;
    private const int D06AULateOrderId = 3;
    private const long D06AUPayerChatId = -2101;
    private const long D06AUAmountIrr = 1_000_000_000;
    private const string D06AUBank = "Test A";
    private static readonly Guid D06AUOnClaimId = Guid.Parse("20260115-0000-0000-0000-00000000d6a1");
    private static readonly Guid D06AULateClaimId = Guid.Parse("20260115-0000-0000-0000-00000000d6a2");
    private static readonly Guid D06AUOnPlanId = Guid.Parse("20260115-0000-0000-0000-00000000d6b1");
    private static readonly Guid D06AULatePlanId = Guid.Parse("20260115-0000-0000-0000-00000000d6b2");

    // V08 (review finding T03): CREATE/DROP DATABASE on the shared Docker Desktop instance can
    // wait for a long checkpoint sync (observed 30-38 s), so the Npgsql default 30 s command
    // timeout can cancel the command mid-checkpoint. This is the single shared 240 s timeout for
    // every test-scoped PostgreSQL CREATE/DROP DATABASE command (fixture generation, fixture
    // cleanup, round clone/drop and the V01 task test database helper).
    internal const int DatabaseOperationTimeoutSeconds = 240;

    internal static string TokenSha256(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    // UXC1: an optional synthetic Support staff token for the login non-access-state
    // E2E. Off by default so existing fixtures keep their exact staff/member counts;
    // enabled only by a test script that sets GOLDSETTLE_REAL_E2E_SUPPORT=1.
    private static bool SupportEnabled() =>
        Environment.GetEnvironmentVariable("GOLDSETTLE_REAL_E2E_SUPPORT") == "1";

    // UXC4: an optional synthetic Accountant staff token for the all-role visual-token
    // overflow sweep. Off by default so existing fixtures keep their exact staff/member
    // counts; enabled only by a test script that sets GOLDSETTLE_REAL_E2E_ACCOUNTANT=1.
    private static bool AccountantEnabled() =>
        Environment.GetEnvironmentVariable("GOLDSETTLE_REAL_E2E_ACCOUNTANT") == "1";

    // UXC5: optional synthetic Activity rows (previously-unmapped server kinds) and two
    // synthetic orders that expose the order cancellation request/confirm buttons for the
    // Persian-label and danger-button E2E. Off by default so existing fixtures keep their
    // exact order/activity sets; enabled only by a test script that sets
    // GOLDSETTLE_REAL_E2E_UXC5=1.
    private static bool Uxc5Enabled() =>
        Environment.GetEnvironmentVariable("GOLDSETTLE_REAL_E2E_UXC5") == "1";

    // D01U: optional synthetic FakeKimia S13 journal (authoritative base snapshot) and one
    // seeded valued trade approved on 2026-01-15 at Tehran 00:15 (UTC date 2026-01-14, creation
    // Tehran date 2026-01-14) so the Q-23 obligation due display is proven from the stored
    // approval date and not from creation/UTC/client dates. Off by default so existing fixtures
    // keep their exact state; enabled only by tests/e2e-real/15-trade-registry.cjs.
    private static bool D01UEnabled() =>
        Environment.GetEnvironmentVariable("GOLDSETTLE_REAL_E2E_D01U") == "1";
    private static readonly Guid D01USeedTradeId = Guid.Parse("20260115-0000-0000-0000-0000000000d1");
    private const string D01USeedGanjinehId = "D01U-SEED-0001";

    // D05U (S-05 L3-real, tests/e2e-real/04-multi-obligation.cjs): optional synthetic open obligations
    // (300/500/200M IRR for customer 12), two synthetic receipt readings (600M same-day receipt that
    // produces the Q-22 500-then-100 shares, and a 1,200M over-total receipt for the existing
    // OverShare/split mismatch path), payment-matching + review-queue policies (owner-only split
    // approver) and the mock FakeKimia journal. Off by default so every other fixture stays unchanged.
    private static bool D05UEnabled() =>
        Environment.GetEnvironmentVariable("GOLDSETTLE_REAL_E2E_D05U") == "1";
    private static readonly Guid D05UTradeId = Guid.Parse("20260115-0000-0000-0000-0000000000d5");
    private static readonly Guid D05UObligation300 = Guid.Parse("20260115-0000-0000-0000-000000000300");
    private static readonly Guid D05UObligation500 = Guid.Parse("20260115-0000-0000-0000-000000000500");
    private static readonly Guid D05UObligation200 = Guid.Parse("20260115-0000-0000-0000-000000000200");
    private const int D05UReceiptMessageA = 5;
    private const int D05UReceiptMessageB = 6;

    private static PaymentMatchingSettings D05UPaymentMatching() => new(true, "synthetic-1",
        [
            new("Test A", "PAYA", "transfer", "v2", "tracking", "tracking", "AB-[0-9]{4}"),
            new("Test A", "SATNA", "transfer", "v2", "tracking", "tracking", "[0-9]{2}")
        ], SplitsEnabled: true, SplitApprovers: [OwnerId]);

    private static ReviewPolicy D05UReviewPolicy() => new(true, 600, new() { [OwnerId] = 8, [OperatorId] = 8 });
    private static readonly Guid Uxc5RequestCancelPlanId = Guid.Parse("20260115-0000-0000-0000-0000000000c1");
    private static readonly Guid Uxc5ConfirmCancelPlanId = Guid.Parse("20260115-0000-0000-0000-0000000000c2");
    private static readonly string[] Uxc5ActivityKinds =
    [
        "customer_sender", "owner_bootstrap", "group_link", "group_member", "group_member_ack",
        "group_member_refresh", "group_migrate", "group_revoke", "group_discovery", "allocation_reserved",
        "authorization_denied", "intake_quarantine", "manual_import", "media_failure", "media_retry",
        "membership_change", "receipt_analysis", "recovery_started", "recovery_resumed", "sensitive_approval",
        "settlement_close", "summary_follow_up", "trade", "trade_review",
        "release_intake_blocked", "release_flag_requested", "release_flag_approved", "release_flag_rejected",
        "release_stopped", "release_resumed", "release_rolled_back", "release_decision",
        "release_shadow_matched", "release_shadow_discrepancy", "release_discrepancy_resolved",
        "app_text", "app_document", "app_dispute", "app_correction_requested", "app_collection_claim",
        "app_receipt_acknowledged"
    ];

    [Fact]
    public void RealE2EFixtureGeneratesSyntheticPanelStateAndDisposableDatabase()
    {
        if (Environment.GetEnvironmentVariable("GOLDSETTLE_REAL_E2E_CLEANUP") == "1") return;
        var directory = Environment.GetEnvironmentVariable("GOLDSETTLE_REAL_E2E_FIXTURE");
        if (string.IsNullOrWhiteSpace(directory)) return;
        directory = Path.GetFullPath(directory);
        var pg = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_PG");
        if (string.IsNullOrWhiteSpace(pg))
            throw new InvalidOperationException("Set GOLDSETTLE_TEST_PG to a disposable PostgreSQL server with CREATE DATABASE access.");

        Directory.CreateDirectory(directory);
        var dataPath = Path.Combine(directory, "data");
        Directory.CreateDirectory(dataPath);
        if (D07UEnabled())
        {
            // D07U synthetic sealed original receipt for the verified posting (synthetic bytes only).
            D07UOriginal = new Originals(dataPath).Store(D07UMessageReceiptId, ".pdf",
                Encoding.ASCII.GetBytes("%PDF-D07U-synthetic-original"));
        }
        if (D01UEnabled() || D05UEnabled() || D06AUEnabled())
        {
            // Authoritative FakeKimia S13 journal base (one synthetic cash snapshot for customer 12);
            // PolicyFakeBalances requires an existing committed journal before any mock posting.
            using var kimia = new FakeKimia(dataPath, "S13", TimeProvider.System);
            kimia.SetCashBalance("12", new DateOnly(2026, 1, 15), 1_000_000_000);
        }
        var database = FixtureDatabaseName();
        var admin = new NpgsqlConnectionStringBuilder(pg) { Pooling = false };
        var target = new NpgsqlConnectionStringBuilder(admin.ConnectionString) { Database = database, Pooling = false };
        using (var connection = new NpgsqlConnection(admin.ConnectionString))
        {
            connection.Open();
            using var create = new NpgsqlCommand($"CREATE DATABASE {database}", connection)
            {
                CommandTimeout = RealE2EFixture.DatabaseOperationTimeoutSeconds
            };
            create.ExecuteNonQuery();
        }

        var snapshotPath = Path.Combine(dataPath, "store.json");
        File.WriteAllText(snapshotPath, JsonSerializer.Serialize(Snapshot(), Json));
        var staged = LegacyStage.Import(target.ConnectionString, snapshotPath);
        // Test-only fixture setup on this disposable goldsettle_stage_* database:
        // activate the staged store and make the synthetic order visible to the
        // customer-app read route (legacy-imported orders are quarantined by design).
        using (var store = new RuntimeStore(target.ConnectionString, dataPath, activate: true, OwnerId)) { }
        using (var store = new RuntimeStore(target.ConnectionString, dataPath, activate: false, OwnerId))
        {
            var state = store.Load();
            var order = state.Orders.Single(item => item.Id == AppOrderId);
            state.Orders[state.Orders.IndexOf(order)] = order with { Quarantined = false };
            if (Uxc5Enabled())
                foreach (var id in new[] { 2, 3 })
                {
                    var seeded = state.Orders.Single(item => item.Id == id);
                    state.Orders[state.Orders.IndexOf(seeded)] = seeded with { Quarantined = false };
                }
            if (D05UEnabled())
                foreach (var id in new[] { D05UReceiptMessageA, D05UReceiptMessageB })
                {
                    // Activation quarantines imported inbox rows; the synthetic D05U receipt receipts are
                    // released exactly like the existing synthetic order release above (fixture data only).
                    var seeded = state.Messages.Single(item => item.Id == id);
                    state.Messages[state.Messages.IndexOf(seeded)] = seeded with { Quarantined = false };
                }
            if (D07UEnabled())
            {
                // Same synthetic release for the D07U verified-posting order added to the snapshot.
                var seeded = state.Orders.Single(item => item.Id == D07UOrderId);
                state.Orders[state.Orders.IndexOf(seeded)] = seeded with { Quarantined = false };
            }
            if (D06AUEnabled())
            {
                // Same synthetic release for the D06AU verified-posting orders/messages added to the
                // snapshot (activation quarantines imported inbox rows by design).
                foreach (var id in new[] { D06AUOnOrderId, D06AULateOrderId })
                {
                    var seeded = state.Orders.Single(item => item.Id == id);
                    state.Orders[state.Orders.IndexOf(seeded)] = seeded with { Quarantined = false };
                }
                foreach (var id in new[] { D06AUMessageOnTime, D06AUMessageLate })
                {
                    var seeded = state.Messages.Single(item => item.Id == id);
                    state.Messages[state.Messages.IndexOf(seeded)] = seeded with { Quarantined = false };
                }
            }
            store.Save(state, dataPath);
        }

        if (C11U3Enabled()) SeedC11U3Conflict(target.ConnectionString);
        var port = FixturePort();
        var settings = new PilotSettings
        {
            DataPath = dataPath,
            StoreConnection = target.ConnectionString,
            ActivateStagedStore = true,
            Panel = new(port),
            Telegram = new(),
            Ollama = new(),
            Staff = StaffAccounts(),
            AppSimulationEnabled = true,
            MockPostingEnabled = true,
            SummaryRecipients = D07UEnabled() ? [GroupChatId] : [],
            PaymentMatching = D05UEnabled() ? D05UPaymentMatching() : new(),
            ReviewQueue = D05UEnabled() ? D05UReviewPolicy() : new(),
            AppAccounts = [new(AppCustomerId, "12", AppChannelId, 1, TokenSha256(AppToken))],
            ManagerPolicy = new(Scopes: new Dictionary<long, ManagerScope> { [ManagerId] = new(["12"]) }),
            ManagerReports = new(false, null, Array.Empty<long>())
        };
        var configPath = Path.Combine(directory, "config.json");
        File.WriteAllText(configPath, JsonSerializer.Serialize(settings, Json));
        File.WriteAllText(Path.Combine(directory, "fixture.json"), JsonSerializer.Serialize(new
        {
            root = directory,
            configPath,
            dataPath,
            snapshotPath,
            panelPort = port,
            database,
            ownerToken = OwnerToken,
            operatorToken = OperatorToken,
            managerToken = ManagerToken,
            accountantToken = AccountantEnabled() ? AccountantToken : null,
            supportToken = SupportEnabled() ? SupportToken : null,
            appToken = AppToken,
            panelLogins = new
            {
                owner = new { username = PanelOwnerUsername, password = PanelOwnerPassword, role = "owner", mustChangePassword = false },
                manager = new { username = PanelManagerUsername, password = PanelManagerPassword, role = "manager", mustChangePassword = false },
                @operator = new { username = PanelOperatorUsername, password = PanelOperatorPassword, role = "operator", mustChangePassword = false },
                accountant = new { username = PanelAccountantUsername, password = PanelAccountantPassword, role = "accountant", mustChangePassword = false },
                support = new { username = PanelSupportUsername, password = PanelSupportPassword, role = "support", mustChangePassword = false },
                tempOperator = new { username = PanelTempOperatorUsername, password = PanelTempOperatorPassword, role = "operator", mustChangePassword = true },
                auth07 = Auth07Enabled() ? new
                {
                    username = PanelMatrixUsername, password = PanelMatrixPassword, role = "operator",
                    mustChangePassword = false, additionalRoles = new[] { "manager", "accountant" },
                    customerScope = new[] { "12" }, groupScope = new[] { GroupChatId }
                } : null
            },
            ownerId = OwnerId,
            operatorId = OperatorId,
            managerId = ManagerId,
            accountantId = AccountantEnabled() ? AccountantId : (long?)null,
            supportId = SupportEnabled() ? SupportId : (long?)null,
            uxc5 = Uxc5Enabled(),
            d01u = D01UEnabled(),
            d05u = D05UEnabled(),
            d01uSeedTradeId = D01UEnabled() ? D01USeedTradeId.ToString() : null,
            d01uSeedGanjinehId = D01UEnabled() ? D01USeedGanjinehId : null,
            groupChatId = GroupChatId,
            groupTitle = "گروه آزمایشی مصنوعی",
            observedMemberId = ObservedMemberId,
            leftMemberId = LeftMemberId,
            customerLinkMemberId = CustomerLinkMemberId,
            representativeCandidateId = RepresentativeCandidateId,
            rowRoleMemberId = RowRoleMemberId,
            leaveEventId = LeaveEventId.ToString(),
            customerProfileId = AppCustomerId.ToString(),
            customerLinkProfileId = CustomerLinkProfileId.ToString(),
            reportDay = SeededDay,
            reportKey = "report:2026-01-15:101",
            managerReportKey = "report:2026-01-15:103",
            customer = "12",
            dueAmountIrr = "8000000000",
            appCustomer = "12",
            appOrderId = AppOrderId,
            appPaymentStatuses = new[] { "successful", "corrected" },
            appPaymentIds = new[] { AppSuccessfulPaymentId.ToString(), AppCorrectedPaymentId.ToString() },
            stageSourceSha256 = staged.SourceSha256,
            c11u3 = C11U3Enabled(),
            c11u3Profiles = C11U3Enabled() ? new
            {
                customer31 = C11U3Profile31Id.ToString(),
                customer32 = C11U3Profile32Id.ToString(),
                discovery12 = C11U3Discovery12Id.ToString(),
                discovery21 = C11U3Discovery21Id.ToString(),
                discovery32 = C11U3Discovery32Id.ToString()
            } : null,
            c11u3ConflictChats = C11U3Enabled() ? new[] { "-1402", "-1403" } : null,
            d07u = D07UEnabled(),
            d06au = D06AUEnabled(),
            d06auOnTimePaymentId = D06AUEnabled() ? D06AUOnClaimId.ToString() : null,
            d06auLatePaymentId = D06AUEnabled() ? D06AULateClaimId.ToString() : null,
            d06auMessageOnTime = D06AUEnabled() ? D06AUMessageOnTime : (int?)null,
            d06auMessageLate = D06AUEnabled() ? D06AUMessageLate : (int?)null,
            d06auOnTimeDay = D06AUEnabled() ? (DateOnly?)D06AUOnTimeDay() : null,
            d06auLateDay = D06AUEnabled() ? (DateOnly?)D06AULateDay() : null,
            d06auOnTimeCutoffTehran = D06AUEnabled() ? "18:00" : null,
            d07uOrderId = D07UEnabled() ? D07UOrderId : (int?)null,
            d07uPaymentId = D07UEnabled() ? D07UClaimId.ToString() : null,
            d07uSummary = D07UEnabled() ? new
            {
                instructionId = $"GS-{D07UOrderId}",
                amount = D07UAmountIrr.ToString(CultureInfo.InvariantCulture) + " ریال",
                bankTime = "2026-01-15 17:15:12 تهران",
                status = "ثبت شد",
                bank = D07UBank,
                tracking = "tracking " + D07UIdentifier
            } : null
        }, Json));
        // V06: leave no idle pooled connection to the generated template database, so a
        // round template is immediately cloneable by the runner helper process.
        NpgsqlConnection.ClearAllPools();
    }

    [Fact]
    public void RealE2EFixtureDropsDisposableDatabase()
    {
        if (Environment.GetEnvironmentVariable("GOLDSETTLE_REAL_E2E_CLEANUP") != "1") return;
        var directory = Environment.GetEnvironmentVariable("GOLDSETTLE_REAL_E2E_FIXTURE");
        if (string.IsNullOrWhiteSpace(directory)) return;
        var manifestPath = Path.Combine(Path.GetFullPath(directory), "fixture.json");
        if (!File.Exists(manifestPath)) return;
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var database = manifest.RootElement.GetProperty("database").GetString();
        if (database is null || !database.StartsWith("goldsettle_stage_", StringComparison.Ordinal) ||
            !database.All(c => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_'))
            throw new InvalidOperationException("Refusing to drop a non-disposable database name.");
        var pg = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_PG");
        if (string.IsNullOrWhiteSpace(pg))
            throw new InvalidOperationException("Set GOLDSETTLE_TEST_PG for fixture cleanup.");
        var admin = new NpgsqlConnectionStringBuilder(pg) { Pooling = false };
        using var connection = new NpgsqlConnection(admin.ConnectionString);
        connection.Open();
        using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {database} WITH (FORCE)", connection)
        {
            CommandTimeout = RealE2EFixture.DatabaseOperationTimeoutSeconds
        };
        drop.ExecuteNonQuery();
    }

    private static StaffAccount[] StaffAccounts()
    {
        var accounts = new List<StaffAccount>
        {
            new(OwnerId, StaffRole.Owner, TokenSha256(OwnerToken)),
            new(OperatorId, StaffRole.Operator, TokenSha256(OperatorToken)),
            new(ManagerId, StaffRole.Manager, TokenSha256(ManagerToken))
        };
        if (SupportEnabled()) accounts.Add(new(SupportId, StaffRole.Support, TokenSha256(SupportToken)));
        if (AccountantEnabled()) accounts.Add(new(AccountantId, StaffRole.Accountant, TokenSha256(AccountantToken)));
        return accounts.ToArray();
    }

    private static int FixturePort()
    {
        var configured = Environment.GetEnvironmentVariable("GOLDSETTLE_REAL_E2E_PORT");
        if (int.TryParse(configured, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1024 and <= 65535)
            return port;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var chosen = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return chosen;
    }

    // V03: an optional deterministic name for a disposable template database generated
    // by the round runner. Without the env var the original random goldsettle_stage_<hex>
    // name is used unchanged. Only round-owned names are accepted (never the application DB).
    private static readonly Regex RoundDatabaseName = new("^goldsettle_stage_v03_[a-z0-9_]+$", RegexOptions.Compiled);

    private static string FixtureDatabaseName()
    {
        var configured = Environment.GetEnvironmentVariable("GOLDSETTLE_REAL_E2E_DATABASE");
        if (string.IsNullOrWhiteSpace(configured))
            return "goldsettle_stage_" + Guid.NewGuid().ToString("N");
        if (configured.Length > 63 || !RoundDatabaseName.IsMatch(configured) ||
            configured.Equals("goldsettle_stage_local", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Refusing an invalid or non-round template database name.");
        return configured;
    }

    // Synthetic legacy-mode snapshot: one group/customer, a live message, a sample
    // entry message, a pending queue row, one order/entry pair and two seeded D11
    // manager daily reports (owner + manager). No real customer identifier or content.
    private static void SeedPanelAccounts(PilotState state)
    {
        var at = DateTimeOffset.Parse("2026-01-15T17:55:00+03:30", CultureInfo.InvariantCulture);
        void Add(Guid id, string username, string displayName, string password, StaffRole role, bool mustChangePassword)
        {
            state.PanelAccounts.Add(new PanelAccount(id, PanelAccountRules.NormalizeUsername(username), displayName,
                role, null, true, 1, at, at));
            state.PanelCredentials.Add(PanelPasswordHasher.CreateCredential(Guid.NewGuid(), id, password,
                mustChangePassword, version: 1, createdAt: at));
        }
        Add(PanelOwnerAccountId, PanelOwnerUsername, "مالک آزمایشی پنل", PanelOwnerPassword, StaffRole.Owner, false);
        Add(PanelManagerAccountId, PanelManagerUsername, "مدیر آزمایشی پنل", PanelManagerPassword, StaffRole.Manager, false);
        Add(PanelOperatorAccountId, PanelOperatorUsername, "اپراتور آزمایشی پنل", PanelOperatorPassword, StaffRole.Operator, false);
        Add(PanelAccountantAccountId, PanelAccountantUsername, "حسابدار آزمایشی پنل", PanelAccountantPassword, StaffRole.Accountant, false);
        Add(PanelSupportAccountId, PanelSupportUsername, "پشتیبان آزمایشی پنل", PanelSupportPassword, StaffRole.Support, false);
        Add(PanelTempOperatorAccountId, PanelTempOperatorUsername, "اپراتور تغییر گذرواژه", PanelTempOperatorPassword, StaffRole.Operator, true);
        if (Auth07Enabled())
        {
            // AUTH-07 additive synthetic matrix account: explicit customer/group scope, additional
            // non-Owner roles, no Telegram numeric id; persisted as normal salted-hash credential.
            state.PanelAccounts.Add(new PanelAccount(PanelMatrixAccountId, PanelAccountRules.NormalizeUsername(PanelMatrixUsername),
                "حساب ماتریس نقش‌ها", StaffRole.Operator, [StaffRole.Manager, StaffRole.Accountant], true, 1, at, at,
                ["12"], [GroupChatId]));
            state.PanelCredentials.Add(PanelPasswordHasher.CreateCredential(Guid.NewGuid(), PanelMatrixAccountId, PanelMatrixPassword,
                false, version: 1, createdAt: at));
        }
    }

    private static PilotState Snapshot()
    {
        var at = DateTimeOffset.Parse("2026-01-15T17:55:00+03:30", CultureInfo.InvariantCulture);
        var day = new DateOnly(2026, 1, 15);
        var state = new PilotState { Owner = OwnerId, Offset = 0 };
        SeedPanelAccounts(state);
        state.Bindings.Add(new(GroupChatId, "12", 1, OwnerId, at));
        // Legacy group grants only; the other observed members exist as observations
        // (message/chat_member) and are deliberately not legacy members or representatives.
        state.Groups.Add(new("12", GroupChatId, "گروه آزمایشی مصنوعی",
            [OwnerId, OperatorId, LeftMemberId],
            new Dictionary<long, StaffRole> { [OperatorId] = StaffRole.Operator, [LeftMemberId] = StaffRole.Operator }));
        // Synthetic member observations/events for C10U (present candidate, flagged leave, representative candidate).
        state.GroupMembers.Add(new(GroupChatId, ObservedMemberId, "مریم", "احمدی", "maryam_a", false,
            "chat_member", at.AddDays(-1), at.AddMinutes(-30), at.AddDays(-1), null, 0, "present"));
        state.GroupMembers.Add(new(GroupChatId, LeftMemberId, "حسین", "کریمی", "hkarimi", false,
            "chat_member", at.AddDays(-3), at.AddHours(-2), at.AddDays(-3), at.AddHours(-2), 0, "left", at.AddHours(-2)));
        state.GroupMembers.Add(new(GroupChatId, CustomerLinkMemberId, "نگار", "رضایی", "negar_r", false,
            "message", at.AddDays(-2), at.AddMinutes(-45), null, null, 1, "present"));
        state.GroupMembers.Add(new(GroupChatId, RepresentativeCandidateId, "سارا", "محمدی", "sara_m", false,
            "message", at.AddDays(-2), at.AddHours(-1), null, null, 2, "present"));
        state.GroupMembers.Add(new(GroupChatId, RowRoleMemberId, "رضا", "کاظمی", "reza_k", false,
            "chat_member", at.AddDays(-4), at.AddMinutes(-15), at.AddDays(-4), null, 0, "present"));
        state.GroupMemberEvents.Add(new(LeaveEventId, GroupChatId, LeftMemberId, "left", at.AddHours(-2)));
        state.Messages.Add(new(1, -1201, 41, OwnerId, "12", "text", "دستور آزمایشی مصنوعی", at, "live", "ordered"));
        state.Messages.Add(new(2, 0, 0, 0, "21", "photo", "سند آزمایشی مصنوعی", at, "sample", "booked"));
        state.Messages.Add(new(3, 0, 0, 0, "21", "photo", "بررسی سند آزمایشی مصنوعی", at, "sample", "review"));
        state.Messages.Add(new(4, -1201, 42, OwnerId, "12", "text", "پیام در صف آزمایشی مصنوعی", at, "live", "received"));
        state.Orders.Add(new(1, "12", "21", "2026-01-15", 800_000_000, 300_000_000, "DEMO-0001", 1, -1201, null));
        if (Uxc5Enabled())
        {
            // Synthetic orders exposing the cancellation request and confirm-release buttons.
            state.Orders.Add(new(2, "21", "12", "2026-01-15", 100_000_000, 0, "DEMO-0002", 1, null, -1201,
                AllocationPlanId: Uxc5RequestCancelPlanId, AllocationAmountIrr: 1_000_000_000));
            state.Orders.Add(new(3, "21", "12", "2026-01-15", 100_000_000, 0, "DEMO-0003", 1, null, -1201,
                AllocationPlanId: Uxc5ConfirmCancelPlanId, AllocationAmountIrr: 1_000_000_000,
                Cancellation: new InstructionCancellation(OwnerId, at, "آزمون مصنوعی لغو", "unneeded")));
        }
        state.Entries.Add(new(2, 1, "TESTBANK", "MOCK", "00041", "2026-01-15", 300_000_000, "DEMO-0001",
            "DOC-D", "DOC-C", "21", "12", "pending"));
        state.PendingTelegram.Add(new(4, null, "", null));
        state.Activity.Add(new(at, "receive", -1201, 42, "synthetic"));
        if (Uxc5Enabled())
            foreach (var kind in Uxc5ActivityKinds)
                state.Activity.Add(new(at, kind, null, null, "آزمون مصنوعی"));
        state.CustomerProfiles.Add(new(AppCustomerId, "12", null, "مشتری", "آزمایشی", null, "مشتری آزمایشی اپ",
            null, null, null, "ACTIVE", "unavailable", true, at, null, at, null, 1));
        state.CustomerProfiles.Add(new(CustomerLinkProfileId, "21", "Individual", "بهرام", "نادری", null, "بهرام نادری",
            "+989120000021", null, null, "ACTIVE", "unavailable", false, at, OwnerId, at, OwnerId, 1));
        if (C11U3Enabled())
        {
            state.CustomerProfiles.Add(new(C11U3Profile31Id, "31", "Organization", null, null, "شرکت آزمایشی سوم", "شرکت آزمایشی سوم",
                "+989120000031", null, null, "ACTIVE", "unavailable", false, at, OwnerId, at, OwnerId, 1));
            state.CustomerProfiles.Add(new(C11U3Profile32Id, "32", "Organization", null, null, "شرکت آزمایشی چهارم", "شرکت آزمایشی چهارم",
                "+989120000032", null, null, "ACTIVE", "unavailable", false, at, OwnerId, at, OwnerId, 1));
            var expiry = DateTimeOffset.UtcNow.AddHours(3);
            state.Discoveries.Add(new(C11U3Discovery12Id, AppCustomerId, OwnerId, new string('1', 64), at, expiry, "observed", C11U3DiscoveryChat12, "گروه قدیمی ۱۲", at, null));
            state.Discoveries.Add(new(C11U3Discovery21Id, CustomerLinkProfileId, OwnerId, new string('2', 64), at, expiry, "observed", C11U3DiscoveryChat21, "گروه قدیمی ۲۱", at, null));
            state.Discoveries.Add(new(C11U3Discovery32Id, C11U3Profile32Id, OwnerId, new string('3', 64), at, expiry, "observed", C11U3DiscoveryChat32, "گروه قدیمی ۳۲", at, null));
        }
        state.PaymentClaims.Add(AppPayment(AppSuccessfulPaymentId, "successful", "successful", at));
        state.PaymentClaims.Add(AppPayment(AppCorrectedPaymentId, "corrected", "verified", at));
        state.ManagerReports.Add(Report("report:2026-01-15:101", day, OwnerId, "owner", "all", [], at));
        state.ManagerReports.Add(Report("report:2026-01-15:103", day, ManagerId, "manager", "scoped", ["12"], at));
        if (D01UEnabled()) SeedD01UTrade(state);
        if (D05UEnabled())
        {
            state.Obligations.Add(new(D05UObligation300, D05UTradeId, "12", "receivable", 300_000_000, 300_000_000, day, "open", 1, at));
            state.Obligations.Add(new(D05UObligation500, D05UTradeId, "12", "receivable", 500_000_000, 500_000_000, day, "open", 1, at.AddMinutes(1)));
            state.Obligations.Add(new(D05UObligation200, D05UTradeId, "12", "receivable", 200_000_000, 200_000_000, day, "open", 1, at.AddMinutes(2)));
            state.Messages.Add(D05USeedReceipt(D05UReceiptMessageA, 51, 600_000_000, "AB-1005", 1005, at));
            state.Messages.Add(D05USeedReceipt(D05UReceiptMessageB, 52, 1_200_000_000, "AB-1006", 1006, at.AddMinutes(1)));
        }
        if (D07UEnabled())
        {
            // D07U — one synthetic verified ordinary posting for customer 12 (payer 21), delivered to the
            // summary recipient group and backed by a sealed synthetic original receipt. This is the
            // post-posting state produced by the existing flow (no production path is bypassed at runtime).
            var file = D07UOriginal ?? throw new InvalidOperationException("D07U synthetic original was not staged.");
            state.Bindings.Add(new(D07UPayerChatId, "21", 1, OwnerId, at));
            state.Groups.Add(new("21", D07UPayerChatId, "گروه پرداخت‌کننده مصنوعی", [OwnerId, OperatorId],
                new Dictionary<long, StaffRole> { [OperatorId] = StaffRole.Operator }));
            state.Messages.Add(new(D07UMessageSourceId, GroupChatId, 51, OwnerId, "12", "text",
                "درخواست مصنوعی نسخهٔ طلبکار", at, "live", "received"));
            state.Messages.Add(new(D07UMessageReceiptId, GroupChatId, 52, 201, "12", "document",
                "فیش مصنوعی نسخهٔ طلبکار", at.AddMinutes(1), "live", "review", file.Name, file.Digest, D07UOrderId,
                Mime: "application/pdf", MediaState: "stored", StorageDigest: file.StorageDigest,
                MediaBytes: file.Bytes, Intent: "receipt", Binding: 1, Revision: 0, ReceivedAt: at.AddMinutes(1)));
            state.Orders.Add(new(D07UOrderId, "12", "21", "2026-01-15", 100_000_000, 0, "DEMO-D07U", D07UMessageSourceId,
                GroupChatId, D07UPayerChatId, SendStatus: "sent", ReceiverBinding: 1, PayerBinding: 1,
                ReceiveRequestId: 9001, AccountVersion: 1, AllocationAmountIrr: D07UAmountIrr, AllocationPlanId: D07UPlanId));
            var share = new AllocationShare(D07UOrderId, "21", D07UPayerChatId, 1, D07UAmountIrr, 0, 1, at, "واجد شرایط",
                [new AllocationApplication(D07UClaimId.ToString("N"), D07UAmountIrr)], 0);
            state.Allocations.Add(new(D07UPlanId, D07UPlanKey, OwnerId, 9001, 1, new DateOnly(2026, 1, 15), null,
                new AllocationVersions(1, 0, new Dictionary<string, long> { ["21"] = 1 }), [share], at));
            var identity = new PaymentIdentity(D07UBank, "PAYA", "tracking", D07UIdentifier, new DateOnly(2026, 1, 15),
                new TimeOnly(17, 15, 12), D07UAmountIrr, 9001, 1);
            state.PaymentClaims.Add(new(D07UClaimId, D07UOrderId, D07UPlanId, D07UClaimReviewVersion, 0, "v2", "successful",
                "tracking", new PaymentEvidence(D07UMessageReceiptId, "synthetic-d07u-slip", 0, 1, 1,
                    new ReceiptBox(5, 5, 100, 6), file.Digest, "synthetic-d07u-region", []), identity,
                at.AddMinutes(2), FinancialState: "verified"));
            state.Postings.Add(new(D07UClaimId, D07UClaimId.ToString("N"), D07UOrderId, D07UPlanId, D07UAmountIrr, "21", "12",
                null, State: "verified", RefA: "KM-A-0007", RefB: "KM-B-0008", ExternalVersion: 1,
                Summary: new PostingSummary($"GS-{D07UOrderId}", D07UAmountIrr.ToString(CultureInfo.InvariantCulture),
                    new DateOnly(2026, 1, 15), new TimeOnly(17, 15, 12), "credited", D07UBank, "tracking", D07UIdentifier),
                Delivery: new SummaryDelivery(GroupChatId, 1, D07UClaimReviewVersion, "pending", [])));
        }
        if (D06AUEnabled()) SeedD06AUNonCollection(state);
        return state;
    }

    // D06AU — dynamic Tehran-day anchors so the on-time branch (report before 18:00 Tehran on the
    // fixture day) and the late branch (previous Tehran day) stay reachable without a test clock.
    private static DateTimeOffset D06AUOnTimeSentAt() => DateTimeOffset.UtcNow.AddSeconds(-30);
    private static DateOnly D06AUOnTimeDay() => TehranClock.Day(D06AUOnTimeSentAt());
    private static DateTimeOffset D06AULateSentAt() => TehranClock.At(D06AUOnTimeDay().AddDays(-1), new TimeOnly(10, 0));
    private static DateOnly D06AULateDay() => TehranClock.Day(D06AULateSentAt());

    private static void SeedD06AUNonCollection(PilotState state)
    {
        var onTime = D06AUOnTimeSentAt();
        var late = D06AULateSentAt();
        state.Bindings.Add(new(D06AUPayerChatId, "21", 1, OwnerId, late));
        state.Groups.Add(new("21", D06AUPayerChatId, "گروه پرداخت‌کننده مصنوعی", [OwnerId, OperatorId, AccountantId],
            new Dictionary<long, StaffRole> { [OperatorId] = StaffRole.Operator, [AccountantId] = StaffRole.Accountant }));
        // D06AU role coverage: the synthetic Accountant is the existing read-only reviewer of the
        // same group (D06A1 contract: Owner/Operator/Accountant read; report stays Operator-only).
        if (AccountantEnabled())
        {
            var receiver = state.Groups.Single(item => item.ChatId == GroupChatId);
            var roles = new Dictionary<long, StaffRole>(receiver.Roles ?? new());
            roles[AccountantId] = StaffRole.Accountant;
            state.Groups[state.Groups.IndexOf(receiver)] = receiver with { Roles = roles };
        }
        SeedD06AUClaim(state, D06AUMessageOnTime, D06AUOnOrderId, D06AUOnPlanId, D06AUOnClaimId,
            D06AUOnTimeDay(), onTime, "D06AU-ON-0001", "DEMO-D06AU-ON", "فیش مصنوعی گزارش عدم وصول به‌موقع");
        SeedD06AUClaim(state, D06AUMessageLate, D06AULateOrderId, D06AULatePlanId, D06AULateClaimId,
            D06AULateDay(), late, "D06AU-LATE-0002", "DEMO-D06AU-LATE", "فیش مصنوعی گزارش دیرهنگام عدم وصول");
    }

    // One synthetic verified ordinary posting (order/allocation path, order scope readable by the
    // operator group) with a reviewable receipt message. No allocation reservation is seeded, so the
    // existing mock posting worker leaves a queued on-time correction in the queue (single queue
    // entry, no second financial effect) instead of inventing a Kimia pair.
    private static void SeedD06AUClaim(PilotState state, int messageId, int orderId, Guid planId, Guid claimId,
        DateOnly day, DateTimeOffset at, string identifier, string destination, string text)
    {
        var time = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, TehranClock.Zone).DateTime);
        state.Messages.Add(new(messageId, GroupChatId, 50 + messageId, OwnerId, "12", "document", text, at,
            "live", "review", OrderId: orderId, Intent: "receipt", Binding: 1, Revision: 0, ReceivedAt: at,
            Mime: "application/pdf", MediaState: "stored"));
        state.Orders.Add(new(orderId, "12", "21", day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            100_000_000, 0, destination, messageId, GroupChatId, D06AUPayerChatId, SendStatus: "sent",
            ReceiverBinding: 1, PayerBinding: 1, ReceiveRequestId: 9000 + orderId, AccountVersion: 1,
            AllocationAmountIrr: D06AUAmountIrr, AllocationPlanId: planId));
        var identity = new PaymentIdentity(D06AUBank, "PAYA", "tracking", identifier, day, time, D06AUAmountIrr,
            9000 + orderId, 1);
        state.PaymentClaims.Add(new(claimId, orderId, planId, 1, 0, "v2", "pending_credited", "tracking",
            new PaymentEvidence(messageId, "original", 0, 1, 1, new ReceiptBox(5, 5, 100, 6),
                $"synthetic-d06au-digest-{orderId}", $"synthetic-d06au-region-{orderId}", []),
            identity, at, FinancialState: "verified"));
        state.Postings.Add(new(claimId, claimId.ToString("N"), orderId, planId, D06AUAmountIrr, "21", "12",
            null, State: "verified", RefA: $"KM-A-D06AU-{orderId}", RefB: $"KM-B-D06AU-{orderId}",
            ExternalVersion: 1,
            Summary: new PostingSummary($"GS-{orderId}", D06AUAmountIrr.ToString(CultureInfo.InvariantCulture),
                day, time, "pending_credited", D06AUBank, "tracking", identifier),
            Delivery: new SummaryDelivery(GroupChatId, 1, 1, "held", [])));
    }

    // D05U — synthetic receipt reading built by the real ReceiptReader parsing path from the same
    // printed field lines the L2 fixture uses; no OCR tool, network or real document is involved.
    private sealed class D05UReceiptDocument(ReceiptRaster page) : IReceiptDocument
    {
        public Task<ReceiptRasterPage[]> Render(byte[] original, string format, CancellationToken ct) =>
            Task.FromResult(new[] { new ReceiptRasterPage(page, 1) });
    }

    private sealed class D05UReceiptVision(ReceiptObservation[] lines) : IReceiptVision
    {
        public Task<ReceiptObservations> Observe(ReceiptRaster crop, bool comparison, CancellationToken ct) =>
            Task.FromResult(new ReceiptObservations(comparison
                ? lines.Select(x => x with { Method = x.Method + "-contrast" }).ToArray() : lines, []));
    }

    private static ReceiptRaster D05UReceiptImage(int seed)
    {
        const int width = 216, height = 192;
        var rgb = new byte[width * height * 3];
        var random = new Random(seed);
        var tiles = Enumerable.Range(0, 144).Select(_ => random.Next(3) == 0 ? (byte)40 : (byte)255).ToArray();
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var outline = x == 0 || x == width - 1 || y == 0 || y == height - 1 ||
                    x == width * 3 / 4 - 1 && y == height * 3 / 4 - 1;
                rgb.AsSpan((y * width + x) * 3, 3).Fill(outline ? (byte)255 : tiles[y / 16 * 12 + x / 18]);
            }
        return new(width, height, rgb);
    }

    private static ReceiptReading D05UReceiptReading(long amountIrr, string tracking, int seed)
    {
        var lines = new List<string>
        {
            "bank: Test A", "method: PAYA", $"amount: {amountIrr} IRR", "status: pending",
            "account owner: مالک آزمایشی", "destination: IR000000000000000000000001",
            "date: 2026-01-15", "time: 17:55:12", "form type: transfer", "template: v2", "form: 001234",
            $"tracking: {tracking}", "depositor: واریزکنندهٔ مصنوعی"
        };
        var observations = lines.Select((line, index) =>
            new ReceiptObservation(line, new(5, 5 + index * 7, 100, 6), "fixture", 99)).ToArray();
        var reading = new ReceiptReader(new(), new D05UReceiptDocument(D05UReceiptImage(seed)),
                new D05UReceiptVision(observations))
            .Read(Encoding.ASCII.GetBytes($"%PDF-D05U-synthetic-{seed}"), "application/pdf",
                $"synthetic-d05u-digest-{seed}", 0, default).GetAwaiter().GetResult();
        if (reading.Outcome != "review" || reading.Pages.SelectMany(page => page.Slips).Count() != 1)
            throw new InvalidOperationException($"D05U fixture receipt reading failed: {reading.Outcome}");
        return reading;
    }

    private static Incoming D05USeedReceipt(int id, int telegramMessageId, long amountIrr, string tracking,
        int seed, DateTimeOffset at) =>
        new(id, GroupChatId, telegramMessageId, OwnerId, "12", "document", "فیش مصنوعی چندتعهدی", at,
            "live", "review", Digest: $"synthetic-d05u-digest-{seed}", Intent: "receipt",
            Mime: "application/pdf", ReceiptReadings: [D05UReceiptReading(amountIrr, tracking, seed)]);

    // C11U3 (S-14 L3-real): seed a persisted legacy conflict for customer 21 (two active bindings and
    // two group rows) in the disposable fixture's security projection. Legacy staging rejects conflicts,
    // so the conflict is written after activation exactly like a loaded legacy state; nothing is deleted.
    private static void SeedC11U3Conflict(string connection)
    {
        var at = DateTimeOffset.Parse("2026-01-15T17:55:00+03:30", CultureInfo.InvariantCulture);
        using var db = new StoreDb(connection);
        var checkpoint = db.Checkpoints.Single();
        var projection = JsonSerializer.Deserialize<SecurityProjection>(checkpoint.SecurityProjection!, Json)
            ?? throw new InvalidOperationException("Fixture security projection is missing.");
        var bindings = projection.Bindings.ToList();
        bindings.Add(new BindingVersion(C11U3ConflictChatA, "21", 1, OwnerId, at));
        bindings.Add(new BindingVersion(C11U3ConflictChatB, "21", 2, OwnerId, at.AddMinutes(1)));
        var groups = projection.Groups.ToList();
        groups.Add(new Group("21", C11U3ConflictChatA, "گروه تعارض یک", [OwnerId, 201], null));
        groups.Add(new Group("21", C11U3ConflictChatB, "گروه تعارض دو", [OwnerId, 202], new Dictionary<long, StaffRole> { [OperatorId] = StaffRole.Operator }));
        checkpoint.SecurityProjection = JsonSerializer.Serialize(projection with { Bindings = bindings, Groups = groups }, Json);
        db.SaveChanges();
    }

    // D01U seed: one valued CompanySale trade (20e9 IRR @ 100e6 IRR -> Q-21 Definition B 866.37 g)
    // approved at Tehran 2026-01-15 00:15 (2026-01-14T20:45Z) but created at Tehran 2026-01-14 23:50,
    // with an append-only create/submit/approve/valuation history. No obligation/posting is seeded,
    // so real obligation creation, Q-23 due derivation and mock posting are exercised through the UI.
    private static void SeedD01UTrade(PilotState state)
    {
        var created = DateTimeOffset.Parse("2026-01-14T23:50:00+03:30", CultureInfo.InvariantCulture);
        var submitted = DateTimeOffset.Parse("2026-01-14T23:55:00+03:30", CultureInfo.InvariantCulture);
        var approved = DateTimeOffset.Parse("2026-01-15T00:15:00+03:30", CultureInfo.InvariantCulture);
        var valued = DateTimeOffset.Parse("2026-01-15T00:20:00+03:30", CultureInfo.InvariantCulture);
        var draft = new Trade(D01USeedTradeId, "12", TradeDirection.CompanySale, TradeKind.InsideGanjineh,
            20_000_000_000, "irr", 100_000_000, null, null, D01USeedGanjinehId,
            "اعلامیهٔ کتبی مصنوعی — دادهٔ آزمایشی", "draft", 1, OperatorId, null, created, null);
        var pending = draft with { Status = "pending_approval", Version = 2 };
        var approvedTrade = pending with { Status = "approved", Version = 3, ApprovedBy = OwnerId, ApprovedAt = approved };
        var valuedTrade = approvedTrade with
        {
            Status = "valued", Version = 4, WeightGramsX100 = "86637",
            WeightState = TradeValuation.WeightState, FormulaVersion = TradeValuation.FormulaVersion
        };
        state.Trades.Add(valuedTrade);
        state.TradeChanges.Add(new(D01USeedTradeId, "create", created, OperatorId, null, draft));
        state.TradeChanges.Add(new(D01USeedTradeId, "submit", submitted, OperatorId, draft, pending));
        state.TradeChanges.Add(new(D01USeedTradeId, "approve", approved, OwnerId, pending, approvedTrade));
        state.TradeChanges.Add(new(D01USeedTradeId, "valuation", valued, OperatorId, approvedTrade, valuedTrade));
    }

    // Synthetic customer-app payment claim persisted with the given stored financial
    // state so the real panel API returns it from PostgreSQL and the UI labels it.
    private static PaymentClaim AppPayment(Guid id, string financialState, string bankStatus, DateTimeOffset at) =>
        new(id, AppOrderId, Guid.Parse("20260115-0000-0000-0000-0000000000" + (financialState == "successful" ? "a1" : "a2")),
            1, 1, "fixture", bankStatus, "tracking",
            new(1, "synthetic-app-" + financialState, 1, 1, 1, new(0, 0, 1, 1),
                "synthetic-digest-" + financialState, "synthetic-region-" + financialState, []),
            new("بانک آزمایشی", "PAYA", "tracking", "SYNTHETIC-APP-" + (financialState == "successful" ? "0001" : "0002"),
                new DateOnly(2026, 1, 15), new TimeOnly(17, 50), 1_000_000, 1, 1),
            at, FinancialState: financialState);

    private static ManagerReport Report(string key, DateOnly day, long recipient, string role, string scope,
        string[] customers, DateTimeOffset at)
    {
        var metrics = new[]
        {
            new ReportMetric("due", 1, "8000000000", ["1"]),
            new ReportMetric("settled", 0, "0", []),
            new ReportMetric("outstanding", 1, "5000000000", ["1"]),
            new ReportMetric("partial", 1, "3000000000", ["1"]),
            new ReportMetric("paid", 1, "3000000000", ["1"])
        };
        var payload = new ManagerReportPayload(day, scope, customers, metrics);
        return new(key, day, recipient, role, "sent", 700, [new ReportAttempt(at, "sent")],
            payload, payload.Text(), at);
    }
}

// V03 — env-gated PostgreSQL batch operations for the L3-real round runner.
//
// The round runner cannot create/drop PostgreSQL databases from Node (no pg client,
// no psql on PATH), so it hands a small JSON plan to this test-only helper. It is a
// no-op unless GOLDSETTLE_REAL_E2E_DB_PLAN points at a plan JSON. Every operation is
// restricted to databases under the round prefix (never goldsettle_stage_local, never
// V01 task databases, never existing disposable leftovers) and the result JSON records
// every clone/drop outcome (including failures) for the runner summary.
public sealed class RealE2ERoundDatabases
{
    private static readonly Regex OwnedRoundDatabase = new("^goldsettle_stage_v03_[a-z0-9_]+$", RegexOptions.Compiled);
    private const string ApplicationDatabase = "goldsettle_stage_local";
    private const string Prefix = "goldsettle_stage_v03_";
    private static readonly JsonSerializerOptions ResultJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    [Fact]
    public void RealE2ERoundDatabasesClonesFromTemplateAndDropsOwnedDatabasesOnly()
    {
        var planPath = Environment.GetEnvironmentVariable("GOLDSETTLE_REAL_E2E_DB_PLAN");
        if (string.IsNullOrWhiteSpace(planPath)) return;
        var resultPath = Environment.GetEnvironmentVariable("GOLDSETTLE_REAL_E2E_DB_RESULT");
        var results = new List<Dictionary<string, object?>>();
        var errors = new List<string>();
        string? roundPrefix = null;
        try
        {
            if (string.IsNullOrWhiteSpace(resultPath))
                throw new InvalidOperationException("Set GOLDSETTLE_REAL_E2E_DB_RESULT for the round database plan result.");
            if (!File.Exists(planPath))
                throw new InvalidOperationException("Round database plan file does not exist.");
            var pg = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_PG");
            if (string.IsNullOrWhiteSpace(pg))
                throw new InvalidOperationException("Set GOLDSETTLE_TEST_PG to a disposable PostgreSQL server with CREATE DATABASE access.");
            var admin = new NpgsqlConnectionStringBuilder(pg) { Pooling = false };
            if (string.Equals(admin.Database, ApplicationDatabase, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Refusing to run a round database plan against the application database.");

            using var plan = JsonDocument.Parse(File.ReadAllText(planPath));
            roundPrefix = plan.RootElement.TryGetProperty("roundPrefix", out var prefixValue)
                ? prefixValue.GetString() : null;
            ValidateRoundPrefix(roundPrefix);

            using var connection = new NpgsqlConnection(admin.ConnectionString);
            connection.Open();
            if (!plan.RootElement.TryGetProperty("operations", out var operations) || operations.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("Round database plan has no operations array.");

            foreach (var operation in operations.EnumerateArray())
            {
                var op = operation.TryGetProperty("op", out var opValue) ? opValue.GetString() : null;
                var entry = new Dictionary<string, object?> { ["op"] = op, ["ok"] = false };
                results.Add(entry);
                var started = Stopwatch.StartNew();
                string? from = null;
                string? to = null;
                string? name = null;
                try
                {
                    if (string.Equals(op, "clone", StringComparison.Ordinal))
                    {
                        from = operation.TryGetProperty("from", out var fromValue) ? fromValue.GetString() : null;
                        to = operation.TryGetProperty("to", out var toValue) ? toValue.GetString() : null;
                        entry["from"] = from;
                        entry["to"] = to;
                        CloneDatabase(connection, roundPrefix!, from, to, entry);
                        entry["ok"] = true;
                    }
                    else if (string.Equals(op, "drop", StringComparison.Ordinal))
                    {
                        name = operation.TryGetProperty("name", out var nameValue) ? nameValue.GetString() : null;
                        entry["name"] = name;
                        ValidateRoundName(roundPrefix!, name);
                        var existed = DatabaseExists(connection, name!);
                        entry["existed"] = existed;
                        if (existed)
                        {
                            using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", connection)
                            {
                                CommandTimeout = RealE2EFixture.DatabaseOperationTimeoutSeconds
                            };
                            drop.ExecuteNonQuery();
                        }
                        entry["ok"] = true;
                    }
                    else
                    {
                        throw new InvalidOperationException($"Unsupported round database operation '{op}'.");
                    }
                }
                catch (Exception exception)
                {
                    entry["error"] = exception.Message;
                    var label = name ?? $"{from}->{to}";
                    errors.Add($"{op} {label}: {exception.Message}");
                }
                finally
                {
                    entry["durationMs"] = started.ElapsedMilliseconds;
                }
            }
        }
        catch (Exception exception)
        {
            errors.Add(exception.Message);
        }
        if (!string.IsNullOrWhiteSpace(resultPath))
        {
            try
            {
                File.WriteAllText(resultPath, JsonSerializer.Serialize(new
                {
                    ok = errors.Count == 0,
                    roundPrefix,
                    operations = results,
                    errors
                }, ResultJson));
            }
            catch (Exception exception)
            {
                errors.Add("result write failed: " + exception.Message);
            }
        }
        if (errors.Count > 0)
            throw new InvalidOperationException("Round database plan failed: " + string.Join(" | ", errors));
    }

    private static void ValidateRoundPrefix(string? roundPrefix)
    {
        if (string.IsNullOrWhiteSpace(roundPrefix) ||
            roundPrefix.Length <= Prefix.Length ||
            !roundPrefix.StartsWith(Prefix, StringComparison.Ordinal) ||
            !OwnedRoundDatabase.IsMatch(roundPrefix + "x"))
            throw new InvalidOperationException("Refusing an invalid round database prefix.");
    }

    private static void ValidateRoundName(string roundPrefix, string? name)
    {
        if (string.IsNullOrEmpty(name) ||
            name.Length > 63 ||
            name.Length <= roundPrefix.Length ||
            !name.StartsWith(roundPrefix, StringComparison.Ordinal) ||
            !OwnedRoundDatabase.IsMatch(name) ||
            name.Equals(ApplicationDatabase, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Refusing database name '{name}' outside the current round.");
    }

    private static bool DatabaseExists(NpgsqlConnection connection, string name)
    {
        using var command = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = @name", connection);
        command.Parameters.AddWithValue("name", name);
        return command.ExecuteScalar() is not null;
    }

    private static int ActiveSessionCount(NpgsqlConnection connection, string name)
    {
        using var command = new NpgsqlCommand("SELECT count(*) FROM pg_stat_activity WHERE datname = @name AND pid <> pg_backend_pid()", connection);
        command.Parameters.AddWithValue("name", name);
        return Convert.ToInt32(command.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
    }

    // V06 (review finding T01): a template database can briefly have a transient client session
    // (e.g. a just-closed fixture generator or a previous clone/cleanup connection still draining).
    // Clone now polls every 250 ms for up to a bounded 30 s window before refusing, and retries the
    // check+CREATE DATABASE ... TEMPLATE up to 3 attempts within the same window only for PostgreSQL
    // SQLSTATE 55006 (object_in_use). It never terminates/resets sessions, and a session that persists
    // beyond the window still gets the unchanged refusal message below.
    internal const int TemplateSessionPollIntervalMs = 250;
    internal const int TemplateSessionWaitWindowMs = 30_000;
    internal const int TemplateCloneMaxAttempts = 3;
    private const string ObjectInUseSqlState = "55006";

    internal sealed class TemplateCloneOptions
    {
        public int PollIntervalMs { get; init; } = TemplateSessionPollIntervalMs;
        public int WaitWindowMs { get; init; } = TemplateSessionWaitWindowMs;
        public int MaxAttempts { get; init; } = TemplateCloneMaxAttempts;
        public Func<long> ElapsedMs { get; init; } = static () => (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency);
        public Action<int> SleepMs { get; init; } = static ms => Thread.Sleep(ms);
        public static TemplateCloneOptions Default { get; } = new();
    }

    internal readonly record struct TemplateCloneOutcome(long WaitedMs, int ActiveSessions, int CreateAttempts);

    internal static void CloneDatabase(NpgsqlConnection connection, string roundPrefix, string? from, string? to,
        Dictionary<string, object?> entry, TemplateCloneOptions? options = null)
    {
        ValidateRoundPrefix(roundPrefix);
        ValidateRoundName(roundPrefix, from);
        ValidateRoundName(roundPrefix, to);
        if (string.Equals(from, to, StringComparison.Ordinal))
            throw new InvalidOperationException("Clone source and target are identical.");
        if (!DatabaseExists(connection, from!))
            throw new InvalidOperationException($"Template database {from} does not exist.");
        if (DatabaseExists(connection, to!))
            throw new InvalidOperationException($"Target database {to} already exists; refusing to overwrite.");
        CloneFromTemplate(
            () => ActiveSessionCount(connection, from!),
            () =>
            {
                using var create = new NpgsqlCommand($"CREATE DATABASE \"{to}\" TEMPLATE \"{from}\"", connection)
                {
                    CommandTimeout = RealE2EFixture.DatabaseOperationTimeoutSeconds
                };
                create.ExecuteNonQuery();
            },
            options ?? TemplateCloneOptions.Default,
            from!,
            active => entry["activeTemplateSessions"] = active,
            waited => entry["activeTemplateWaitMs"] = waited);
    }

    // Waits (bounded) for transient template sessions to drain, then runs the check+CREATE loop,
    // retrying only PostgreSQL SQLSTATE 55006 up to MaxAttempts total attempts inside the same
    // bounded window. Other errors fail immediately. Injectable clock/sleep for deterministic tests.
    internal static TemplateCloneOutcome CloneFromTemplate(
        Func<int> activeSessionCount,
        Action createDatabase,
        TemplateCloneOptions options,
        string from,
        Action<int>? onActiveSessions = null,
        Action<long>? onWaitedMs = null)
    {
        if (options.PollIntervalMs <= 0 || options.WaitWindowMs <= 0 || options.MaxAttempts < 1)
            throw new ArgumentOutOfRangeException(nameof(options));
        var started = options.ElapsedMs();
        long waited = 0;
        onWaitedMs?.Invoke(waited);
        var active = activeSessionCount();
        onActiveSessions?.Invoke(active);
        active = WaitForTemplateIdle(activeSessionCount, active, started, options, ref waited, onActiveSessions, onWaitedMs);
        if (active != 0)
            throw TemplateBusy(from, active);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                createDatabase();
                return new TemplateCloneOutcome(waited, active, attempt);
            }
            catch (PostgresException exception) when (exception.SqlState == ObjectInUseSqlState && attempt < options.MaxAttempts)
            {
                var remaining = options.WaitWindowMs - (options.ElapsedMs() - started);
                if (remaining <= 0) throw;
                var backoff = (int)Math.Min((long)options.PollIntervalMs, remaining);
                if (backoff > 0)
                {
                    options.SleepMs(backoff);
                    waited = Math.Min(options.WaitWindowMs, options.ElapsedMs() - started);
                    onWaitedMs?.Invoke(waited);
                }
                active = activeSessionCount();
                onActiveSessions?.Invoke(active);
                active = WaitForTemplateIdle(activeSessionCount, active, started, options, ref waited, onActiveSessions, onWaitedMs);
                if (active != 0)
                    throw TemplateBusy(from, active);
            }
        }
    }

    private static int WaitForTemplateIdle(Func<int> activeSessionCount, int active, long started,
        TemplateCloneOptions options, ref long waited, Action<int>? onActiveSessions, Action<long>? onWaitedMs)
    {
        while (active > 0)
        {
            var remaining = options.WaitWindowMs - (options.ElapsedMs() - started);
            if (remaining <= 0) break;
            var sleep = (int)Math.Min((long)options.PollIntervalMs, remaining);
            if (sleep > 0) options.SleepMs(sleep);
            waited = Math.Min(options.WaitWindowMs, Math.Max(0, options.ElapsedMs() - started));
            onWaitedMs?.Invoke(waited);
            active = activeSessionCount();
            onActiveSessions?.Invoke(active);
        }
        return active;
    }

    private static InvalidOperationException TemplateBusy(string from, int active) =>
        new($"Template database {from} has {active} active session(s); refusing to clone.");
}

// V06 — additive E2E-V03-8 reproduction tests (review finding T01): transient template sessions are
// waited out inside a bounded window and reported via activeTemplateWaitMs; a persistent session
// still gets the unchanged refusal message with no target database; existing name/target/source
// guards are unchanged; only SQLSTATE 55006 is retried, up to 3 attempts inside the same window.
// Disposable PostgreSQL only (GOLDSETTLE_TEST_PG); every database name is under the round prefix
// goldsettle_stage_v03_ and dropped with WITH (FORCE) in finally.
public sealed class RealE2ERoundDatabaseCloneWaitTests
{
    private static NpgsqlConnectionStringBuilder AdminBuilder()
    {
        var raw = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_PG");
        if (string.IsNullOrEmpty(raw)) throw new InvalidOperationException("GOLDSETTLE_TEST_PG is required.");
        return new NpgsqlConnectionStringBuilder(raw) { Pooling = false };
    }

    private static string DatabaseConnection(string database)
    {
        var builder = AdminBuilder();
        builder.Database = database;
        builder.ApplicationName = "gs-v06-clone-wait-test";
        return builder.ConnectionString;
    }

    private static string NewRoundPrefix() => "goldsettle_stage_v03_v06_" + Guid.NewGuid().ToString("N")[..12];

    private static void ExecAdmin(string sql)
    {
        using var connection = new NpgsqlConnection(AdminBuilder().ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = RealE2EFixture.DatabaseOperationTimeoutSeconds };
        command.ExecuteNonQuery();
    }

    private static void DropIfExists(string name)
    {
        using var connection = new NpgsqlConnection(AdminBuilder().ConnectionString);
        connection.Open();
        using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)", connection)
        {
            CommandTimeout = RealE2EFixture.DatabaseOperationTimeoutSeconds
        };
        drop.ExecuteNonQuery();
    }

    private static bool DatabaseExists(string name)
    {
        using var connection = new NpgsqlConnection(AdminBuilder().ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = @name", connection);
        command.Parameters.AddWithValue("name", name);
        return command.ExecuteScalar() is not null;
    }

    private static int ActiveSessions(string name)
    {
        using var connection = new NpgsqlConnection(AdminBuilder().ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = @name AND pid <> pg_backend_pid()", connection);
        command.Parameters.AddWithValue("name", name);
        return Convert.ToInt32(command.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs, string description)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.ElapsedMilliseconds > timeoutMs)
                throw new InvalidOperationException($"Timed out waiting for {description}.");
            Thread.Sleep(50);
        }
    }

    [StageFact]
    public void V06_CloneWaitsForTransientTemplateSessionAndReportsWait()
    {
        // E2E-V03-8a: a round-owned template with a second session that closes after ~1 s is
        // waited on (activeTemplateWaitMs > 0) and cloned successfully once the session drains.
        var prefix = NewRoundPrefix();
        var template = prefix + "_tpl";
        var target = prefix + "_clone";
        try
        {
            ExecAdmin($"CREATE DATABASE \"{template}\"");
            var entry = new Dictionary<string, object?>();
            using (var session = new NpgsqlConnection(DatabaseConnection(template)))
            {
                session.Open();
                using (var ping = new NpgsqlCommand("SELECT 1", session)) ping.ExecuteScalar();
                WaitUntil(() => ActiveSessions(template) >= 1, 5_000, "the transient template session to appear in pg_stat_activity");
                var closer = Task.Run(async () =>
                {
                    await Task.Delay(1_000);
                    session.Close();
                });
                using (var admin = new NpgsqlConnection(AdminBuilder().ConnectionString))
                {
                    admin.Open();
                    RealE2ERoundDatabases.CloneDatabase(admin, prefix, template, target, entry);
                }
                closer.GetAwaiter().GetResult();
            }
            Assert.True(DatabaseExists(target), "the cloned database should exist after the transient session drained");
            var waited = Convert.ToInt64(entry["activeTemplateWaitMs"], CultureInfo.InvariantCulture);
            Assert.True(waited > 0, $"expected a positive activeTemplateWaitMs, got {waited}");
            Assert.Equal(0, Convert.ToInt32(entry["activeTemplateSessions"], CultureInfo.InvariantCulture));
        }
        finally
        {
            DropIfExists(target);
            DropIfExists(template);
        }
    }

    [StageFact]
    public void V06_HeldTemplateSessionStillRefusedWithUnchangedMessage()
    {
        // E2E-V03-8b: a session held beyond the (injected, shortened) window still fails with the
        // unchanged refusal message, creates no target database and is never terminated.
        var prefix = NewRoundPrefix();
        var template = prefix + "_tpl";
        var target = prefix + "_clone";
        var options = new RealE2ERoundDatabases.TemplateCloneOptions { PollIntervalMs = 100, WaitWindowMs = 600, MaxAttempts = 3 };
        try
        {
            ExecAdmin($"CREATE DATABASE \"{template}\"");
            var entry = new Dictionary<string, object?>();
            using (var session = new NpgsqlConnection(DatabaseConnection(template)))
            {
                session.Open();
                using (var ping = new NpgsqlCommand("SELECT 1", session)) ping.ExecuteScalar();
                WaitUntil(() => ActiveSessions(template) >= 1, 5_000, "the held template session to appear in pg_stat_activity");
                using (var admin = new NpgsqlConnection(AdminBuilder().ConnectionString))
                {
                    admin.Open();
                    var error = Assert.Throws<InvalidOperationException>(() =>
                        RealE2ERoundDatabases.CloneDatabase(admin, prefix, template, target, entry, options));
                    Assert.Equal($"Template database {template} has 1 active session(s); refusing to clone.", error.Message);
                }
                Assert.False(DatabaseExists(target), "no target database may be created while the template session persists");
                Assert.Equal(1, Convert.ToInt32(entry["activeTemplateSessions"], CultureInfo.InvariantCulture));
                var waited = Convert.ToInt64(entry["activeTemplateWaitMs"], CultureInfo.InvariantCulture);
                Assert.True(waited >= 400, $"expected the wait window to be exhausted before refusal, got activeTemplateWaitMs={waited}");
                // The held session was never terminated or reset.
                using var stillOpen = new NpgsqlCommand("SELECT 1", session);
                Assert.Equal(1, Convert.ToInt32(stillOpen.ExecuteScalar(), CultureInfo.InvariantCulture));
            }
        }
        finally
        {
            DropIfExists(target);
            DropIfExists(template);
        }
    }

    [StageFact]
    public void V06_CloneGuardsAndExistingErrorsUnchanged()
    {
        // E2E-V03-8c: existing name guards and "target exists / source missing / identical" errors
        // are unchanged; failures leave no target database behind.
        var prefix = NewRoundPrefix();
        var template = prefix + "_tpl";
        var target = prefix + "_clone";
        try
        {
            ExecAdmin($"CREATE DATABASE \"{template}\"");
            using var admin = new NpgsqlConnection(AdminBuilder().ConnectionString);
            admin.Open();
            var entry = new Dictionary<string, object?>();

            var badPrefix = Assert.Throws<InvalidOperationException>(() =>
                RealE2ERoundDatabases.CloneDatabase(admin, "goldsettle_stage_local", template, target, entry));
            Assert.Equal("Refusing an invalid round database prefix.", badPrefix.Message);

            foreach (var rejected in new[]
            {
                "goldsettle_stage_local",
                "goldsettle_stage_v03_v06_other_tpl",
                "goldsettle_stage_task_v06_l1",
                "goldsettle_stage_" + new string('a', 32),
                prefix + "_Upper",
                ""
            })
            {
                var guard = Assert.Throws<InvalidOperationException>(() =>
                    RealE2ERoundDatabases.CloneDatabase(admin, prefix, rejected, target, entry));
                Assert.Equal($"Refusing database name '{rejected}' outside the current round.", guard.Message);
            }

            var identical = Assert.Throws<InvalidOperationException>(() =>
                RealE2ERoundDatabases.CloneDatabase(admin, prefix, template, template, entry));
            Assert.Equal("Clone source and target are identical.", identical.Message);

            var missing = Assert.Throws<InvalidOperationException>(() =>
                RealE2ERoundDatabases.CloneDatabase(admin, prefix, prefix + "_missing", target, entry));
            Assert.Equal($"Template database {prefix}_missing does not exist.", missing.Message);

            ExecAdmin($"CREATE DATABASE \"{target}\"");
            var exists = Assert.Throws<InvalidOperationException>(() =>
                RealE2ERoundDatabases.CloneDatabase(admin, prefix, template, target, entry));
            Assert.Equal($"Target database {target} already exists; refusing to overwrite.", exists.Message);
            Assert.True(DatabaseExists(target), "the pre-existing target database must be left untouched");

            // Dropping the template makes the source-missing guard fire again even with a target name present.
            ExecAdmin($"DROP DATABASE \"{target}\" WITH (FORCE)");
            Assert.True(DatabaseExists(template));
        }
        finally
        {
            DropIfExists(target);
            DropIfExists(template);
        }
    }

    private sealed class FakeClock
    {
        private long elapsed;
        public long Slept { get; private set; }
        public long Now() => elapsed;
        public void Sleep(int amount)
        {
            if (amount <= 0) return;
            elapsed += amount;
            Slept += amount;
        }
    }

    private static PostgresException PgError(string sqlState) =>
        new("synthetic error", "ERROR", "ERROR", sqlState);

    [Fact]
    public void V06_TemplateCloneRetriesOnlyObjectInUseWithinBoundedWindow()
    {
        // E2E-V03-8d: bounded poll window (250 ms / 30 s defaults), transient wait, only 55006 is
        // retried (max 3 attempts inside the same window), other errors fail immediately.
        var defaults = RealE2ERoundDatabases.TemplateCloneOptions.Default;
        Assert.Equal(250, defaults.PollIntervalMs);
        Assert.Equal(30_000, defaults.WaitWindowMs);
        Assert.Equal(3, defaults.MaxAttempts);

        // 55006 twice, then success → 3 attempts with poll-interval backoff, waited > 0.
        {
            var clock = new FakeClock();
            var options = new RealE2ERoundDatabases.TemplateCloneOptions
            {
                ElapsedMs = clock.Now, SleepMs = clock.Sleep
            };
            var attempts = 0;
            var outcome = RealE2ERoundDatabases.CloneFromTemplate(() => 0, () =>
            {
                attempts++;
                if (attempts < 3) throw PgError("55006");
            }, options, "goldsettle_stage_v03_t_tpl");
            Assert.Equal(3, attempts);
            Assert.Equal(3, outcome.CreateAttempts);
            Assert.Equal(500, clock.Slept);
            Assert.Equal(500, outcome.WaitedMs);
            Assert.Equal(0, outcome.ActiveSessions);
        }

        // Persistent 55006 → no 4th attempt; the PostgreSQL error still fails the clone.
        {
            var clock = new FakeClock();
            var options = new RealE2ERoundDatabases.TemplateCloneOptions
            {
                ElapsedMs = clock.Now, SleepMs = clock.Sleep
            };
            var attempts = 0;
            var error = Assert.Throws<PostgresException>(() =>
                RealE2ERoundDatabases.CloneFromTemplate(() => 0, () =>
                {
                    attempts++;
                    throw PgError("55006");
                }, options, "goldsettle_stage_v03_t_tpl"));
            Assert.Equal("55006", error.SqlState);
            Assert.Equal(3, attempts);
            Assert.Equal(500, clock.Slept);
        }

        // Other SQLSTATEs (e.g. 42P04 duplicate_database, 42501 insufficient_privilege) fail immediately.
        foreach (var sqlState in new[] { "42P04", "42501", "57P03" })
        {
            var clock = new FakeClock();
            var options = new RealE2ERoundDatabases.TemplateCloneOptions
            {
                ElapsedMs = clock.Now, SleepMs = clock.Sleep
            };
            var attempts = 0;
            var error = Assert.Throws<PostgresException>(() =>
                RealE2ERoundDatabases.CloneFromTemplate(() => 0, () =>
                {
                    attempts++;
                    throw PgError(sqlState);
                }, options, "goldsettle_stage_v03_t_tpl"));
            Assert.Equal(sqlState, error.SqlState);
            Assert.Equal(1, attempts);
            Assert.Equal(0, clock.Slept);
        }

        // Transient session (present for two polls, then gone) → wait then single CREATE.
        {
            var clock = new FakeClock();
            var options = new RealE2ERoundDatabases.TemplateCloneOptions
            {
                ElapsedMs = clock.Now, SleepMs = clock.Sleep
            };
            var counts = new Queue<int>([1, 1, 0]);
            var creates = 0;
            var outcome = RealE2ERoundDatabases.CloneFromTemplate(() => counts.Dequeue(), () => creates++, options,
                "goldsettle_stage_v03_t_tpl");
            Assert.Equal(1, creates);
            Assert.Equal(1, outcome.CreateAttempts);
            Assert.Equal(500, outcome.WaitedMs);
            Assert.Equal(0, outcome.ActiveSessions);
            Assert.Equal(500, clock.Slept);
        }

        // Persistent session → refused with the unchanged message after exactly the bounded window.
        {
            var clock = new FakeClock();
            var options = new RealE2ERoundDatabases.TemplateCloneOptions
            {
                PollIntervalMs = 250, WaitWindowMs = 1_000, MaxAttempts = 3,
                ElapsedMs = clock.Now, SleepMs = clock.Sleep
            };
            var creates = 0;
            var error = Assert.Throws<InvalidOperationException>(() =>
                RealE2ERoundDatabases.CloneFromTemplate(() => 1, () => creates++, options, "goldsettle_stage_v03_t_tpl"));
            Assert.Equal("Template database goldsettle_stage_v03_t_tpl has 1 active session(s); refusing to clone.", error.Message);
            Assert.Equal(0, creates);
            Assert.Equal(1_000, clock.Slept);
        }

        // A 55006 retry that lands after the window is exhausted is not retried again.
        {
            var clock = new FakeClock();
            var options = new RealE2ERoundDatabases.TemplateCloneOptions
            {
                PollIntervalMs = 250, WaitWindowMs = 300, MaxAttempts = 3,
                ElapsedMs = clock.Now, SleepMs = clock.Sleep
            };
            var attempts = 0;
            var error = Assert.Throws<PostgresException>(() =>
                RealE2ERoundDatabases.CloneFromTemplate(() => 0, () =>
                {
                    attempts++;
                    clock.Sleep(300); // the CREATE call itself consumed the remaining window
                    throw PgError("55006");
                }, options, "goldsettle_stage_v03_t_tpl"));
            Assert.Equal("55006", error.SqlState);
            Assert.Equal(1, attempts);
        }
    }
}

// V08 — additive E2E-V08-1 contract test (review finding T03): the standalone fixture cleanup
// path (RealE2EFixtureDropsDisposableDatabase) drops the recorded disposable database under the
// single shared 240 s CREATE/DROP DATABASE timeout, and the existing non-disposable-name refusal
// is unchanged. Disposable PostgreSQL only (GOLDSETTLE_TEST_PG); never connects to or drops
// goldsettle_stage_local.
public sealed class RealE2EFixtureCleanupTimeoutTests
{
    private static NpgsqlConnectionStringBuilder AdminBuilder()
    {
        var raw = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_PG");
        if (string.IsNullOrEmpty(raw)) throw new InvalidOperationException("GOLDSETTLE_TEST_PG is required.");
        return new NpgsqlConnectionStringBuilder(raw) { Pooling = false };
    }

    private static void ExecAdmin(string sql)
    {
        using var connection = new NpgsqlConnection(AdminBuilder().ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = RealE2EFixture.DatabaseOperationTimeoutSeconds };
        command.ExecuteNonQuery();
    }

    private static bool DatabaseExists(string name)
    {
        using var connection = new NpgsqlConnection(AdminBuilder().ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = @name", connection);
        command.Parameters.AddWithValue("name", name);
        return command.ExecuteScalar() is not null;
    }

    private static void WithEnvironment(Dictionary<string, string?> values, Action body)
    {
        var previous = values.Keys.ToDictionary(key => key, key => Environment.GetEnvironmentVariable(key));
        try
        {
            foreach (var (key, value) in values) Environment.SetEnvironmentVariable(key, value);
            body();
        }
        finally
        {
            foreach (var (key, value) in previous) Environment.SetEnvironmentVariable(key, value);
        }
    }

    [StageFact]
    public void V08_FixtureCleanupDropsRecordedDisposableDatabaseAndRefusesNonDisposableNames()
    {
        // E2E-V08-1: one shared 240 s timeout constant; cleanup drops the recorded goldsettle_stage_*
        // database; a non-disposable name is still refused before any drop and stays untouched.
        Assert.Equal(240, RealE2EFixture.DatabaseOperationTimeoutSeconds);
        var database = "goldsettle_stage_" + Guid.NewGuid().ToString("N");
        var directory = Path.Combine(Path.GetTempPath(), "gs-v08-cleanup-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(directory);
        try
        {
            ExecAdmin($"CREATE DATABASE \"{database}\"");
            Assert.True(DatabaseExists(database));
            File.WriteAllText(Path.Combine(directory, "fixture.json"), JsonSerializer.Serialize(new { database }));

            WithEnvironment(new Dictionary<string, string?>
            {
                ["GOLDSETTLE_REAL_E2E_CLEANUP"] = "1",
                ["GOLDSETTLE_REAL_E2E_FIXTURE"] = directory,
                ["GOLDSETTLE_TEST_PG"] = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_PG")
            }, () => new RealE2EFixture().RealE2EFixtureDropsDisposableDatabase());
            Assert.False(DatabaseExists(database), "the recorded disposable database should be dropped by the cleanup path");

            File.WriteAllText(Path.Combine(directory, "fixture.json"), JsonSerializer.Serialize(new { database = "postgres" }));
            var error = Assert.Throws<InvalidOperationException>(() =>
                WithEnvironment(new Dictionary<string, string?>
                {
                    ["GOLDSETTLE_REAL_E2E_CLEANUP"] = "1",
                    ["GOLDSETTLE_REAL_E2E_FIXTURE"] = directory,
                    ["GOLDSETTLE_TEST_PG"] = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_PG")
                }, () => new RealE2EFixture().RealE2EFixtureDropsDisposableDatabase()));
            Assert.Equal("Refusing to drop a non-disposable database name.", error.Message);
            Assert.True(DatabaseExists("postgres"), "the refused non-disposable database must be left untouched");
        }
        finally
        {
            if (DatabaseExists(database)) ExecAdmin($"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)");
            try { Directory.Delete(directory, recursive: true); } catch { /* temp cleanup only */ }
        }
    }
}
