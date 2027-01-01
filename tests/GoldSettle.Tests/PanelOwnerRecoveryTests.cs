using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Xunit;

// AUTH-03 (revision 4.14, OWNER-DECISIONS §AG / Q-AUTH-10) — real executable E2E for the approved
// first Owner provisioning at installation and one-time recovery codes on disposable PostgreSQL.
//
// Scope: secure initial Owner provisioning at installation only (host-local one-time CLI, no
// HTTP/network/Telegram bootstrap, no default credentials, no external daily admin), one-time
// recovery codes shown once and stored only as protected PBKDF2 hashes, Manager cannot reset
// Owner, no extra recovery policy and no legacy 64-character key fallback; AUTH-02 session/account
// scope, existing legacy access-key auth, schema 23 and the business Telegram/customer-app paths
// are preserved. Synthetic fixtures only; G4 is NOT RUN (owner E2E-only scope; no unit/focused/
// full backend suite is executed for this card).
public sealed class PanelOwnerRecoveryTests
{
    private const string OwnerUsername = "owner.install";
    private const string OwnerDisplay = "مالک آزمایشی نصب";
    private const string ManagerUsername = "manager.demo";
    private const string ManagerDisplay = "مدیر آزمایشی";
    private const string ManagerPassword = "Synthetic-Manager-Passphrase-3a4b";
    private const string ManagerRotatedPassword = "Synthetic-Manager-Rotated-Passphrase-9z8y";
    private const string RecoveredPassword = "Synthetic-Recovered-Passphrase-5c6d";
    private const string SecondRecoveredPassword = "Synthetic-Recovered-Passphrase-7e8f";

