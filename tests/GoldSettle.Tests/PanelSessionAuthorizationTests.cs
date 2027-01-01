using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

// AUTH-02 (revision 4.14, 2027-01-01) — real HTTP API + disposable PostgreSQL E2E for per-request
// panel session authorization: selected role scope, immediate revocation on role change /
// deactivation / credential-version rotation / account-version change, restart invalidation and
// preserved legacy access-key authentication until AUTH-08. Synthetic fixtures only; G4 NOT RUN.
public sealed class PanelSessionAuthorizationTests
{
    private const string OpsPassword = "Synthetic-Ops-Passphrase-11aa";
    private const string OpsNewPassword = "Synthetic-Ops-Rotated-Passphrase-22bb";
    private const string OwnerPassword = "Synthetic-Owner-Passphrase-33cc";

    // E2E-AUTH02-3: per-request active-account/credential-version/role revalidation revokes a live
    // session immediately on role removal, deactivation, credential rotation and account version
    // change; Owner session scope and the unchanged legacy access-key path are verified.
    [StageFact]
    public async Task PanelSession_RevalidatesRoleDeactivationCredentialVersionAndOwnerScope()
    {
        using var env = new PanelAuthEnvironment();
        var ops = env.AddAccount("ops.demo", "عملیات آزمایشی", StaffRole.Operator, [StaffRole.Accountant], active: true, mustChangePassword: false, OpsPassword);
        var owner = env.AddAccount("owner.demo", "مالک آزمایشی", StaffRole.Owner, null, active: true, mustChangePassword: false, OwnerPassword);
        env.Start();
        var client = env.Client;

        // Role-level authorization for a panel session: an additional Accountant role selected on
        // the first screen is allowed on Accountant-reader routes and denied on Owner-only routes
        // (exactly one selected role; no role union and no implicit owner scope).
        var accountantLogin = await PanelAuthHttp.LoginAsync(client, "ops.demo", OpsPassword, "accountant");
        var tokenA = accountantLogin.GetProperty("sessionToken").GetString()!;
        Assert.Equal("accountant", accountantLogin.GetProperty("role").GetString());
        Assert.False(accountantLogin.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/trades", token: tokenA)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/customers", token: tokenA)).Status);

        // Immediate revocation on role change: removing the additional role from the live account
        // state rejects the existing session on its very next request and blocks re-login as that role.
        env.Pilot.MutatePanelAccountsForVerification(state =>
        {
            var index = state.PanelAccounts.FindIndex(item => item.Id == ops.Id);
            state.PanelAccounts[index] = state.PanelAccounts[index] with { AdditionalRoles = [] };
        });
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: tokenA)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/trades", token: tokenA)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson("ops.demo", OpsPassword, "accountant"))).Status);
        var primaryLogin = await PanelAuthHttp.LoginAsync(client, "ops.demo", OpsPassword, "operator");
        var tokenB = primaryLogin.GetProperty("sessionToken").GetString()!;

        // Immediate revocation on deactivation.
        env.Pilot.MutatePanelAccountsForVerification(state =>
        {
            var index = state.PanelAccounts.FindIndex(item => item.Id == ops.Id);
            state.PanelAccounts[index] = state.PanelAccounts[index] with { Active = false };
        });
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: tokenB)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/state", token: tokenB)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson("ops.demo", OpsPassword, "operator"))).Status);

        // Reactivation restores login; a credential version rotation (new salted hash, version 2)
        // revokes the live session immediately and rejects the old password.
        env.Pilot.MutatePanelAccountsForVerification(state =>
        {
            var index = state.PanelAccounts.FindIndex(item => item.Id == ops.Id);
            state.PanelAccounts[index] = state.PanelAccounts[index] with { Active = true };
        });
        var activeLogin = await PanelAuthHttp.LoginAsync(client, "ops.demo", OpsPassword, "operator");
        var tokenC = activeLogin.GetProperty("sessionToken").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: tokenC)).Status);
        var originalCredential = env.Pilot.Snapshot().PanelCredentials.Single(item => item.AccountId == ops.Id);
        env.Pilot.MutatePanelAccountsForVerification(state =>
        {
            var index = state.PanelCredentials.FindIndex(item => item.AccountId == ops.Id);
            var current = state.PanelCredentials[index];
            state.PanelCredentials[index] = PanelPasswordHasher.CreateCredential(current.Id, current.AccountId,
                OpsNewPassword, mustChangePassword: false, version: current.Version + 1, createdAt: current.CreatedAt,
                updatedAt: current.CreatedAt.AddMinutes(5));
        });
        var rotatedCredential = env.Pilot.Snapshot().PanelCredentials.Single(item => item.AccountId == ops.Id);
        Assert.Equal(2, rotatedCredential.Version);
        Assert.NotEqual(originalCredential.SaltBase64, rotatedCredential.SaltBase64);
        Assert.NotEqual(originalCredential.HashBase64, rotatedCredential.HashBase64);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: tokenC)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson("ops.demo", OpsPassword, "operator"))).Status);
        var rotatedLogin = await PanelAuthHttp.LoginAsync(client, "ops.demo", OpsNewPassword, "operator");
        var tokenD = rotatedLogin.GetProperty("sessionToken").GetString()!;

        // Account version change also revokes the live session (per-request version check).
        env.Pilot.MutatePanelAccountsForVerification(state =>
        {
            var index = state.PanelAccounts.FindIndex(item => item.Id == ops.Id);
            state.PanelAccounts[index] = state.PanelAccounts[index] with { Version = state.PanelAccounts[index].Version + 1 };
        });
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: tokenD)).Status);
        var versionLogin = await PanelAuthHttp.LoginAsync(client, "ops.demo", OpsNewPassword, "operator");
        var tokenE = versionLogin.GetProperty("sessionToken").GetString()!;
        var operatorState = await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/state", token: tokenE);
        Assert.Equal(HttpStatusCode.OK, operatorState.Status);
        Assert.Equal("operator", operatorState.Body.GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/customers", token: tokenE)).Status);

        // Owner session is Owner only: allowed on Owner-only routes; a non-Owner role is rejected.
        var ownerLogin = await PanelAuthHttp.LoginAsync(client, "owner.demo", OwnerPassword, "owner");
        var ownerToken = ownerLogin.GetProperty("sessionToken").GetString()!;
        Assert.Equal(owner.Id, ownerLogin.GetProperty("account").GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/customers", token: ownerToken)).Status);
        var ownerState = await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/state", token: ownerToken);
        Assert.Equal(HttpStatusCode.OK, ownerState.Status);
        Assert.Equal("owner", ownerState.Body.GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Post, "/api/auth/login",
            PanelAuthHttp.LoginJson("owner.demo", OwnerPassword, "operator"))).Status);

        // Existing 64-character access-key path remains unchanged and never authenticates /api/auth/*.
        var legacyState = await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/state", token: BaselineTests.OwnerToken);
        Assert.Equal(HttpStatusCode.OK, legacyState.Status);
        Assert.Equal("owner", legacyState.Body.GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.OK, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/customers", token: BaselineTests.OwnerToken)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: BaselineTests.OwnerToken)).Status);
    }

    // E2E-AUTH02-4: sessions/tokens live only in memory (never persisted in the disposable
    // PostgreSQL state/audit) and an application restart over the same database invalidates them;
    // login and the unchanged legacy access-key path work on the restarted host.
    [StageFact]
    public async Task PanelSession_RestartInvalidatesSessionsAndTokensAreNotPersisted()
    {
        using var env = new PanelAuthEnvironment();
        env.AddAccount("operator.demo", "اپراتور آزمایشی", StaffRole.Operator, null, active: true, mustChangePassword: false, OpsPassword);
        env.Start();
        var client = env.Client;

        var login = await PanelAuthHttp.LoginAsync(client, "operator.demo", OpsPassword, "operator");
        var token = login.GetProperty("sessionToken").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/auth/session", token: token)).Status);
        Assert.Equal(HttpStatusCode.OK, (await PanelAuthHttp.SendAsync(client, HttpMethod.Get, "/api/state", token: token)).Status);

        // In-memory only: neither the raw token nor its SHA-256 hash appears in persisted PostgreSQL
        // state/audit, and the persisted state snapshot does not carry the token either.
        var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        PanelAuthLoginTests.AssertNoSecretsPersisted(env.Connection, token, tokenHash, OpsPassword);
        var snapshotJson = JsonSerializer.Serialize(env.Pilot.Snapshot(), PanelAuthLoginTests.Json);
        Assert.DoesNotContain(token, snapshotJson, StringComparison.Ordinal);
        Assert.DoesNotContain(tokenHash, snapshotJson, StringComparison.OrdinalIgnoreCase);

        // Application restart over the same database clears the in-memory session registry: the old
        // token is a generic 401 on the new host and login is required again.
        env.Restart();
        var restarted = env.Client;
        var oldSession = await PanelAuthHttp.SendAsync(restarted, HttpMethod.Get, "/api/auth/session", token: token);
        Assert.Equal(HttpStatusCode.Unauthorized, oldSession.Status);
        Assert.Equal(new[] { "error" }, PanelAuthLoginTests.PropertyNames(oldSession.Body));
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(restarted, HttpMethod.Get, "/api/state", token: token)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(restarted, HttpMethod.Post, "/api/auth/logout", "{}", token: token)).Status);

        var relogin = await PanelAuthHttp.LoginAsync(restarted, "operator.demo", OpsPassword, "operator");
        var newToken = relogin.GetProperty("sessionToken").GetString()!;
        Assert.NotEqual(token, newToken);
        Assert.Equal(HttpStatusCode.OK, (await PanelAuthHttp.SendAsync(restarted, HttpMethod.Get, "/api/auth/session", token: newToken)).Status);
        Assert.Equal(HttpStatusCode.OK, (await PanelAuthHttp.SendAsync(restarted, HttpMethod.Get, "/api/state", token: newToken)).Status);
        // Existing legacy access-key authentication still works unchanged after the restart.
        var legacy = await PanelAuthHttp.SendAsync(restarted, HttpMethod.Get, "/api/state", token: BaselineTests.OwnerToken);
        Assert.Equal(HttpStatusCode.OK, legacy.Status);
        Assert.Equal("owner", legacy.Body.GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await PanelAuthHttp.SendAsync(restarted, HttpMethod.Get, "/api/auth/session", token: BaselineTests.OwnerToken)).Status);
    }
}
