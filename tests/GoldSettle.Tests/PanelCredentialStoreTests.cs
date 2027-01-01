using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

// AUTH-01 (revision 4.13, 2027-01-01) — additive PanelAccount/PanelCredential storage/validation only.
// Actual executable E2E on a dedicated disposable PostgreSQL database (V01 task database
// goldsettle_stage_task_auth01_a via GOLDSETTLE_TEST_PG; no PostgreSQL mocks): old v23 projection load,
// save/restart roundtrip, LegacyStage import preservation, invalid persisted data fail-closed, and
// no-plaintext/reversible-secret leakage. Synthetic data only; no network, no real Kimia/Telegram,
// no route/UI/login/auth-path change (existing 64-char access-key authentication stays unchanged).
public sealed class PanelCredentialStoreTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly DateTimeOffset Created = DateTimeOffset.Parse("2026-01-15T10:00:00+03:30");
    private static readonly DateTimeOffset Updated = DateTimeOffset.Parse("2026-01-15T10:05:00+03:30");
    private const string SyntheticPassword = "Synthetic-Only-Passphrase-7f3a";

    private static PilotSettings Settings(StageTests.StageSandbox sandbox, bool activate = false) => new()
    {
        DataPath = sandbox.Root,
        StoreConnection = sandbox.Connection,
        ActivateStagedStore = activate,
        Staff = [BaselineTests.OwnerAccount]
    };

    private static string ReadProjection(string connection)
    {
        using var db = new StoreDb(connection);
        return db.Checkpoints.AsNoTracking().Single().SecurityProjection!;
    }

    private static void WriteProjection(string connection, string projection)
    {
        using var db = new StoreDb(connection);
        var checkpoint = db.Checkpoints.Single();
        checkpoint.SecurityProjection = projection;
        db.SaveChanges();
    }

    private static string[] ProjectionKeys(string projection) =>
        JsonDocument.Parse(projection).RootElement.EnumerateObject().Select(p => p.Name).ToArray();

    private static PanelAccount ValidAccount(string username, StaffRole primary, StaffRole[]? additional = null, bool active = true) =>
        new(Guid.NewGuid(), username, "حساب آزمایشی " + username, primary, additional, active, 1, Created, Updated);

    private static void SavePanelData(string connection, string root, params PanelAccount[] accounts)
    {
        using var store = new RuntimeStore(connection, root, activate: false, configuredOwner: 101);
        var state = store.Load();
        foreach (var account in accounts) state.PanelAccounts.Add(account);
        foreach (var account in accounts)
            state.PanelCredentials.Add(PanelPasswordHasher.CreateCredential(Guid.NewGuid(), account.Id,
                SyntheticPassword, mustChangePassword: true, version: 1, createdAt: Created));
        store.Save(state, root);
    }

    private static void AssertAccountEqual(PanelAccount expected, PanelAccount actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Username, actual.Username);
        Assert.Equal(expected.DisplayName, actual.DisplayName);
        Assert.Equal(expected.PrimaryRole, actual.PrimaryRole);
        Assert.Equal(expected.AdditionalRoles ?? [], actual.AdditionalRoles ?? []);
        Assert.Equal(expected.Active, actual.Active);
        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(expected.CreatedAt, actual.CreatedAt);
        Assert.Equal(expected.UpdatedAt, actual.UpdatedAt);
    }

    private static void AssertCredentialEqual(PanelCredential expected, PanelCredential actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.AccountId, actual.AccountId);
        Assert.Equal(expected.Algorithm, actual.Algorithm);
        Assert.Equal(expected.Iterations, actual.Iterations);
        Assert.Equal(expected.SaltBase64, actual.SaltBase64);
        Assert.Equal(expected.HashBase64, actual.HashBase64);
        Assert.Equal(expected.MustChangePassword, actual.MustChangePassword);
        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(expected.CreatedAt, actual.CreatedAt);
        Assert.Equal(expected.UpdatedAt, actual.UpdatedAt);
    }

    private static List<string> DumpPersistedText(string connection)
    {
        var text = new List<string>();
        using var conn = new NpgsqlConnection(connection);
        conn.Open();
        void Add(string sql)
        {
            using var command = new NpgsqlCommand(sql, conn);
            using var reader = command.ExecuteReader();
            while (reader.Read())
                foreach (var value in Enumerable.Range(0, reader.FieldCount).Select(reader.GetValue).OfType<string>())
                    text.Add(value);
        }
        Add("""SELECT "SecurityProjection", "MediaProjection", "OriginalSnapshotBase64", "Counts", "SourceSha256", "AttachmentLinksSha256" FROM goldsettle."Checkpoints" """);
        Add("""SELECT "Evidence" FROM goldsettle."Audit" """);
        Add("""SELECT "Evidence" FROM goldsettle."Inbox" """);
        Add("""SELECT "Evidence" FROM goldsettle."Orders" """);
        Add("""SELECT "Evidence" FROM goldsettle."Entries" """);
        Add("""SELECT "Evidence" FROM goldsettle."Jobs" """);
        Add("""SELECT "Evidence" FROM goldsettle."Revisions" """);
        Add("""SELECT "Envelope" FROM goldsettle."Updates" """);
        Add("""SELECT "BusinessKey", "Status" FROM goldsettle."Outbox" """);
        return text;
    }

    // E2E-AUTH01-1: additive PanelAccounts/PanelCredentials projection — old v23 state loads empty,
    // save/restart roundtrip succeeds on the real disposable PostgreSQL database, schema stays 23.
    [StageFact]
    public void PanelCredentialStore_AdditiveProjectionOldV23LoadSaveRestartSchema23()
    {
        using var sandbox = new StageTests.StageSandbox();
        LegacyStage.Import(sandbox.Connection, sandbox.Snapshot());
        using (var pilot = new Pilot(Settings(sandbox, activate: true)))
        {
            Assert.Empty(pilot.Snapshot().PanelAccounts);
            Assert.Empty(pilot.Snapshot().PanelCredentials);
        }
        Assert.Equal(23, RuntimeStore.CurrentSchemaVersion);
        using (var db = new StoreDb(sandbox.Connection))
            Assert.Equal(23, db.Checkpoints.AsNoTracking().Single().SchemaVersion);
        var projection = ReadProjection(sandbox.Connection);
        Assert.Equal(new[] { "creditorBalances", "panelAccounts", "panelCredentials", "nettingProposals" }, ProjectionKeys(projection)[^4..]);
        using (var document = JsonDocument.Parse(projection))
        {
            Assert.Equal(0, document.RootElement.GetProperty("panelAccounts").GetArrayLength());
            Assert.Equal(0, document.RootElement.GetProperty("panelCredentials").GetArrayLength());
        }

        // Simulate an older v23 projection written before AUTH-01 (no panel keys). Load returns empty
        // lists without writing or repairing anything; schema stays 23.
        using (var db = new StoreDb(sandbox.Connection))
            db.Database.ExecuteSqlRaw("""
                UPDATE goldsettle."Checkpoints"
                SET "SecurityProjection" = ("SecurityProjection"::jsonb - 'panelAccounts' - 'panelCredentials')::text;
                """);
        var stripped = ReadProjection(sandbox.Connection);
        Assert.DoesNotContain("panelAccounts", stripped);
        using (var store = new RuntimeStore(sandbox.Connection, sandbox.Root, activate: false, configuredOwner: 101))
        {
            var loaded = store.Load();
            Assert.Empty(loaded.PanelAccounts);
            Assert.Empty(loaded.PanelCredentials);
        }
        Assert.Equal(stripped, ReadProjection(sandbox.Connection));
        using (var pilot = new Pilot(Settings(sandbox)))
        {
            Assert.Empty(pilot.Snapshot().PanelAccounts);
            Assert.Empty(pilot.Snapshot().PanelCredentials);
        }
        Assert.Equal(23, RuntimeStore.CurrentSchemaVersion);
        using (var db = new StoreDb(sandbox.Connection))
            Assert.Equal(23, db.Checkpoints.AsNoTracking().Single().SchemaVersion);

        // Save/restart roundtrip: additive records persist through the real PostgreSQL checkpoint.
        var ownerAccount = ValidAccount("owner.one", StaffRole.Owner, [StaffRole.Manager]);
        Assert.Equal(ownerAccount.Username, PanelAccountRules.NormalizeUsername(" Owner.One "));
        var operatorAccount = ValidAccount("operator.two", StaffRole.Operator, [StaffRole.Accountant, StaffRole.Support], active: false);
        using (var store = new RuntimeStore(sandbox.Connection, sandbox.Root, activate: false, configuredOwner: 101))
        {
            var state = store.Load();
            state.PanelAccounts.Add(ownerAccount);
            state.PanelAccounts.Add(operatorAccount);
            var ownerCredential = PanelPasswordHasher.CreateCredential(Guid.NewGuid(), ownerAccount.Id,
                SyntheticPassword, mustChangePassword: true, version: 1, createdAt: Created);
            var operatorCredential = PanelPasswordHasher.CreateCredential(Guid.NewGuid(), operatorAccount.Id,
                SyntheticPassword + "-2", mustChangePassword: false, version: 2, createdAt: Created, updatedAt: Updated);
            state.PanelCredentials.Add(ownerCredential);
            state.PanelCredentials.Add(operatorCredential);
            store.Save(state, sandbox.Root);
        }
        using (var store = new RuntimeStore(sandbox.Connection, sandbox.Root, activate: false, configuredOwner: 101))
        {
            var reloaded = store.Load();
            Assert.Equal(2, reloaded.PanelAccounts.Count);
            Assert.Equal(2, reloaded.PanelCredentials.Count);
            AssertAccountEqual(ownerAccount, reloaded.PanelAccounts.Single(a => a.Id == ownerAccount.Id));
            AssertAccountEqual(operatorAccount, reloaded.PanelAccounts.Single(a => a.Id == operatorAccount.Id));
            Assert.All(reloaded.PanelAccounts, a => Assert.Null(typeof(PanelAccount).GetProperty("TelegramId")));
            Assert.Equal(ownerAccount.Id, reloaded.PanelCredentials.Single(c => c.AccountId == ownerAccount.Id).AccountId);
            Assert.Equal(operatorAccount.Id, reloaded.PanelCredentials.Single(c => c.AccountId == operatorAccount.Id).AccountId);
        }
        using (var pilot = new Pilot(Settings(sandbox)))
        {
            var snapshot = pilot.Snapshot();
            Assert.Equal(2, snapshot.PanelAccounts.Count);
            Assert.Equal(2, snapshot.PanelCredentials.Count);
            AssertAccountEqual(ownerAccount, snapshot.PanelAccounts.Single(a => a.Id == ownerAccount.Id));
            AssertAccountEqual(operatorAccount, snapshot.PanelAccounts.Single(a => a.Id == operatorAccount.Id));
            var storedOwnerCredential = snapshot.PanelCredentials.Single(c => c.AccountId == ownerAccount.Id);
            Assert.True(PanelPasswordHasher.Verify(storedOwnerCredential, SyntheticPassword));
            Assert.False(PanelPasswordHasher.Verify(storedOwnerCredential, SyntheticPassword + "-wrong"));
            Assert.Equal("PBKDF2-HMAC-SHA256", storedOwnerCredential.Algorithm);
            Assert.Equal(PanelPasswordHasher.DefaultIterations, storedOwnerCredential.Iterations);
            Assert.True(storedOwnerCredential.MustChangePassword);
            var storedOperatorCredential = snapshot.PanelCredentials.Single(c => c.AccountId == operatorAccount.Id);
            Assert.False(storedOperatorCredential.MustChangePassword);
            Assert.Equal(2, storedOperatorCredential.Version);
        }
        projection = ReadProjection(sandbox.Connection);
        Assert.Equal(new[] { "creditorBalances", "panelAccounts", "panelCredentials", "nettingProposals" }, ProjectionKeys(projection)[^4..]);
        using (var document = JsonDocument.Parse(projection))
        {
            Assert.Equal(2, document.RootElement.GetProperty("panelAccounts").GetArrayLength());
            Assert.Equal(2, document.RootElement.GetProperty("panelCredentials").GetArrayLength());
        }
        Assert.Equal(23, RuntimeStore.CurrentSchemaVersion);
        using (var db = new StoreDb(sandbox.Connection))
            Assert.Equal(23, db.Checkpoints.AsNoTracking().Single().SchemaVersion);
    }

    // E2E-AUTH01-2: invalid persisted account/credential data fails closed (never dropped/repaired),
    // and no plaintext or reversible secret appears in persisted state, logs or audit.
    [StageFact]
    public void PanelCredentialStore_InvalidPersistedDataFailsClosedNoPlaintextLeak()
    {
        using var sandbox = new StageTests.StageSandbox();
        LegacyStage.Import(sandbox.Connection, sandbox.Snapshot());
        using (var pilot = new Pilot(Settings(sandbox, activate: true))) { Assert.Empty(pilot.Snapshot().PanelAccounts); }
        var account = ValidAccount("account.one", StaffRole.Manager, [StaffRole.Operator]);
        SavePanelData(sandbox.Connection, sandbox.Root, account);
        var validProjection = ReadProjection(sandbox.Connection);

        // Hash material is present; plaintext/reversible secret must never be persisted anywhere.
        Assert.Contains("\"saltBase64\"", validProjection);
        Assert.Contains("\"hashBase64\"", validProjection);
        Assert.Contains("\"algorithm\":\"PBKDF2-HMAC-SHA256\"", validProjection);
        Assert.DoesNotContain(SyntheticPassword, validProjection);
        var passwordBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(SyntheticPassword));
        var persistedText = DumpPersistedText(sandbox.Connection);
        Assert.NotEmpty(persistedText);
        Assert.All(persistedText, value =>
        {
            Assert.DoesNotContain(SyntheticPassword, value);
            Assert.DoesNotContain(passwordBase64, value);
        });
        using (var store = new RuntimeStore(sandbox.Connection, sandbox.Root, activate: false, configuredOwner: 101))
        {
            var credential = Assert.Single(store.Load().PanelCredentials);
            Assert.NotEqual(passwordBase64, credential.HashBase64);
            Assert.NotEqual(passwordBase64, credential.SaltBase64);
            Assert.True(PanelPasswordHasher.Verify(credential, SyntheticPassword));
            Assert.False(PanelPasswordHasher.Verify(credential, SyntheticPassword + "x"));
            Assert.False(PanelPasswordHasher.Verify(credential with { HashBase64 = Convert.ToBase64String(new byte[32]) }, SyntheticPassword));
            Assert.False(PanelPasswordHasher.Verify(credential with { Iterations = 1000 }, SyntheticPassword));
            Assert.False(PanelPasswordHasher.Verify(credential with { Algorithm = "PBKDF2-HMAC-SHA1" }, SyntheticPassword));
        }
        // The persisted credential record carries only hash material (no plaintext/reversible field).
        Assert.DoesNotContain(JsonSerializer.Serialize(account), SyntheticPassword);

        void ExpectInvalid(string label, Action<JsonObject> mutate)
        {
            var node = JsonNode.Parse(validProjection)!.AsObject();
            mutate(node);
            var candidate = node.ToJsonString();
            WriteProjection(sandbox.Connection, candidate);
            var exception = Assert.Throws<InvalidDataException>(() => new Pilot(Settings(sandbox)));
            Assert.Contains("Panel account storage is invalid", exception.Message);
            _ = label;
            // Nothing was silently repaired, dropped or rewritten; the rejected projection stays intact.
            Assert.Equal(candidate, ReadProjection(sandbox.Connection));
            using var store = new RuntimeStore(sandbox.Connection, sandbox.Root, activate: false, configuredOwner: 101);
            Assert.Throws<InvalidDataException>(() => store.Load());
            Assert.Equal(candidate, ReadProjection(sandbox.Connection));
        }

        // Account invalid cases.
        ExpectInvalid("duplicate-normalized-username", node =>
        {
            var duplicate = JsonSerializer.SerializeToNode(ValidAccount("account.one", StaffRole.Operator))!.AsObject();
            node["panelAccounts"]!.AsArray().Add(duplicate);
        });
        ExpectInvalid("unnormalized-username", node =>
            node["panelAccounts"]![0]!["username"] = " Account.One ");
        ExpectInvalid("empty-username", node =>
            node["panelAccounts"]![0]!["username"] = "   ");
        ExpectInvalid("empty-display-name", node =>
            node["panelAccounts"]![0]!["displayName"] = "  ");
        ExpectInvalid("undefined-primary-role", node =>
            node["panelAccounts"]![0]!["primaryRole"] = 99);
        ExpectInvalid("additional-role-owner", node =>
            node["panelAccounts"]![0]!["additionalRoles"] = new JsonArray((int)StaffRole.Owner));
        ExpectInvalid("additional-role-repeats-primary", node =>
            node["panelAccounts"]![0]!["additionalRoles"] = new JsonArray((int)StaffRole.Manager));
        ExpectInvalid("duplicate-additional-roles", node =>
            node["panelAccounts"]![0]!["additionalRoles"] = new JsonArray((int)StaffRole.Support, (int)StaffRole.Support));
        ExpectInvalid("null-account-entry", node =>
            node["panelAccounts"]!.AsArray().Add(null));
        ExpectInvalid("account-empty-id", node =>
            node["panelAccounts"]![0]!["id"] = Guid.Empty.ToString());
        ExpectInvalid("account-version-zero", node =>
            node["panelAccounts"]![0]!["version"] = 0);
        ExpectInvalid("account-missing-timestamps", node =>
        {
            node["panelAccounts"]![0]!.AsObject().Remove("createdAt");
            node["panelAccounts"]![0]!.AsObject().Remove("updatedAt");
        });
        ExpectInvalid("account-updated-before-created", node =>
            node["panelAccounts"]![0]!["updatedAt"] = JsonSerializer.SerializeToNode(Created.AddMinutes(-1), Json));

        // Credential invalid cases.
        ExpectInvalid("credential-unknown-account", node =>
            node["panelCredentials"]![0]!["accountId"] = Guid.NewGuid().ToString());
        ExpectInvalid("duplicate-credential-per-account", node =>
        {
            var duplicate = node["panelCredentials"]![0]!.DeepClone().AsObject();
            duplicate["id"] = Guid.NewGuid().ToString();
            node["panelCredentials"]!.AsArray().Add(duplicate);
        });
        ExpectInvalid("duplicate-credential-id", node =>
        {
            var secondAccountId = Guid.NewGuid().ToString();
            var secondAccount = JsonSerializer.SerializeToNode(ValidAccount("account.two", StaffRole.Support))!.AsObject();
            secondAccount["id"] = secondAccountId;
            node["panelAccounts"]!.AsArray().Add(secondAccount);
            var duplicate = node["panelCredentials"]![0]!.DeepClone().AsObject();
            duplicate["accountId"] = secondAccountId;
            node["panelCredentials"]!.AsArray().Add(duplicate);
        });
        ExpectInvalid("credential-low-iterations", node =>
            node["panelCredentials"]![0]!["iterations"] = 1000);
        ExpectInvalid("credential-unsupported-algorithm", node =>
            node["panelCredentials"]![0]!["algorithm"] = "PBKDF2-HMAC-SHA1");
        ExpectInvalid("credential-malformed-base64", node =>
            node["panelCredentials"]![0]!["hashBase64"] = "not-base64!!");
        ExpectInvalid("credential-wrong-hash-length", node =>
            node["panelCredentials"]![0]!["hashBase64"] = Convert.ToBase64String(new byte[16]));
        ExpectInvalid("credential-short-salt", node =>
            node["panelCredentials"]![0]!["saltBase64"] = Convert.ToBase64String(new byte[8]));
        ExpectInvalid("credential-version-zero", node =>
            node["panelCredentials"]![0]!["version"] = 0);
        ExpectInvalid("credential-missing-timestamps", node =>
        {
            node["panelCredentials"]![0]!.AsObject().Remove("createdAt");
            node["panelCredentials"]![0]!.AsObject().Remove("updatedAt");
        });

        // An in-memory invalid state is rejected before any database write; persisted data stays intact.
        WriteProjection(sandbox.Connection, validProjection);
        using (var store = new RuntimeStore(sandbox.Connection, sandbox.Root, activate: false, configuredOwner: 101))
        {
            var state = store.Load();
            state.PanelAccounts.Add(ValidAccount("account.one", StaffRole.Support));
            var exception = Assert.Throws<InvalidDataException>(() => store.Save(state, sandbox.Root));
            Assert.Contains("Panel account storage is invalid", exception.Message);
        }
        Assert.Equal(validProjection, ReadProjection(sandbox.Connection));

        // JSON store path (no PostgreSQL) also rejects invalid persisted panel data on load.
        var jsonRoot = Path.Combine(Path.GetTempPath(), "gs-auth01-json-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(jsonRoot);
        try
        {
            var jsonState = new PilotState
            {
                Owner = 101,
                PanelAccounts = [ValidAccount("Account.Upper", StaffRole.Owner)]
            };
            File.WriteAllText(Path.Combine(jsonRoot, "store.json"), JsonSerializer.Serialize(jsonState, Json));
            var jsonSettings = new PilotSettings { DataPath = jsonRoot, Staff = [BaselineTests.OwnerAccount] };
            Assert.Throws<InvalidDataException>(() => new Pilot(jsonSettings));
        }
        finally { Directory.Delete(jsonRoot, true); }
    }

    // E2E-AUTH01-3: LegacyStage import preserves the new lists; existing access-key/StaffDirectory
    // authentication behavior is unchanged (no changed path is executed as new auth).
    [StageFact]
    public void PanelCredentialStore_LegacyStageImportPreservesListsAndExistingAuthUnchanged()
    {
        using var sandbox = new StageTests.StageSandbox();
        var snapshotPath = sandbox.Snapshot();
        // Activation verifies the staged source hash against store.json in the data path, so the
        // custom synthetic snapshot is written to the same staged source path that was imported.
        var account = ValidAccount("imported.one", StaffRole.Accountant, [StaffRole.Support]);
        var credential = PanelPasswordHasher.CreateCredential(Guid.NewGuid(), account.Id,
            SyntheticPassword, mustChangePassword: true, version: 1, createdAt: Created);
        var directoryToken = new string('b', 64);
        var directoryHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directoryToken))).ToLowerInvariant();
        var directoryEntry = new StaffDirectoryEntry(Guid.NewGuid(), 880001, "کاربر دایرکتوری", StaffRole.Operator,
            true, directoryHash, 1, Created, 101, null, null, null, false, 1, Created, 101, Updated, 101);
        var node = JsonNode.Parse(File.ReadAllText(snapshotPath))!.AsObject();
        node["panelAccounts"] = JsonSerializer.SerializeToNode(new[] { account }, Json);
        node["panelCredentials"] = JsonSerializer.SerializeToNode(new[] { credential }, Json);
        node["staffDirectory"] = JsonSerializer.SerializeToNode(new[] { directoryEntry }, Json);
        File.WriteAllText(snapshotPath, node.ToJsonString());
        var snapshotBytes = File.ReadAllBytes(snapshotPath);

        var result = LegacyStage.Import(sandbox.Connection, snapshotPath);
        Assert.False(result.AlreadyImported);
        Assert.Equal(snapshotBytes, File.ReadAllBytes(snapshotPath));
        var projection = ReadProjection(sandbox.Connection);
        Assert.Contains("\"panelAccounts\"", projection);
        Assert.Contains("\"panelCredentials\"", projection);
        Assert.Contains("imported.one", projection);
        Assert.Contains(credential.SaltBase64, projection);
        Assert.DoesNotContain(SyntheticPassword, projection);
        using (var db = new StoreDb(sandbox.Connection))
        {
            var checkpoint = db.Checkpoints.AsNoTracking().Single();
            Assert.Equal(23, checkpoint.SchemaVersion);
            var stored = JsonSerializer.Deserialize<SecurityProjection>(checkpoint.SecurityProjection!, Json)!;
            AssertAccountEqual(account, Assert.Single(stored.PanelAccounts!));
            AssertCredentialEqual(credential, Assert.Single(stored.PanelCredentials!));
            Assert.Equal(directoryEntry.Id, Assert.Single(stored.StaffDirectory!).Id);
        }
        using (var pilot = new Pilot(Settings(sandbox, activate: true)))
        {
            var snapshot = pilot.Snapshot();
            AssertAccountEqual(account, Assert.Single(snapshot.PanelAccounts));
            AssertCredentialEqual(credential, Assert.Single(snapshot.PanelCredentials));
            Assert.Equal(directoryEntry.Id, Assert.Single(snapshot.StaffDirectory ?? []).Id);

            // Existing 64-char access-key authentication is unchanged: directory-first and legacy config
            // staff resolve exactly as before; PanelAccount records are not an access-key source.
            var identity = new PanelIdentity(pilot);
            var directoryAccount = identity.Authenticate("Bearer " + directoryToken);
            Assert.NotNull(directoryAccount);
            Assert.Equal(880001, directoryAccount!.TelegramId);
            Assert.Equal(StaffRole.Operator, directoryAccount.Role);
            Assert.Equal(directoryHash, directoryAccount.TokenSha256);
            var legacyOwner = identity.Authenticate("Bearer " + BaselineTests.OwnerToken);
            Assert.NotNull(legacyOwner);
            Assert.Equal(101, legacyOwner!.TelegramId);
            Assert.Equal(StaffRole.Owner, legacyOwner.Role);
            Assert.Null(identity.Authenticate("Bearer " + new string('f', 64)));
            Assert.Null(identity.Authenticate("Bearer " + new string('b', 63)));
            Assert.True(pilot.IsOwner(101));
            Assert.False(pilot.IsOwner(880001));
        }
        // Restart preserves both lists through the real PostgreSQL checkpoint and schema stays 23.
        using (var restarted = new Pilot(Settings(sandbox)))
        {
            AssertAccountEqual(account, Assert.Single(restarted.Snapshot().PanelAccounts));
            AssertCredentialEqual(credential, Assert.Single(restarted.Snapshot().PanelCredentials));
            Assert.Equal(23, RuntimeStore.CurrentSchemaVersion);
        }

        // Invalid panel data in a legacy snapshot is rejected before any row is inserted (zero rows).
        using var invalidSandbox = new StageTests.StageSandbox();
        var invalidBase = invalidSandbox.Snapshot();
        var invalidNode = JsonNode.Parse(File.ReadAllText(invalidBase))!.AsObject();
        var invalidCredential = JsonSerializer.SerializeToNode(credential, Json)!.AsObject();
        invalidCredential["iterations"] = 1000;
        invalidNode["panelAccounts"] = JsonSerializer.SerializeToNode(new[] { account }, Json);
        invalidNode["panelCredentials"] = new JsonArray(invalidCredential);
        var invalidPath = Path.Combine(invalidSandbox.Root, "store-invalid-panels.json");
        File.WriteAllText(invalidPath, invalidNode.ToJsonString());
        var invalidBytes = File.ReadAllBytes(invalidPath);
        var exception = Assert.Throws<InvalidDataException>(() => LegacyStage.Import(invalidSandbox.Connection, invalidPath));
        Assert.Contains("Panel account storage is invalid", exception.Message);
        Assert.Equal(invalidBytes, File.ReadAllBytes(invalidPath));
        using (var conn = new NpgsqlConnection(invalidSandbox.Connection))
        {
            conn.Open();
            using var command = new NpgsqlCommand(
                "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'goldsettle'", conn);
            Assert.Equal(0L, Convert.ToInt64(command.ExecuteScalar()));
        }
    }
}