    private static string OwnerRecoverJson(string username, string recoveryCode, string newPassword) =>
        JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["username"] = username,
            ["recoveryCode"] = recoveryCode,
            ["newPassword"] = newPassword
        });

    // A validly formatted rc<NN>.<27 chars> code that is not the genuine token for that id.
    private static string WrongCode(string genuineCode)
    {
        var token = genuineCode[5..];
        var last = token[^1] == 'A' ? 'B' : 'A';
        return genuineCode[..^1] + last;
    }

    private static string ReadProjection(string connection)
    {
        using var conn = new NpgsqlConnection(connection);
        conn.Open();
        using var command = new NpgsqlCommand("""SELECT "SecurityProjection" FROM goldsettle."Checkpoints" """, conn);
        return (string)command.ExecuteScalar()!;
    }

    private static PanelOwnerRecoveryFile ReadRecoveryStore(PanelOwnerRecoveryEnvironment env)
    {
        Assert.True(File.Exists(env.RecoveryStorePath), "owner recovery store file must exist");
        var sealedBytes = File.ReadAllBytes(env.RecoveryStorePath);
        var sealedText = Encoding.UTF8.GetString(sealedBytes);
        Assert.DoesNotContain("PBKDF2", sealedText, StringComparison.Ordinal);
        Assert.DoesNotContain("saltBase64", sealedText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hashBase64", sealedText, StringComparison.OrdinalIgnoreCase);
        var plain = new Originals(env.DataPath).Open(sealedBytes);
        var store = JsonSerializer.Deserialize<PanelOwnerRecoveryFile>(plain, PanelAuthLoginTests.Json)!;
        Assert.NotNull(store);
        return store;
    }

    private static JsonElement Projection(string connection)
    {
        using var document = JsonDocument.Parse(ReadProjection(connection));
        return document.RootElement.Clone();
    }

    private static JsonElement SingleOwnerCredential(string connection, Guid ownerAccountId)
    {
        var projection = Projection(connection);
        var matches = projection.GetProperty("panelCredentials").EnumerateArray()
            .Where(item => item.GetProperty("accountId").GetGuid() == ownerAccountId).ToArray();
        Assert.Single(matches);
        return matches[0];
    }

    // E2E-AUTH03-1: installation-time host-local CLI provisioning is one-time only, generates
    // random one-time secrets (no defaults), shows them once, stores only protected PBKDF2 hashes
    // (sealed in the app data directory) and never puts plaintext in PostgreSQL/state/audit;
    // there is no HTTP provisioning/bootstrap route and no Telegram/network dependency.
    [StageFact]
    public async Task OwnerProvisioning_InstallCliIsOneTimeHostLocalAndStoresOnlyProtectedHashes()
    {
        using var env = new PanelOwnerRecoveryEnvironment();
        env.PrepareStore();

        // Usage error: exit 2 before touching the store or printing any secret.
        var badArgs = env.RunCli(["--provision-owner", "only-one-argument"]);
        Assert.True(badArgs.ExitCode == 2, $"exit={badArgs.ExitCode} stdout={badArgs.Stdout} stderr={badArgs.Stderr}");
        Assert.DoesNotContain("temporaryPassword", badArgs.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("recoveryCode", badArgs.Stdout, StringComparison.Ordinal);
        Assert.False(File.Exists(env.RecoveryStorePath));

        // Real host-local CLI executable provisioning against the disposable PostgreSQL store
        // (Telegram offline, no network). Input username/display name are normalized server-side.
        var provision = env.RunProvisionCli(" Owner.Install ", "  " + OwnerDisplay + "  ");
        Assert.Equal(0, provision.ExitCode);
        Assert.Equal(string.Empty, provision.Stderr.Trim());
        var lines = provision.Lines();
        var ownerAccountId = Guid.Parse(lines["ownerAccountId"]);
        Assert.Equal(OwnerUsername, lines["ownerUsername"]);
        var temporaryPassword = lines["temporaryPassword"];
        Assert.Equal(32, temporaryPassword.Length);
        Assert.Matches("^[A-Za-z0-9_-]+$", temporaryPassword);
        Assert.NotEqual(OwnerUsername, temporaryPassword);
        var codes = Enumerable.Range(1, 10).Select(index => lines[$"recoveryCode.{index:D2}"]).ToArray();
        Assert.Equal(10, codes.Length);
        Assert.Equal(10, codes.Distinct(StringComparer.Ordinal).Count());
        for (var index = 0; index < codes.Length; index++)
        {
            Assert.StartsWith($"rc{index + 1:D2}.", codes[index], StringComparison.Ordinal);
            Assert.Equal(32, codes[index].Length);
            Assert.True(PanelOwnerRecoveryCodec.TryParse(codes[index], out var parsedId) && parsedId == index + 1);
        }
        Assert.DoesNotContain(temporaryPassword, codes);
        Assert.DoesNotContain(codes, code => code == temporaryPassword);

        // The recovery store contains only protected PBKDF2-HMAC-SHA256 hash material, sealed at
        // rest with the existing local originals vault key; no plaintext secret or username.
        Assert.True(File.Exists(env.RecoveryStorePath));
        var store = ReadRecoveryStore(env);
        Assert.Equal(1, store.Version);
        Assert.Equal(ownerAccountId, store.AccountId);
        Assert.Equal(10, store.Codes.Count);
        Assert.All(store.Codes, record =>
        {
            Assert.Equal("PBKDF2-HMAC-SHA256", record.Algorithm);
            Assert.Equal(PanelPasswordHasher.DefaultIterations, record.Iterations);
            Assert.NotEmpty(record.SaltBase64);
            Assert.NotEmpty(record.HashBase64);
            Assert.Null(record.UsedAt);
            Assert.NotEqual(default, record.CreatedAt);
            Assert.True(record.CreatedAt <= env.Clock.GetUtcNow());
        });
        var plainStoreText = Encoding.UTF8.GetString(new Originals(env.DataPath).Open(File.ReadAllBytes(env.RecoveryStorePath)));
        Assert.DoesNotContain(temporaryPassword, plainStoreText, StringComparison.Ordinal);
        Assert.DoesNotContain(OwnerUsername, plainStoreText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(OwnerDisplay, plainStoreText, StringComparison.Ordinal);
        foreach (var code in codes) Assert.DoesNotContain(code, plainStoreText, StringComparison.Ordinal);

        // Persisted PostgreSQL state: only one active Owner account with no additional roles and one
        // PBKDF2 credential (must change the one-time temporary password); no plaintext secrets and
        // no recovery-code hash material leak into state projection or audit.
        var projection = Projection(env.Connection);
        var accounts = projection.GetProperty("panelAccounts").EnumerateArray().ToArray();
        Assert.Single(accounts);
        Assert.Equal(ownerAccountId, accounts[0].GetProperty("id").GetGuid());
        Assert.Equal(OwnerUsername, accounts[0].GetProperty("username").GetString());
        Assert.Equal(OwnerDisplay, accounts[0].GetProperty("displayName").GetString());
        Assert.Equal((int)StaffRole.Owner, accounts[0].GetProperty("primaryRole").GetInt32());
        Assert.True(accounts[0].GetProperty("active").GetBoolean());
        Assert.True(!accounts[0].TryGetProperty("additionalRoles", out var additional) ||
            additional.ValueKind == JsonValueKind.Null || additional.GetArrayLength() == 0);
        Assert.False(accounts[0].TryGetProperty("telegramId", out _));
        var credential = SingleOwnerCredential(env.Connection, ownerAccountId);
        Assert.Equal(1, credential.GetProperty("version").GetInt64());
        Assert.True(credential.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal("PBKDF2-HMAC-SHA256", credential.GetProperty("algorithm").GetString());
        Assert.NotEmpty(credential.GetProperty("saltBase64").GetString()!);
        Assert.NotEmpty(credential.GetProperty("hashBase64").GetString()!);
        var persisted = PanelAuthLoginTests.DumpPersistedText(env.Connection);
        Assert.NotEmpty(persisted);
        foreach (var secret in new[] { temporaryPassword }.Concat(codes))
        {
            Assert.All(persisted, value => Assert.DoesNotContain(secret, value, StringComparison.Ordinal));
            Assert.All(persisted, value => Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(secret)), value, StringComparison.Ordinal));
        }
        Assert.Contains(persisted, value => value.Contains("panel_owner_provisioned", StringComparison.Ordinal) &&
            value.Contains(ownerAccountId.ToString("D"), StringComparison.Ordinal) && value.Contains(OwnerUsername, StringComparison.Ordinal));

        // One-time installation only: a second provisioning run refuses (exit 1), prints no secret,
        // and leaves the Owner account, credential and recovery codes unchanged (cannot reset Owner).
        var storeBefore = File.ReadAllBytes(env.RecoveryStorePath);
        var second = env.RunProvisionCli("second.owner", "مالک دوم");
        Assert.Equal(1, second.ExitCode);
        Assert.DoesNotContain("temporaryPassword", second.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("recoveryCode", second.Stdout, StringComparison.Ordinal);
        Assert.Contains("Owner provisioning refused", second.Stderr, StringComparison.Ordinal);
        Assert.Equal(storeBefore, File.ReadAllBytes(env.RecoveryStorePath));
        Assert.Single(Projection(env.Connection).GetProperty("panelAccounts").EnumerateArray());
        Assert.Equal(1, SingleOwnerCredential(env.Connection, ownerAccountId).GetProperty("version").GetInt64());

        // Start the real HTTP host over the provisioned PostgreSQL store: the generated one-time
        // temporary password logs the Owner in (owner role) with the forced-change gate, and no
        // HTTP provisioning/bootstrap or external-admin route exists.
        env.StartHost();
        var client = env.Client;
        var login = await PanelAuthHttp.LoginAsync(client, OwnerUsername, temporaryPassword, "owner");
        Assert.Equal("owner", login.GetProperty("role").GetString());
        Assert.True(login.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(ownerAccountId, login.GetProperty("account").GetProperty("id").GetGuid());
        Assert.Equal(OwnerDisplay, login.GetProperty("account").GetProperty("displayName").GetString());
        var token = login.GetProperty("sessionToken").GetString()!;
        var gated = await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/state", token: token);
        Assert.Equal(HttpStatusCode.Forbidden, gated.Status);
        Assert.True(gated.Body.GetProperty("passwordChangeRequired").GetBoolean());
        var noBootstrap = new[]
        {
            "/api/auth/provision-owner", "/api/auth/owner/provision", "/api/auth/owner/bootstrap",
            "/api/auth/bootstrap", "/api/auth/recovery-codes/regenerate"
        };
        foreach (var path in noBootstrap)
            Assert.Equal(HttpStatusCode.NotFound,
                (await PanelAuthHttp.SendAsync(client, HttpMethod.Post, path, "{}", token: token)).Status);

        // Preserved AUTH-02 flow: forced change of the one-time temporary password lifts the gate.
        var changed = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/password/change",
            PanelAuthHttp.LoginJson2(temporaryPassword, RecoveredPassword), token: token);
        Assert.Equal(HttpStatusCode.OK, changed.Status);
        Assert.False(changed.Body.GetProperty("mustChangePassword").GetBoolean());
        var state = await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/state", token: token);
        Assert.Equal(HttpStatusCode.OK, state.Status);
        Assert.Equal("owner", state.Body.GetProperty("role").GetString());
        Assert.DoesNotContain(temporaryPassword, state.Raw, StringComparison.Ordinal);
        foreach (var code in codes) Assert.DoesNotContain(code, state.Raw, StringComparison.Ordinal);
        Assert.DoesNotContain(token, state.Raw, StringComparison.Ordinal);
        Assert.Contains("panel_owner_provisioned", state.Raw, StringComparison.Ordinal);
        Assert.DoesNotContain("saltBase64", state.Raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hashBase64", state.Raw, StringComparison.OrdinalIgnoreCase);

        // Running the installation CLI while the panel host is running is refused by the existing
        // single-writer lease (installation only while stopped); the running panel state is intact.
        var whileRunning = env.RunProvisionCli("late.owner", "مالک دیر");
        Assert.NotEqual(0, whileRunning.ExitCode);
        Assert.DoesNotContain("temporaryPassword", whileRunning.Stdout, StringComparison.Ordinal);
        Assert.Single(Projection(env.Connection).GetProperty("panelAccounts").EnumerateArray());
        Assert.Equal(2, SingleOwnerCredential(env.Connection, ownerAccountId).GetProperty("version").GetInt64());
        Assert.Equal(HttpStatusCode.OK, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/state", token: token)).Status);
    }

    // E2E-AUTH03-2: one-time recovery codes recover the Owner account over real HTTP + disposable
    // PostgreSQL, are single-use, revoke every Owner session immediately, accept no legacy key,
    // preserve generic 401/400/no-enumeration rules and persist consumption across a host restart.
    [StageFact]
    public async Task OwnerRecovery_OneTimeCodesRecoverOwnerRevokeSessionsAndPersistAcrossRestart()
    {
        using var env = new PanelOwnerRecoveryEnvironment();
        env.PrepareStore();
        var provision = env.RunProvisionCli(OwnerUsername, OwnerDisplay);
        Assert.Equal(0, provision.ExitCode);
        var lines = provision.Lines();
        var ownerAccountId = Guid.Parse(lines["ownerAccountId"]);
        var temporaryPassword = lines["temporaryPassword"];
        var codes = Enumerable.Range(1, 10).Select(index => lines[$"recoveryCode.{index:D2}"]).ToArray();
        env.StartHost();
        var client = env.Client;

        var tempLogin = await PanelAuthHttp.LoginAsync(client, OwnerUsername, temporaryPassword, "owner");
        Assert.True(tempLogin.GetProperty("mustChangePassword").GetBoolean());
        var tempToken = tempLogin.GetProperty("sessionToken").GetString()!;

        // Malformed bodies, missing fields, duplicate keys, non-string fields, unknown fields
        // (including legacy key/accessKey/token fields) and invalid new passwords => 400.
        var badBodies = new[]
        {
            "", "not-json", "[]",
            JsonSerializer.Serialize(new Dictionary<string, string> { ["username"] = OwnerUsername, ["recoveryCode"] = codes[0] }),
            JsonSerializer.Serialize(new Dictionary<string, string> { ["username"] = OwnerUsername, ["newPassword"] = RecoveredPassword }),
            JsonSerializer.Serialize(new Dictionary<string, string> { ["username"] = OwnerUsername, ["recoveryCode"] = codes[0], ["newPassword"] = RecoveredPassword, ["role"] = "owner" }),
            JsonSerializer.Serialize(new Dictionary<string, string> { ["username"] = OwnerUsername, ["recoveryCode"] = codes[0], ["newPassword"] = RecoveredPassword, ["key"] = BaselineTests.OwnerToken }),
            JsonSerializer.Serialize(new Dictionary<string, string> { ["username"] = OwnerUsername, ["recoveryCode"] = codes[0], ["newPassword"] = RecoveredPassword, ["accessKey"] = BaselineTests.OwnerToken }),
            """{"username":"a","username":"b","recoveryCode":"x","newPassword":"y"}""",
            """{"username":"owner.install","recoveryCode":123,"newPassword":"y"}""",
            OwnerRecoverJson(OwnerUsername, codes[0], "   "),
            OwnerRecoverJson(OwnerUsername, codes[0], new string('x', 1025))
        };
        foreach (var body in badBodies)
            Assert.Equal(HttpStatusCode.BadRequest, (await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/recover-owner", body)).Status);

        // Generic 401 with one identical body for unknown username, wrong code, wrong-format code
        // and a legacy 64-character key used as a recovery code (no legacy fallback, no enumeration).
        var invalidLogin = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson(OwnerUsername, "Synthetic-Wrong-Passphrase", "owner"));
        Assert.Equal(HttpStatusCode.Unauthorized, invalidLogin.Status);
        Assert.Equal(new[] { "error" }, PanelAuthLoginTests.PropertyNames(invalidLogin.Body));
        var failures = new[]
        {
            await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/recover-owner", OwnerRecoverJson("nobody.owner", codes[0], RecoveredPassword)),
            await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/recover-owner", OwnerRecoverJson(OwnerUsername, WrongCode(codes[2]), RecoveredPassword)),
            await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/recover-owner", OwnerRecoverJson(OwnerUsername, "rc01." + new string('A', 27), RecoveredPassword)),
            await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/recover-owner", OwnerRecoverJson(OwnerUsername, BaselineTests.OwnerToken, RecoveredPassword))
        };
        foreach (var failure in failures)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, failure.Status);
            Assert.Equal(invalidLogin.Raw, failure.Raw);
            Assert.Equal("no-store", failure.CacheControl);
        }
        Assert.DoesNotContain(OwnerUsername, failures[0].Raw, StringComparison.Ordinal);
        Assert.Equal(1, SingleOwnerCredential(env.Connection, ownerAccountId).GetProperty("version").GetInt64());
        Assert.True(SingleOwnerCredential(env.Connection, ownerAccountId).GetProperty("mustChangePassword").GetBoolean());

        // Valid one-time code 03 recovers the Owner account: 200 { mustChangePassword: false } only,
        // no session token issued, existing Owner sessions revoked immediately, old password invalid.
        var recover = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/recover-owner",
            OwnerRecoverJson(OwnerUsername, codes[2], RecoveredPassword));
        Assert.Equal(HttpStatusCode.OK, recover.Status);
        Assert.Equal(new[] { "mustChangePassword" }, PanelAuthLoginTests.PropertyNames(recover.Body));
        Assert.False(recover.Body.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal("no-store", recover.CacheControl);
        Assert.DoesNotContain(codes[2], recover.Raw, StringComparison.Ordinal);
        Assert.DoesNotContain(RecoveredPassword, recover.Raw, StringComparison.Ordinal);
        Assert.DoesNotContain("sessionToken", recover.Raw, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: tempToken)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/state", token: tempToken)).Status);
        var oldPasswordLogin = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson(OwnerUsername, temporaryPassword, "owner"));
        Assert.Equal(HttpStatusCode.Unauthorized, oldPasswordLogin.Status);
        Assert.Equal(invalidLogin.Raw, oldPasswordLogin.Raw);
        var recoveredLogin = await PanelAuthHttp.LoginAsync(client, OwnerUsername, RecoveredPassword, "owner");
        Assert.Equal("owner", recoveredLogin.GetProperty("role").GetString());
        Assert.False(recoveredLogin.GetProperty("mustChangePassword").GetBoolean());
        var recoveredToken = recoveredLogin.GetProperty("sessionToken").GetString()!;
        var recoveredState = await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/state", token: recoveredToken);
        Assert.Equal(HttpStatusCode.OK, recoveredState.Status);
        Assert.Equal("owner", recoveredState.Body.GetProperty("role").GetString());
        Assert.Contains("panel_owner_recovered", recoveredState.Raw, StringComparison.Ordinal);
        Assert.DoesNotContain(RecoveredPassword, recoveredState.Raw, StringComparison.Ordinal);
        Assert.DoesNotContain(codes[2], recoveredState.Raw, StringComparison.Ordinal);
        Assert.DoesNotContain(recoveredToken, recoveredState.Raw, StringComparison.Ordinal);
        var credentialAfterFirst = SingleOwnerCredential(env.Connection, ownerAccountId);
        Assert.Equal(2, credentialAfterFirst.GetProperty("version").GetInt64());
        Assert.False(credentialAfterFirst.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal("PBKDF2-HMAC-SHA256", credentialAfterFirst.GetProperty("algorithm").GetString());

        // The consumed code is single-use: reuse fails with the same generic 401 and changes nothing.
        var reuse = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/recover-owner",
            OwnerRecoverJson(OwnerUsername, codes[2], SecondRecoveredPassword));
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.Status);
        Assert.Equal(invalidLogin.Raw, reuse.Raw);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson(OwnerUsername, SecondRecoveredPassword, "owner"))).Status);
        await PanelAuthHttp.LoginAsync(client, OwnerUsername, RecoveredPassword, "owner");
        Assert.Equal(HttpStatusCode.OK, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: recoveredToken)).Status);
        var storeAfterFirst = ReadRecoveryStore(env);
        Assert.Equal(10, storeAfterFirst.Codes.Count);
        Assert.NotNull(storeAfterFirst.Codes.Single(record => record.Id == 3).UsedAt);
        Assert.Null(storeAfterFirst.Codes.Single(record => record.Id == 7).UsedAt);

        // Another unused code (07) still works, consumes only itself and revokes the session above.
        var recovery2 = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/recover-owner",
            OwnerRecoverJson(OwnerUsername, codes[6], SecondRecoveredPassword));
        Assert.Equal(HttpStatusCode.OK, recovery2.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: recoveredToken)).Status);
        var finalLogin = await PanelAuthHttp.LoginAsync(client, OwnerUsername, SecondRecoveredPassword, "owner");
        Assert.False(finalLogin.GetProperty("mustChangePassword").GetBoolean());
        var finalToken = finalLogin.GetProperty("sessionToken").GetString()!;
        Assert.Equal(3, SingleOwnerCredential(env.Connection, ownerAccountId).GetProperty("version").GetInt64());
        var store = ReadRecoveryStore(env);
        Assert.NotNull(store.Codes.Single(record => record.Id == 3).UsedAt);
        Assert.NotNull(store.Codes.Single(record => record.Id == 7).UsedAt);
        Assert.Equal(8, store.Codes.Count(record => record.UsedAt is null));
        Assert.Equal(env.Clock.GetUtcNow(), store.Codes.Single(record => record.Id == 3).UsedAt);
        Assert.Equal(env.Clock.GetUtcNow(), store.Codes.Single(record => record.Id == 7).UsedAt);

        // No plaintext secret or recovery-code hash material leaked into persisted PostgreSQL text
        // or audit; audit rows record only account/username/role/code id/version.
        var persisted = PanelAuthLoginTests.DumpPersistedText(env.Connection);
        var secrets = new[] { temporaryPassword, RecoveredPassword, SecondRecoveredPassword, finalToken, recoveredToken }.Concat(codes).ToArray();
        foreach (var secret in secrets)
        {
            Assert.All(persisted, value => Assert.DoesNotContain(secret, value, StringComparison.Ordinal));
            Assert.All(persisted, value => Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(secret)), value, StringComparison.Ordinal));
        }
        Assert.Contains(persisted, value => value.Contains("panel_owner_recovered", StringComparison.Ordinal) &&
            value.Contains(ownerAccountId.ToString("D"), StringComparison.Ordinal) && value.Contains("code=3", StringComparison.Ordinal));
        Assert.Contains(persisted, value => value.Contains("panel_owner_recovered", StringComparison.Ordinal) &&
            value.Contains(ownerAccountId.ToString("D"), StringComparison.Ordinal) && value.Contains("code=7", StringComparison.Ordinal));

        // Restart over the same disposable PostgreSQL database and data directory: in-memory sessions
        // are invalidated, consumed codes stay consumed, unused codes still work, current password valid.
        env.Restart();
        var clientAfter = env.Client;
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(clientAfter, HttpMethod.Get, "/api/auth/session", token: finalToken)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(clientAfter, HttpMethod.Post, "/api/auth/recover-owner",
            OwnerRecoverJson(OwnerUsername, codes[6], "Synthetic-After-Restart-Passphrase-1111"))).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(clientAfter, HttpMethod.Post, "/api/auth/recover-owner",
            OwnerRecoverJson(OwnerUsername, codes[2], "Synthetic-After-Restart-Passphrase-1111"))).Status);
        var loginAfterRestart = await PanelAuthHttp.LoginAsync(clientAfter, OwnerUsername, SecondRecoveredPassword, "owner");
        Assert.False(loginAfterRestart.GetProperty("mustChangePassword").GetBoolean());
        var postRestartPassword = "Synthetic-Post-Restart-Passphrase-2222";
        var restoreRecovery = await PanelAuthHttp.SendAsync(clientAfter, HttpMethod.Post, "/api/auth/recover-owner",
            OwnerRecoverJson(OwnerUsername, codes[9], postRestartPassword));
        Assert.Equal(HttpStatusCode.OK, restoreRecovery.Status);
        var postRestartLogin = await PanelAuthHttp.LoginAsync(clientAfter, OwnerUsername, postRestartPassword, "owner");
        Assert.False(postRestartLogin.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(4, SingleOwnerCredential(env.Connection, ownerAccountId).GetProperty("version").GetInt64());
        Assert.NotNull(ReadRecoveryStore(env).Codes.Single(record => record.Id == 10).UsedAt);
        Assert.Equal(7, ReadRecoveryStore(env).Codes.Count(record => record.UsedAt is null));
    }

    // E2E-AUTH03-3: a Manager (or any non-Owner/inactive account) cannot reset or recover Owner;
    // no HTTP provisioning/bootstrap route; the preserved legacy 64-character Owner key path stays
    // unchanged and is never a fallback in the new auth path; failed recovery attempts never
    // consume a code; Owner recovery revokes only Owner sessions.
    [StageFact]
    public async Task OwnerRecovery_ManagerCannotResetOwnerAndLegacyKeyFallbackIsAbsent()
    {
        using var env = new PanelOwnerRecoveryEnvironment();
        env.PrepareStore();
        var provision = env.RunProvisionCli(OwnerUsername, OwnerDisplay);
        Assert.Equal(0, provision.ExitCode);
        var lines = provision.Lines();
        var ownerAccountId = Guid.Parse(lines["ownerAccountId"]);
        var temporaryPassword = lines["temporaryPassword"];
        var codes = Enumerable.Range(1, 10).Select(index => lines[$"recoveryCode.{index:D2}"]).ToArray();
        env.StartHost();
        var client = env.Client;

        // Synthetic Manager panel account added through the AUTH-02 verification seam (real save path).
        var managerId = Guid.NewGuid();
        var now = env.Clock.GetUtcNow();
        env.MutateAccounts(state =>
        {
            state.PanelAccounts.Add(new PanelAccount(managerId, ManagerUsername, ManagerDisplay, StaffRole.Manager, null, true, 1, now, now));
            state.PanelCredentials.Add(PanelPasswordHasher.CreateCredential(Guid.NewGuid(), managerId, ManagerPassword,
                mustChangePassword: false, version: 1, createdAt: now));
        });
        var managerLogin = await PanelAuthHttp.LoginAsync(client, ManagerUsername, ManagerPassword, "manager");
        Assert.Equal("manager", managerLogin.GetProperty("role").GetString());
        var managerToken = managerLogin.GetProperty("sessionToken").GetString()!;
        var invalidLogin = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson(OwnerUsername, "Synthetic-Wrong-Passphrase", "owner"));
        Assert.Equal(HttpStatusCode.Unauthorized, invalidLogin.Status);

        // Manager cannot reset/recover the Owner account: guessed code, Manager password, legacy
        // Owner key, Manager's own username, and a valid Owner code with the Manager's username all
        // return the same generic 401; no Manager-reset route exists.
        var attempts = new[]
        {
            (OwnerUsername, WrongCode(codes[0]), ManagerPassword),
            (OwnerUsername, ManagerPassword, ManagerPassword),
            (OwnerUsername, BaselineTests.OwnerToken, ManagerPassword),
            (ManagerUsername, codes[0], ManagerPassword),
            (ManagerUsername, WrongCode(codes[0]), ManagerPassword)
        };
        foreach (var attempt in attempts)
        {
            var response = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/recover-owner",
                OwnerRecoverJson(attempt.Item1, attempt.Item2, attempt.Item3), token: managerToken);
            Assert.Equal(HttpStatusCode.Unauthorized, response.Status);
            Assert.Equal(invalidLogin.Raw, response.Raw);
        }
        foreach (var path in new[] { "/api/auth/provision-owner", "/api/auth/owner/provision", "/api/auth/owner/bootstrap", "/api/auth/bootstrap" })
            Assert.Equal(HttpStatusCode.NotFound,
                (await PanelAuthHttp.SendAsync(client, HttpMethod.Post, path, "{}", token: managerToken)).Status);

        // Manager's own password-change route only ever changes the Manager's own credential:
        // Owner's temporary password keeps working and the Owner credential stays at version 1.
        var managerChange = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/password/change",
            PanelAuthHttp.LoginJson2(ManagerPassword, ManagerRotatedPassword), token: managerToken);
        Assert.Equal(HttpStatusCode.OK, managerChange.Status);
        Assert.Equal(HttpStatusCode.OK, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: managerToken)).Status);
        var managerTryOwnerPassword = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/password/change",
            PanelAuthHttp.LoginJson2(temporaryPassword, "Synthetic-Attack-Passphrase-0000"), token: managerToken);
        Assert.Equal(HttpStatusCode.Unauthorized, managerTryOwnerPassword.Status);
        Assert.Equal(1, SingleOwnerCredential(env.Connection, ownerAccountId).GetProperty("version").GetInt64());

        var ownerTempLogin = await PanelAuthHttp.LoginAsync(client, OwnerUsername, temporaryPassword, "owner");
        Assert.True(ownerTempLogin.GetProperty("mustChangePassword").GetBoolean());
        var gated = await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/state", token: ownerTempLogin.GetProperty("sessionToken").GetString()!);
        Assert.Equal(HttpStatusCode.Forbidden, gated.Status);
        Assert.True(gated.Body.GetProperty("passwordChangeRequired").GetBoolean());

        // Inactive Owner is never recoverable; the failed attempt does not consume the code.
        env.MutateAccounts(state =>
        {
            var index = state.PanelAccounts.FindIndex(item => item.Id == ownerAccountId);
            state.PanelAccounts[index] = state.PanelAccounts[index] with { Active = false };
        });
        var inactiveAttempt = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/recover-owner",
            OwnerRecoverJson(OwnerUsername, codes[0], RecoveredPassword));
        Assert.Equal(HttpStatusCode.Unauthorized, inactiveAttempt.Status);
        Assert.Equal(invalidLogin.Raw, inactiveAttempt.Raw);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson(OwnerUsername, temporaryPassword, "owner"))).Status);
        Assert.Null(ReadRecoveryStore(env).Codes.Single(record => record.Id == 1).UsedAt);
        env.MutateAccounts(state =>
        {
            var index = state.PanelAccounts.FindIndex(item => item.Id == ownerAccountId);
            state.PanelAccounts[index] = state.PanelAccounts[index] with { Active = true };
        });

        // Owner recovery with the still-unused code 01 succeeds; only Owner sessions are revoked
        // while the Manager session remains valid and unaffected.
        var ownerSession = await PanelAuthHttp.LoginAsync(client, OwnerUsername, temporaryPassword, "owner");
        var ownerToken = ownerSession.GetProperty("sessionToken").GetString()!;
        var recover = await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/recover-owner",
            OwnerRecoverJson(OwnerUsername, codes[0], RecoveredPassword));
        Assert.Equal(HttpStatusCode.OK, recover.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: ownerToken)).Status);
        Assert.Equal(HttpStatusCode.OK, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: managerToken)).Status);
        var ownerLogin = await PanelAuthHttp.LoginAsync(client, OwnerUsername, RecoveredPassword, "owner");
        Assert.False(ownerLogin.GetProperty("mustChangePassword").GetBoolean());
        var ownerRecoveredToken = ownerLogin.GetProperty("sessionToken").GetString()!;
        Assert.Equal(2, SingleOwnerCredential(env.Connection, ownerAccountId).GetProperty("version").GetInt64());

        // Preserved legacy 64-character access-key path remains unchanged (until AUTH-08) and is
        // never a fallback in the new auth path.
        var legacyState = await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/state", token: BaselineTests.OwnerToken);
        Assert.Equal(HttpStatusCode.OK, legacyState.Status);
        Assert.Equal("owner", legacyState.Body.GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: BaselineTests.OwnerToken)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson(OwnerUsername, BaselineTests.OwnerToken, "owner"))).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/recover-owner",
            OwnerRecoverJson(OwnerUsername, BaselineTests.OwnerToken, "Synthetic-Attack-Passphrase-1111"))).Status);
        Assert.Equal(HttpStatusCode.OK, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/state", token: ownerRecoveredToken)).Status);

        // Persisted state remains schema 23 with only the Owner credential rotated (no plaintext).
        var persisted = PanelAuthLoginTests.DumpPersistedText(env.Connection);
        foreach (var secret in new[] { temporaryPassword, ManagerPassword, ManagerRotatedPassword, RecoveredPassword, ownerToken, ownerRecoveredToken, managerToken }.Concat(codes))
            Assert.All(persisted, value => Assert.DoesNotContain(secret, value, StringComparison.Ordinal));
    }
}

