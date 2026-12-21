using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

public sealed class S24BackupFactAttribute : FactAttribute
{
    public S24BackupFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_PG")) ||
            Environment.GetEnvironmentVariable("GOLDSETTLE_S24_TOOLS") != "1")
            Skip = "Set GOLDSETTLE_TEST_PG and GOLDSETTLE_S24_TOOLS=1 with PostgreSQL clients, OpenSSL and Python on PATH.";
    }
}

public sealed partial class BaselineTests
{
    [S24BackupFact]
    public async Task S24EncryptedColdBackupRestoresPendingBoundaryPartialPairAndUnknownSend()
    {
        using var sandbox = MatchSandbox();
        using var source = new StageTests.StageSandbox();
        using var destination = new StageTests.StageSandbox();
        sandbox.Activate(source.Connection);
        var settings = PostingSettings() with { SummaryRecipients = [Group12] };
        var clock = PolicyClock();
        var restored = Path.Combine(destination.Root, "fresh");
        var archive = Path.Combine(source.Root, "synthetic.cms");
        var cert = Path.Combine(source.Root, "synthetic.pem");
        var key = Path.Combine(source.Root, "synthetic.key");
        var report = Path.Combine(source.Root, "pg_service.conf");
        WriteRecoveryServices(report, source.Connection, destination.Connection);
        await RecoveryCommand(source.Root, report, "source", "openssl", "req", "-new", "-x509", "-nodes", "-newkey",
            "rsa:2048", "-keyout", key, "-out", cert, "-days", "1", "-subj", "/CN=synthetic-backup");
        var script = FindRecoveryScript();
        string[] Backup(string target) => [script, "--scratch", source.Root, "backup", sandbox.DataPath, target, cert];
        int sends = 0;
        Task<long> SendUnknown(long _, string __, CancellationToken ___)
        {
            sends++;
            throw new TimeoutException("synthetic delivery status");
        }
        var originalTotals = Array.Empty<int>();
        Guid partialId;
        string firstRef;
        string verifiedRef;
        using (var journal = new FakeKimia(sandbox.DataPath, "S24", clock))
        using (var live = new Pilot(settings, clock, journal, journal))
        {
            journal.SetCashBalance("21", PolicyDay, 2000, []);
            await PostingInstruction(live, clock, 600);
            var verifiedId = PostingId(MatchForPosting(live, await MatchReceipt(live, 971, 711, 1)));
            await live.ProcessPosting(verifiedId, default);
            await live.ProcessPosting(verifiedId, default);
            Assert.True(await live.DispatchSummary(SendUnknown, default));
            verifiedRef = journal.Lookup(verifiedId.ToString("N")).Pair!.RefA;
            partialId = PostingId(MatchForPosting(live, await MatchReceipt(live, 972, 711, 2, tracking: "AB-0008")));
            journal.InjectTimeout(FakeKimiaTimeout.AfterFirstReference);
            await live.ProcessPosting(partialId, default);
            firstRef = journal.Lookup(partialId.ToString("N")).Pair!.RefA;
            Assert.Equal("unknown", live.Snapshot().Postings.Single(p => p.PaymentId == partialId).State);

            clock.Now = AtSettlement("18:03:00");
            FinishSettlementReceipt(live, SettlementIntake(live, 973, "18:00:00", "18:01:00", 711), "18:00:00");
            Assert.Equal("pending", Assert.Single(live.Snapshot().TimingCases).Status);
            Assert.Equal("unknown", live.Snapshot().Postings.Single(p => p.PaymentId == verifiedId).Delivery?.State);
            originalTotals = [live.Snapshot().Messages.Count, live.Snapshot().Orders.Count, live.Snapshot().Postings.Count];
            var denied = await RecoveryCommand(source.Root, report, "source", "python3", Backup(archive), expectedCode: 1);
            Assert.Contains("still owns", denied);
        }
        Assert.Equal(1, sends);

        var backup = await RecoveryCommand(source.Root, report, "source", "python3", Backup(archive));
        var digest = backup.Split("sha256=")[1].Trim();
        Assert.Equal(digest, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(archive))).ToLowerInvariant());
        Assert.StartsWith("30", Convert.ToHexString(File.ReadAllBytes(archive).AsSpan(0, 1)));
        string[] Restore(string path, string hash) => [script, "--scratch", source.Root, "restore", path, archive, cert, key, hash];
        Assert.Contains("trusted", await RecoveryCommand(source.Root, report, "target", "python3",
            Restore(restored, new string('0', 64)), expectedCode: 1));
        Assert.False(Directory.Exists(restored));
        Assert.Contains("separate target", await RecoveryCommand(source.Root, report, "source", "python3",
            Restore(restored, digest), expectedCode: 1));
        Assert.False(Directory.Exists(restored));
        var recovered = await RecoveryCommand(source.Root, report, "target", "python3", Restore(restored, digest));
        output.WriteLine(recovered[recovered.IndexOf("restore_seconds=", StringComparison.Ordinal)..].Trim());
        Assert.True(File.Exists(Path.Combine(restored, Pilot.RecoveryMarker)));
        var restoreSettings = settings with { DataPath = restored, StoreConnection = destination.Connection, ActivateStagedStore = false };
        using (var journal = new FakeKimia(restored, "S24", clock, requireExistingJournal: true))
        {
            var probe = new PostingProbe(journal);
            using (var held = new Pilot(restoreSettings, clock, journal, probe))
            {
                var stage = held.ReadRecovery(OwnerAccount);
                Assert.True(stage.Held);
                Assert.Equal((1, 1, 1), (stage.PendingCases, stage.OpenPostings, stage.UncertainDeliveries));
                var state = held.Snapshot();
                Assert.Equal(originalTotals, new[] { state.Messages.Count, state.Orders.Count, state.Postings.Count });
                Assert.Equal(974, held.TelegramOffset);
                output.WriteLine("durable_cursor_gap=0 row_count_gap=0");
                Assert.Equal(100, state.Orders.Single().StoredPaidIrr);
                Assert.False(await held.DispatchNextInstruction(SendUnknown, default));
                Assert.False(await held.DispatchDayNotice(SendUnknown, default));
                Assert.False(await held.DispatchSummary(SendUnknown, default));
                Assert.Null(held.CaptureTelegram(9999, "synthetic", () => throw new InvalidOperationException()));
                await held.ProcessPosting(partialId, default);
                Assert.Empty(probe.Calls);
                var input = new RecoveryResume(stage.Fingerprint, Guid.NewGuid());
                Assert.Throws<RecoveryConflict>(() => held.ResumeRecovery(OwnerAccount, input with { Fingerprint = "stale" }));
                Assert.Throws<ScopeDenied>(() => held.ResumeRecovery(PolicyManager, input));
                probe.Read = _ => new(KimiaOutcome.Unknown);
                Assert.Throws<RecoveryConflict>(() => held.ResumeRecovery(OwnerAccount, input));
                Assert.True(held.RecoveryHeld);
                probe.Read = null;
                held.ResumeRecovery(OwnerAccount, input);
                Assert.False(held.RecoveryHeld);
                Assert.All(probe.Calls, call => Assert.StartsWith("lookup:", call));
                Assert.Contains($"actor={Owner};", Assert.Single(held.Snapshot().Activity, a => a.Kind == "recovery_resumed").Outcome);
            }
            using var running = new Pilot(restoreSettings, clock, journal, probe);
            Assert.False(running.RecoveryHeld);
            Assert.Null(running.CaptureTelegram(973, "synthetic replay", () => throw new InvalidOperationException()));
            await running.ProcessPostingQueue(default);
            Assert.False(await running.DispatchSummary(SendUnknown, default));
            Assert.Equal(1, sends);
            Assert.Equal(0, probe.Submissions);
            Assert.Equal(0, probe.Completions);
            Assert.Equal(firstRef, journal.Lookup(partialId.ToString("N")).Pair?.RefA);
            Assert.Equal(verifiedRef, Assert.Single(PostedPairs(journal)).RefA);
            Assert.Equal("pending", Assert.Single(running.Snapshot().TimingCases).Status);
            Assert.Equal("unknown", Assert.Single(running.Snapshot().Postings, p => p.State == "verified").Delivery?.State);
        }
    }

    [Fact]
    public async Task S24RecoveryPanelGatesWritesAndWorkerWithRedactedMetricsWithoutBrowser()
    {
        using var sandbox = MatchSandbox();
        var marker = Path.Combine(sandbox.DataPath, Pilot.RecoveryMarker);
        File.WriteAllText(marker, Guid.NewGuid().ToString("D"));
        var transport = new FakeTelegram();
        using (var host = sandbox.Host(transport, new FakeModel()))
        using (var http = Client(host))
        {
            Assert.Equal(HttpStatusCode.NoContent, (await http.GetAsync("/health/live")).StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.GetAsync("/health/ready")).StatusCode);
            using var anonymous = host.CreateClient();
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/operations/recovery/resume",
                new RecoveryResume(null, Guid.NewGuid()))).StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.PostAsJsonAsync("/api/demo", new { })).StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.GetAsync("/api/file/1")).StatusCode);
            var metrics = await http.GetStringAsync("/ops/metrics");
            Assert.Contains("goldsettle_recovery_held 1", metrics);
            Assert.Contains("goldsettle_inbox_oldest_seconds 0", metrics);
            Assert.DoesNotContain("synthetic", metrics);
            Assert.Empty(transport.Offsets);
            Assert.Empty(transport.Sent);
        }

        // Even a missing filesystem marker cannot clear a hold already persisted in audit.
        File.Delete(marker);
        using var restarted = sandbox.Host(transport, new FakeModel());
        using var client = Client(restarted);
        var status = Assert.IsType<RecoveryStatus>(await client.GetFromJsonAsync<RecoveryStatus>("/api/operations/recovery"));
        Assert.True(status.Held);
        var operation = new RecoveryResume(status.Fingerprint, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/operations/recovery/resume", operation)).StatusCode);
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            while (transport.Offsets.IsEmpty) await Task.Delay(20, deadline.Token);
        Assert.Empty(transport.Sent);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/operations/recovery/resume", operation)).StatusCode);
        Assert.Single(restarted.Services.GetRequiredService<Pilot>().Snapshot().Activity, a => a.Kind == "recovery_resumed");
    }

    [Fact]
    public void S24MediaExpiryPreservesOriginalButBlocksAccessAtBoundary()
    {
        using var sandbox = MatchSandbox();
        var clock = PolicyClock();
        using var pilot = new Pilot(PostingSettings() with { Operations = new(MediaAccessDays: 2) }, clock);
        var original = pilot.Originals.Store(1, ".pdf", [1, 2, 3]);
        var old = new Incoming(1, Group12, 1, CustomerSender, "12", "document", "", clock.Now,
            "manual", "review", original.Name, original.Digest, StorageDigest: original.StorageDigest);
        Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.IFileHttpResult>(pilot.OriginalFile(old));
        clock.Now = clock.Now.AddDays(2);
        Assert.Equal(404, Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.IStatusCodeHttpResult>(pilot.OriginalFile(old)).StatusCode);
        Assert.Equal(new byte[] { 1, 2, 3 }, pilot.Originals.Read(old));
    }

    private static void WriteRecoveryServices(string path, string source, string destination)
    {
        using var stream = File.Create(path);
        using var writer = new StreamWriter(stream);
        foreach (var (name, spec) in new[] { ("source", source), ("target", destination) })
        {
            var server = new NpgsqlConnectionStringBuilder(spec);
            writer.WriteLine($"[{name}]\nhost={server.Host}\nport={server.Port}\nuser={server.Username}\ndbname={server.Database}");
            if (!string.IsNullOrEmpty(server.Password)) writer.WriteLine($"password={server.Password}");
        }
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private static string FindRecoveryScript()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "scripts", "recovery_backup.py");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("Recovery script missing.");
    }

    private static Task<string> RecoveryCommand(string root, string services, string profile, string file, params string[] args) =>
        RecoveryCommand(root, services, profile, file, args, expectedCode: 0);

    private static async Task<string> RecoveryCommand(string root, string services, string profile, string file, string[] args, int expectedCode)
    {
        var start = new ProcessStartInfo(file) { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["PGSERVICEFILE"] = services;
        start.Environment["PGSERVICE"] = profile;
        start.Environment.Remove("PGDATABASE");
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        var result = await output + await error;
        Assert.True(process.ExitCode == expectedCode, result);
        return result;
    }
}
