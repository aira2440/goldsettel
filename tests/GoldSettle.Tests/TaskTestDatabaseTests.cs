using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using Xunit;

// V01 additive contract tests (revision 4.6, OWNER-DECISIONS §S + §U): dedicated task test database
// goldsettle_stage_task_<task>_<lane> with isolated slots (_s2…) for simultaneous sandboxes, exclusive
// ownership lease with a run-specific identifier, verified empty clean baseline without pre-creation,
// ownership/isolation verification before reset, recorded disposable-database fallback for
// infrastructure/reset failures only (never wrapping test code), and cleanup of the task DB only.
// Synthetic data and disposable PostgreSQL only; goldsettle_stage_local is never connected to.
public sealed class TaskTestDatabaseTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static NpgsqlConnectionStringBuilder AdminBuilder()
    {
        var raw = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_PG");
        if (string.IsNullOrEmpty(raw)) throw new InvalidOperationException("GOLDSETTLE_TEST_PG is required.");
        return new NpgsqlConnectionStringBuilder(raw) { Pooling = false };
    }

    private static string AdminConnection() => AdminBuilder().ConnectionString;

    private static string Target(string database)
    {
        var builder = AdminBuilder();
        builder.Database = database;
        return builder.ConnectionString;
    }

    private static void Exec(string connectionString, string sql)
    {
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = RealE2EFixture.DatabaseOperationTimeoutSeconds };
        command.ExecuteNonQuery();
    }

    private static long Scalar(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static bool DatabaseExists(string adminCs, string name) =>
        Scalar(adminCs, "SELECT count(*) FROM pg_database WHERE datname = @name", ("name", name)) == 1;

    private static long GoldSettleSchemaCount(string connectionString) =>
        Scalar(connectionString, "SELECT count(*) FROM information_schema.schemata WHERE schema_name = 'goldsettle'");

    private static long GoldSettleTableCount(string connectionString) =>
        Scalar(connectionString, "SELECT count(*) FROM information_schema.tables WHERE table_schema = 'goldsettle'");

    private static IEnumerable<string> LeaseHolders(string adminCs, string databaseName)
    {
        using var connection = new NpgsqlConnection(adminCs);
        connection.Open();
        using var command = new NpgsqlCommand("""
            SELECT coalesce(a.application_name, '')
            FROM pg_locks l JOIN pg_stat_activity a ON a.pid = l.pid
            WHERE l.locktype = 'advisory' AND l.granted
              AND l.classid::bigint = 0 AND l.objid::bigint = @key AND l.objsubid = 1
              AND l.database = (SELECT oid FROM pg_database WHERE datname = @name)
            ORDER BY l.pid
            """, connection);
        command.Parameters.AddWithValue("key", TaskTestDatabase.LeaseLockKey);
        command.Parameters.AddWithValue("name", databaseName);
        using var reader = command.ExecuteReader();
        var holders = new List<string>();
        while (reader.Read()) holders.Add(reader.GetString(0));
        return holders;
    }

    private static string WithLane(string lane, Func<string?> body)
    {
        var previous = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_DB_LANE");
        Environment.SetEnvironmentVariable("GOLDSETTLE_TEST_DB_LANE", lane);
        try { return body() ?? ""; }
        finally { Environment.SetEnvironmentVariable("GOLDSETTLE_TEST_DB_LANE", previous); }
    }

    [Fact]
    public void V01_NameGuardsRefuseApplicationDisposableAndNonTaskNames()
    {
        // E2E-V01-4 / E2E-V01-6: canonical naming, slots, lanes and refusals.
        Assert.Equal("goldsettle_stage_task_c11m_l1", TaskTestDatabase.CanonicalName("c11m", "l1"));
        Assert.Equal("goldsettle_stage_task_c11m_l1_s2", TaskTestDatabase.CanonicalName("c11m", "l1", 2));
        Assert.NotEqual(TaskTestDatabase.CanonicalName("c11m", "l1"), TaskTestDatabase.CanonicalName("c11m", "l2"));
        Assert.StartsWith("gs-v01-lease:", TaskTestDatabase.LeaseApplicationName("run-1"));
        var task35 = new string('a', 35);
        Assert.Equal(60, TaskTestDatabase.CanonicalName(task35, "l1").Length);
        Assert.Equal(63, TaskTestDatabase.CanonicalName(task35, "l1", 2).Length);
        Assert.Throws<InvalidOperationException>(() => TaskTestDatabase.CanonicalName(new string('a', 36), "l1", 2)); // 64 chars

        Assert.Throws<InvalidOperationException>(() => TaskTestDatabase.ValidateName("goldsettle_stage_local"));
        Assert.Throws<InvalidOperationException>(() => TaskTestDatabase.ValidateName("goldsettle_stage_" + new string('a', 32)));
        Assert.Throws<InvalidOperationException>(() => TaskTestDatabase.ValidateName("goldsettle_stage_something"));
        Assert.Throws<InvalidOperationException>(() => TaskTestDatabase.ValidateName("goldsettle_stage_task_Upper_l1"));
        Assert.Throws<InvalidOperationException>(() => TaskTestDatabase.ValidateName("goldsettle_stage_task_bad-name_l1"));
        Assert.Throws<InvalidOperationException>(() => TaskTestDatabase.ValidateName(""));
        Assert.Throws<InvalidOperationException>(() => TaskTestDatabase.CanonicalName("bad-task", "l1"));
        Assert.Throws<InvalidOperationException>(() => TaskTestDatabase.CanonicalName("ok", "l1;drop"));
        Assert.Throws<InvalidOperationException>(() => TaskTestDatabase.CanonicalName("ok", "l1", 0));
    }

    [StageFact]
    public void V01_SharedTaskDatabaseIsCreatedOnceResetPerTestAndSimultaneousSlotsAreIsolated()
    {
        var baseName = TaskTestDatabase.CanonicalName(TaskTestDatabase.ConfiguredTask(), TaskTestDatabase.ConfiguredLane(), 1);
        var secondSlot = 0;
        var secondName = "";
        {
            using var first = new StageTests.StageSandbox();
            Assert.False(first.UsedFallback, first.FallbackReason);
            Assert.Equal(1, first.Slot);
            Assert.Equal(baseName, first.DatabaseName);
            Assert.Equal("gs-v01-sandbox:" + TaskTestDatabase.RunId, new NpgsqlConnectionStringBuilder(first.Connection).ApplicationName);
            LegacyStage.Import(first.Connection, first.Snapshot());
            using (var db = new StoreDb(first.Connection)) Assert.Single(db.Checkpoints);

            var afterFirst = TaskTestDatabase.Snapshot();
            using (var second = new StageTests.StageSandbox())
            {
                // E2E-V01-8: a simultaneous sandbox gets its own slot (_s2) and never resets the live instance.
                Assert.False(second.UsedFallback, second.FallbackReason);
                secondSlot = second.Slot;
                secondName = second.DatabaseName;
                Assert.Equal(first.Slot + 1, second.Slot);
                Assert.Equal($"{baseName}_s{second.Slot}", second.DatabaseName);
                Assert.NotEqual(first.DatabaseName, second.DatabaseName);
                Assert.Equal(0L, GoldSettleTableCount(second.Connection));
                using (var db = new StoreDb(first.Connection)) Assert.Single(db.Checkpoints);
                // E2E-V01-2: reusing the existing base task database issues no CREATE DATABASE; the _s2
                // slot is created at most once (only when it did not exist yet); no disposable DROP/CREATE.
                var now = TaskTestDatabase.Snapshot();
                Assert.InRange(now.CreatedTaskDatabases - afterFirst.CreatedTaskDatabases, 0, 1);
                Assert.Equal(baseName, first.DatabaseName);
                Assert.Equal(afterFirst.DisposableCreates, now.DisposableCreates);
                Assert.Equal(afterFirst.DisposableDrops, now.DisposableDrops);
            }
            // The slot is released on Dispose: the next sandbox reuses the same slot/name while `first` is alive.
            var beforeReuse = TaskTestDatabase.Snapshot();
            using (var reused = new StageTests.StageSandbox())
            {
                Assert.Equal(secondSlot, reused.Slot);
                Assert.Equal(secondName, reused.DatabaseName);
                var now = TaskTestDatabase.Snapshot();
                Assert.Equal(beforeReuse.CreatedTaskDatabases, now.CreatedTaskDatabases);
                Assert.Equal(beforeReuse.Resets + 1, now.Resets);
                Assert.Equal(beforeReuse.DisposableCreates, now.DisposableCreates);
                Assert.Equal(beforeReuse.DisposableDrops, now.DisposableDrops);
            }
        }
        // First slot released: the next isolated test takes slot 1 again and starts empty (test N state absent in N+1).
        using (var again = new StageTests.StageSandbox())
        {
            Assert.False(again.UsedFallback, again.FallbackReason);
            Assert.Equal(1, again.Slot);
            Assert.Equal(baseName, again.DatabaseName);
            Assert.Equal(0L, GoldSettleTableCount(again.Connection));
        }
    }

    [StageFact]
    public void V01_CleanBaselineIsVerifiedEmptyWithoutPreCreation()
    {
        // E2E-V01-3 / E2E-V01-9: verified clean baseline; no EnsureCreated in the reset; schema lazy in code under test.
        using (var seeded = new StageTests.StageSandbox())
        {
            LegacyStage.Import(seeded.Connection, seeded.Snapshot());
            using var db = new StoreDb(seeded.Connection);
            Assert.Single(db.Checkpoints);
        }
        using var clean = new StageTests.StageSandbox();
        Assert.False(clean.UsedFallback, clean.FallbackReason);
        Assert.Equal(1, clean.Slot);
        Assert.Equal(0L, GoldSettleSchemaCount(clean.Connection));
        Assert.Equal(0L, GoldSettleTableCount(clean.Connection));

        // F02-style validation failure before EnsureCreated leaves zero tables.
        var invalid = new PilotState { Owner = 101, Bot = 700 };
        var time = DateTimeOffset.Parse("2026-01-15T17:55:05+03:30");
        invalid.Messages.Add(new(1, -1201, 41, 101, "0012", "text", "synthetic", time, "live", "review"));
        invalid.Messages.Add(new(3, -1201, 42, 101, "0012", "text", "synthetic", time, "live", "review"));
        var invalidPath = Path.Combine(clean.Root, "synthetic-gap.json");
        File.WriteAllText(invalidPath, JsonSerializer.Serialize(invalid, Json));
        var error = Assert.Throws<InvalidDataException>(() => LegacyStage.Import(clean.Connection, invalidPath));
        Assert.Equal("Non-contiguous legacy identifiers; review manually.", error.Message);
        Assert.Equal(0L, GoldSettleTableCount(clean.Connection));
        Assert.Equal(0L, GoldSettleSchemaCount(clean.Connection));

        // Schema is created lazily by the code under test.
        LegacyStage.Import(clean.Connection, clean.Snapshot());
        using var created = new StoreDb(clean.Connection);
        Assert.Single(created.Checkpoints);
        Assert.True(GoldSettleTableCount(clean.Connection) > 0);
    }

    [StageFact]
    public void V01_FallbackScopeNeverWrapsTestCodeOrConvertsFailure()
    {
        // E2E-V01-12 (approved safeguard 2): a failed assertion/test-body exception is never caught by
        // the helper, never triggers a fallback and is never converted into a pass.
        var before = TaskTestDatabase.Snapshot();
        Action failingBody = () =>
        {
            using var sandbox = new StageTests.StageSandbox();
            Assert.False(sandbox.UsedFallback, sandbox.FallbackReason);
            LegacyStage.Import(sandbox.Connection, sandbox.Snapshot());
            throw new InvalidOperationException("synthetic test-body failure");
        };
        var thrown = Assert.Throws<InvalidOperationException>(failingBody);
        Assert.Equal("synthetic test-body failure", thrown.Message);
        var afterBody = TaskTestDatabase.Snapshot();
        Assert.Equal(before.Fallbacks, afterBody.Fallbacks);
        Assert.Equal(before.DisposableCreates, afterBody.DisposableCreates);

        Action failingAssertion = () =>
        {
            using var sandbox = new StageTests.StageSandbox();
            LegacyStage.Import(sandbox.Connection, sandbox.Snapshot());
            Xunit.Assert.Fail("synthetic assertion failure");
        };
        var assertion = Assert.Throws<Xunit.Sdk.FailException>(failingAssertion);
        Assert.Contains("synthetic assertion failure", assertion.Message);
        var afterAssertion = TaskTestDatabase.Snapshot();
        Assert.Equal(before.Fallbacks, afterAssertion.Fallbacks);
        Assert.Equal(before.DisposableCreates, afterAssertion.DisposableCreates);

        // The slot is released and the next isolated test starts from the verified empty baseline.
        using var next = new StageTests.StageSandbox();
        Assert.Equal(1, next.Slot);
        Assert.Equal(0L, GoldSettleTableCount(next.Connection));
    }

    [StageFact]
    public void V01_ExclusiveLeaseRecordsRunIdentifierAndReleasesWhenReturned()
    {
        // E2E-V01-11: exclusive ownership lease (session advisory lock + run id application_name) is held
        // for the run lifetime and released only by the owner.
        var adminCs = AdminConnection();
        using var sandbox = new StageTests.StageSandbox();
        Assert.False(sandbox.UsedFallback, sandbox.FallbackReason);
        var holders = LeaseHolders(adminCs, sandbox.DatabaseName).ToList();
        Assert.Contains("gs-v01-lease:" + TaskTestDatabase.RunId, holders);
        Assert.True(TaskTestDatabase.ReleaseLease(sandbox.DatabaseName));
        Assert.Empty(LeaseHolders(adminCs, sandbox.DatabaseName));
        Assert.False(TaskTestDatabase.ReleaseLease(sandbox.DatabaseName));
        using (var reacquired = new StageTests.StageSandbox())
        {
            Assert.Equal(2, reacquired.Slot);
            Assert.Contains("gs-v01-lease:" + TaskTestDatabase.RunId, LeaseHolders(adminCs, reacquired.DatabaseName).ToList());
        }
    }

    [StageFact]
    public void V01_LeaseRefusalRefusesResetFallsBackAndLeavesDatabaseUntouched()
    {
        // E2E-V01-11: a database whose exclusive lease is held by another run/session is never reset;
        // the sandbox refuses with an explicit error and falls back to a fresh recorded disposable database.
        var adminCs = AdminConnection();
        var task = TaskTestDatabase.ConfiguredTask();
        var lane = "lease_" + Guid.NewGuid().ToString("N")[..8];
        var database = TaskTestDatabase.CanonicalName(task, lane, 1);
        try
        {
            Exec(adminCs, $"CREATE DATABASE \"{database}\"");
            Exec(Target(database), "CREATE SCHEMA goldsettle; CREATE TABLE goldsettle.marker(x int); INSERT INTO goldsettle.marker VALUES (42);");

            var holderBuilder = new NpgsqlConnectionStringBuilder(adminCs)
            {
                Database = database,
                Pooling = false,
                ApplicationName = "gs-v01-lease:other-run"
            };
            using var holder = new NpgsqlConnection(holderBuilder.ConnectionString);
            holder.Open();
            using (var lockCommand = new NpgsqlCommand($"SELECT pg_advisory_lock({TaskTestDatabase.LeaseLockKey})", holder))
                lockCommand.ExecuteNonQuery();

            var disposableName = "";
            WithLane(lane, () =>
            {
                using var sandbox = new StageTests.StageSandbox();
                Assert.True(sandbox.UsedFallback);
                Assert.StartsWith("lease-refused", sandbox.FallbackReason);
                Assert.NotEqual(database, sandbox.DatabaseName);
                Assert.Matches("^goldsettle_stage_[0-9a-f]{32}$", sandbox.DatabaseName);
                disposableName = sandbox.DatabaseName;
                // The leased database was NOT reset: its marker row is intact.
                Assert.Equal(42, Scalar(Target(database), "SELECT x FROM goldsettle.marker"));
                Assert.Contains("gs-v01-lease:other-run", LeaseHolders(adminCs, database).ToList());
                return null;
            });
            // The fallback disposable database was dropped on Dispose; the leased database still exists.
            Assert.False(DatabaseExists(adminCs, disposableName));
            Assert.True(DatabaseExists(adminCs, database));

            var log = File.ReadAllText(TaskTestDatabase.LogFilePath);
            Assert.Contains("[V01][lease-refused]", log);
            Assert.Contains("[V01][fallback-recorded]", log);
            Assert.Contains($"taskDatabase={database}", log);
            Assert.True(TaskTestDatabase.Snapshot().LeaseRefusals >= 1);
        }
        finally
        {
            TaskTestDatabase.ReleaseLease(database);
            Exec(adminCs, $"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)");
        }
    }

    [StageFact]
    public void V01_OwnershipAndIsolationRefusalsFallBackToRecordedDisposableDatabase()
    {
        // E2E-V01-10: foreign owner, extra connected session and unexpected non-goldsettle object each
        // make the reset refuse and fall back to a fresh recorded disposable database; nothing in the
        // task database is dropped or modified, and goldsettle_stage_local is never connected to.
        var adminCs = AdminConnection();
        var task = TaskTestDatabase.ConfiguredTask();
        var created = new List<string>();
        try
        {
            // (a) foreign owner
            var laneOwner = "own_" + Guid.NewGuid().ToString("N")[..8];
            var ownerDatabase = TaskTestDatabase.CanonicalName(task, laneOwner, 1);
            created.Add(ownerDatabase);
            Exec(adminCs, $"CREATE DATABASE \"{ownerDatabase}\" OWNER goldsettle_app");
            WithLane(laneOwner, () =>
            {
                using var sandbox = new StageTests.StageSandbox();
                Assert.True(sandbox.UsedFallback);
                Assert.StartsWith("ownership", sandbox.FallbackReason);
                Assert.Matches("^goldsettle_stage_[0-9a-f]{32}$", sandbox.DatabaseName);
                return null;
            });

            // (b) an extra connected session on the task database
            var laneSession = "iso_" + Guid.NewGuid().ToString("N")[..8];
            var sessionDatabase = TaskTestDatabase.CanonicalName(task, laneSession, 1);
            created.Add(sessionDatabase);
            Exec(adminCs, $"CREATE DATABASE \"{sessionDatabase}\"");
            Exec(Target(sessionDatabase), "CREATE SCHEMA goldsettle; CREATE TABLE goldsettle.marker(x int); INSERT INTO goldsettle.marker VALUES (7);");
            var intruderBuilder = new NpgsqlConnectionStringBuilder(Target(sessionDatabase)) { ApplicationName = "gs-v01-foreign-session" };
            using (var intruder = new NpgsqlConnection(intruderBuilder.ConnectionString))
            {
                intruder.Open();
                WithLane(laneSession, () =>
                {
                    using var sandbox = new StageTests.StageSandbox();
                    Assert.True(sandbox.UsedFallback);
                    Assert.StartsWith("isolation", sandbox.FallbackReason);
                    Assert.Contains("other session", sandbox.FallbackReason);
                    return null;
                });
                Assert.Equal(7, Scalar(Target(sessionDatabase), "SELECT x FROM goldsettle.marker"));
            }

            // (c) a non-goldsettle object outside schema goldsettle is never dropped
            var laneObject = "obj_" + Guid.NewGuid().ToString("N")[..8];
            var objectDatabase = TaskTestDatabase.CanonicalName(task, laneObject, 1);
            created.Add(objectDatabase);
            Exec(adminCs, $"CREATE DATABASE \"{objectDatabase}\"");
            Exec(Target(objectDatabase), "CREATE TABLE public.stray(x int); INSERT INTO public.stray VALUES (1);");
            WithLane(laneObject, () =>
            {
                using var sandbox = new StageTests.StageSandbox();
                Assert.True(sandbox.UsedFallback);
                Assert.StartsWith("isolation", sandbox.FallbackReason);
                Assert.Contains("outside schema goldsettle", sandbox.FallbackReason);
                return null;
            });
            Assert.Equal(1, Scalar(Target(objectDatabase), "SELECT x FROM public.stray"));

            var log = File.ReadAllText(TaskTestDatabase.LogFilePath);
            Assert.Contains($"reason=ownership", log);
            Assert.Contains($"reason=isolation", log);
            Assert.Contains("[V01][fallback-recorded]", log);
            // Existence check only; goldsettle_stage_local is never connected to or modified.
            Assert.True(DatabaseExists(adminCs, "goldsettle_stage_local"));
            Assert.True(TaskTestDatabase.Snapshot().Fallbacks >= 3);
        }
        finally
        {
            foreach (var database in created)
            {
                TaskTestDatabase.ReleaseLease(database);
                Exec(adminCs, $"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)");
            }
        }
    }

    [StageFact]
    public void V01_CleanupDropsOnlyOwnTaskDatabaseAndSlots()
    {
        // E2E-V01-5: cleanup drops only goldsettle_stage_task_<task>_<lane> and its _s<n> slots after the
        // same name guards; other lanes and the application database are untouched.
        var adminCs = AdminConnection();
        var task = "v01clean_" + Guid.NewGuid().ToString("N")[..8];
        var baseName = TaskTestDatabase.CanonicalName(task, "l1", 1);
        var slot2 = TaskTestDatabase.CanonicalName(task, "l1", 2);
        var otherLane = TaskTestDatabase.CanonicalName(task, "l2", 1);
        try
        {
            foreach (var name in new[] { baseName, slot2, otherLane }) Exec(adminCs, $"CREATE DATABASE \"{name}\"");
            var dropped = TaskTestDatabase.Cleanup(task, "l1").OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Assert.Equal(new[] { baseName, slot2 }.OrderBy(x => x, StringComparer.Ordinal).ToArray(), dropped);
            Assert.False(DatabaseExists(adminCs, baseName));
            Assert.False(DatabaseExists(adminCs, slot2));
            Assert.True(DatabaseExists(adminCs, otherLane));
            Assert.True(DatabaseExists(adminCs, "goldsettle_stage_local"));
            Assert.Empty(TaskTestDatabase.Cleanup(task, "l1"));
            Assert.Throws<InvalidOperationException>(() => TaskTestDatabase.Cleanup("bad-name", "l1"));
            Assert.Throws<InvalidOperationException>(() => TaskTestDatabase.Cleanup(task, "l1;drop"));
        }
        finally
        {
            foreach (var name in new[] { baseName, slot2, otherLane })
            {
                TaskTestDatabase.ReleaseLease(name);
                Exec(adminCs, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
            }
        }
    }
}

// V01 explicit task-database cleanup helper command. The test host does not reliably complete
// network work during ProcessExit, so end-of-run cleanup is invoked explicitly after the suite:
//   GOLDSETTLE_TEST_PG=<disposable admin> GOLDSETTLE_TEST_DB_TASK=<task> GOLDSETTLE_TEST_DB_LANE=<lane> \
//   GOLDSETTLE_TEST_DB_CLEANUP=1 dotnet test tests/GoldSettle.Tests/GoldSettle.Tests.csproj \
//     --filter "FullyQualifiedName~V01_CleanupCommand"
// It drops only goldsettle_stage_task_<task>_<lane> and its _s<n> slots after the same name guards.
// Without GOLDSETTLE_TEST_DB_CLEANUP=1 it is a no-op (same pattern as RealE2EFixture): no PG
// connection is opened, no test is skipped and nothing is dropped.
public sealed class ZTaskTestDatabaseCleanupTests
{
    [Fact]
    public void V01_CleanupCommand()
    {
        if (Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_DB_CLEANUP") != "1") return;
        // Safety: never drop task databases while this process is itself using them (e.g. if the
        // variable is set for a whole-suite run). Cleanup is meant as the separate filtered helper
        // command documented above.
        if (TaskTestDatabase.HasActiveRunState()) return;
        var task = TaskTestDatabase.ConfiguredTask();
        var lane = TaskTestDatabase.ConfiguredLane();
        var baseName = TaskTestDatabase.CanonicalName(task, lane, 1);
        var dropped = TaskTestDatabase.Cleanup(task, lane);
        Assert.All(dropped, name => Assert.True(
            name == baseName || Regex.IsMatch(name, "^" + Regex.Escape(baseName) + @"_s[1-9][0-9]*$"),
            $"unexpected dropped database name {name}"));
        using var connection = new NpgsqlConnection(TaskTestDatabase.AdminConnectionFromEnvironment());
        connection.Open();
        using (var remaining = new NpgsqlCommand("SELECT count(*) FROM pg_database WHERE datname = @base OR datname LIKE @like", connection))
        {
            remaining.Parameters.AddWithValue("base", baseName);
            remaining.Parameters.AddWithValue("like", baseName + "\\_s%");
            Assert.Equal(0L, Convert.ToInt64(remaining.ExecuteScalar()));
        }
        using (var local = new NpgsqlCommand("SELECT count(*) FROM pg_database WHERE datname = 'goldsettle_stage_local'", connection))
            Assert.Equal(1L, Convert.ToInt64(local.ExecuteScalar()));
        Console.WriteLine($"[V01] cleanup command task={task} lane={lane} dropped=[{string.Join(",", dropped)}]");
    }
}