internal sealed record OwnerCliResult(int ExitCode, string Stdout, string Stderr)
{
    internal Dictionary<string, string> Lines()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in Stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var index = line.IndexOf('=');
            if (index > 0) map[line[..index]] = line[(index + 1)..];
        }
        return map;
    }
}

// Real environment for AUTH-03: dedicated V01 task database (auth03 lane a) on the disposable
// PostgreSQL supplied via GOLDSETTLE_TEST_PG, sandbox data directory, host-local CLI provisioning
// before the panel host starts, and the real ASP.NET HTTP pipeline (WebApplicationFactory).
internal sealed class PanelOwnerRecoveryEnvironment : IDisposable
{
    private readonly StageTests.StageSandbox sandbox = new();
    private readonly PanelAuthTestClock clock;
    private string? previousConfig;
    private WebApplicationFactory<Program>? factory;
    private bool storePrepared;
    private bool hostStarted;

    internal PanelOwnerRecoveryEnvironment(DateTimeOffset? start = null)
    {
        // The installation CLI child uses the real system clock; start the injected host clock
        // slightly after it so recovery timestamps are ordered after provisioning timestamps.
        clock = new PanelAuthTestClock(start ?? DateTimeOffset.UtcNow.AddMinutes(1));
        previousConfig = Environment.GetEnvironmentVariable("GOLDSETTLE_CONFIG");
        Environment.SetEnvironmentVariable("GOLDSETTLE_CONFIG", null);
    }

    internal PanelAuthTestClock Clock => clock;
    internal string Connection => sandbox.Connection;
    internal string DataPath => sandbox.Root;
    internal string RecoveryStorePath => Path.Combine(DataPath, "panel-owner-recovery.sealed");
    internal HttpClient Client { get; private set; } = null!;
    internal Pilot Pilot => factory!.Services.GetRequiredService<Pilot>();

    internal void PrepareStore()
    {
        Assert.False(storePrepared, "Store already prepared.");
        storePrepared = true;
        LegacyStage.Import(sandbox.Connection, sandbox.Snapshot());
    }

    internal PilotSettings Settings(bool activate) => new()
    {
        DataPath = DataPath,
        StoreConnection = Connection,
        ActivateStagedStore = activate,
        Staff = [BaselineTests.OwnerAccount]
    };

    private void WriteConfig(bool activate)
    {
        var configPath = Path.Combine(DataPath, "host-config.json");
        File.WriteAllText(configPath, JsonSerializer.Serialize(Settings(activate), PanelAuthLoginTests.Json));
        Environment.SetEnvironmentVariable("GOLDSETTLE_CONFIG", configPath);
    }

    // Runs the real host-local installation CLI executable (Program.cs --provision-owner) as a
    // separate process while the panel host is stopped.
    internal OwnerCliResult RunProvisionCli(params string[] arguments)
    {
        Assert.True(storePrepared, "PrepareStore() first.");
        WriteConfig(activate: true);
        return RunCli(["--provision-owner", .. arguments]);
    }

    internal OwnerCliResult RunCli(IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "GoldSettle.dll"));
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start the provisioning CLI process.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try { process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("The provisioning CLI process did not exit.");
        }
        return new OwnerCliResult(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    internal void StartHost()
    {
        Assert.False(hostStarted, "Host already started.");
        hostStarted = true;
        CreateHost();
    }

    internal void Restart()
    {
        Assert.True(hostStarted, "Host not started.");
        factory?.Dispose();
        factory = null;
        Client?.Dispose();
        CreateHost();
    }

    private void CreateHost()
    {
        WriteConfig(activate: false);
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
            }));
        Client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://localhost") });
    }

    internal void MutateAccounts(Action<PilotState> mutation) => Pilot.MutatePanelAccountsForVerification(mutation);

    public void Dispose()
    {
        try { Client?.Dispose(); } catch (Exception) { }
        try { factory?.Dispose(); } catch (Exception) { }
        try { Environment.SetEnvironmentVariable("GOLDSETTLE_CONFIG", previousConfig); } catch (Exception) { }
        try { sandbox.Dispose(); } catch (Exception) { }
    }
}