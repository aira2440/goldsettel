using System.Text.RegularExpressions;
using Npgsql;

// V01 — dedicated per-task PostgreSQL test database helper (revision 4.6, OWNER-DECISIONS §S + §U).
//
// Replaces one CREATE/DROP DATABASE per StageSandbox test with reusable task databases
//   goldsettle_stage_task_<task>_<lane>            (slot 1)
//   goldsettle_stage_task_<task>_<lane>_s<n>       (slot n > 1, simultaneous sandboxes in one test)
// created once per run and reset to a verified empty baseline before each isolated test:
// DROP SCHEMA IF EXISTS goldsettle CASCADE, then assert no goldsettle schema and zero goldsettle
// tables. EnsureCreated is deliberately NOT called by the reset: schema creation is left to the
// code under test (empty-schema and migration coverage stay intact).
//
// Safety rules (all checks below run in helper infrastructure code only — never around test bodies):
//  * name guards refuse goldsettle_stage_local, per-test disposable names (goldsettle_stage_<32 hex>)
//    and any name that is not goldsettle_stage_task_* (lowercase [a-z0-9_], <= 63 chars);
//  * exclusive ownership (approved safeguard 1): the run-specific identifier (GOLDSETTLE_TEST_DB_RUN
//    or a generated run id) is recorded on the lease connection (application_name =
//    gs-v01-lease:<run>) and a session-level PostgreSQL advisory lock (key 570101) is held on the task
//    database for the run lifetime before any reset. If another session/run holds the lease the reset
//    is refused with an explicit error, the task database is left untouched and the sandbox falls
//    back to a fresh per-test disposable database — never into the leased database;
//  * ownership/isolation verification before every reset: current_database() equals the exact
//    computed name, the database owner is the current admin role (or goldsettle), no other client
//    session is connected, and no non-system objects exist outside schema goldsettle;
//  * any infrastructure/reset failure falls back to today's per-test path: a fresh disposable
//    goldsettle_stage_<guid> database created here and dropped WITH (FORCE) on Dispose. Every
//    fallback is recorded in the helper log (stderr + temp log file) and counted;
//  * fallback scope (approved safeguard 2): test bodies are never wrapped in catch/fallback; a failed
//    assertion propagates unchanged and is reported as a failed test, and Dispose-time work cannot
//    convert a failed test into a pass;
//  * cleanup (explicit helper command: GOLDSETTLE_TEST_DB_CLEANUP=1 with the V01_CleanupCommand test, or
//    Cleanup(task, lane)) drops only this
//    task/lane's task database and its _s<n> slots after the same name guards, and only when no other
//    live session owns or connects to that database. It never drops goldsettle_stage_local, the
//    goldsettle_stage_<hex> leftovers or any other database;
//  * never connects to, resets or drops goldsettle_stage_local or another project's database.
internal static class TaskTestDatabase
{
    internal const string Prefix = "goldsettle_stage_task_";
    internal const string ApplicationDatabase = "goldsettle_stage_local";
    // Session-level advisory lock key (bigint form: classid=0, objid=570101, objsubid=1).
    // RuntimeStore's writer lock uses 505005 and is intentionally different.
    internal const long LeaseLockKey = 570101;
    internal const int MaxIdentifierLength = 63;
    // V08 (review finding T03): CREATE/DROP DATABASE uses the one shared 240 s timeout
    // (RealE2EFixture.DatabaseOperationTimeoutSeconds) because a Docker Desktop checkpoint sync
    // can take 30-38 s, longer than the Npgsql default 30 s command timeout.

    private static readonly Regex SafePart = new("^[a-z0-9_]+$", RegexOptions.Compiled);
    private static readonly Regex TaskName = new(@"^goldsettle_stage_task_[a-z0-9_]+$", RegexOptions.Compiled);
    private static readonly Regex DisposableName = new("^goldsettle_stage_[0-9a-f]{32}$", RegexOptions.Compiled);

    private static readonly object Gate = new();
    private static readonly Dictionary<string, SortedSet<int>> Slots = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, LeaseConnection> HeldLeases = new(StringComparer.Ordinal);
    private static readonly string LogFile = Path.Combine(Path.GetTempPath(), "gs-v01", $"taskdb-{Environment.ProcessId}.log");
    private static readonly Lazy<string> RunIdLazy = new(ResolveRunId);

    private static int createdTaskDatabases;
    private static int droppedTaskDatabases;
    private static int resets;
    private static int fallbacks;
    private static int leaseRefusals;
    private static int leaseAcquisitions;
    private static int disposableCreates;
    private static int disposableDrops;

    static TaskTestDatabase()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => OnProcessExit();
    }

    internal static string RunId => RunIdLazy.Value;
    internal static string LogFilePath => LogFile;
    internal static bool HasActiveRunState() { lock (Gate) return HeldLeases.Count > 0 || Slots.Count > 0; }

    internal sealed record Stats(
        int CreatedTaskDatabases,
        int DroppedTaskDatabases,
        int Resets,
        int Fallbacks,
        int LeaseRefusals,
        int LeaseAcquisitions,
        int DisposableCreates,
        int DisposableDrops);

    internal static Stats Snapshot() => new(
        Volatile.Read(ref createdTaskDatabases),
        Volatile.Read(ref droppedTaskDatabases),
        Volatile.Read(ref resets),
        Volatile.Read(ref fallbacks),
        Volatile.Read(ref leaseRefusals),
        Volatile.Read(ref leaseAcquisitions),
        Volatile.Read(ref disposableCreates),
        Volatile.Read(ref disposableDrops));

    private sealed class LeaseConnection(NpgsqlConnection connection, int backendPid)
    {
        internal NpgsqlConnection Connection { get; } = connection;
        internal int BackendPid { get; } = backendPid;
        internal void Close()
        {
            try { Connection.Dispose(); } catch { /* closing a lease connection must not fail a test */ }
        }
    }

    private sealed class LeaseRefusedException(string message) : Exception(message);

    // ---------- naming guards ----------

    internal static string LeaseApplicationName(string runId) => "gs-v01-lease:" + runId;
    internal static string SandboxApplicationName => "gs-v01-sandbox:" + RunId;

    internal static string ConfiguredTask()
    {
        var task = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_DB_TASK");
        return string.IsNullOrEmpty(task) ? "default" : task;
    }

    internal static string ConfiguredLane()
    {
        var lane = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_DB_LANE");
        return string.IsNullOrEmpty(lane) ? "l1" : lane;
    }

    internal static string CanonicalName(string task, string lane, int slot = 1)
    {
        if (string.IsNullOrEmpty(task) || !SafePart.IsMatch(task))
            throw new InvalidOperationException($"V01 name guard: invalid task part '{task}' (expected [a-z0-9_]+).");
        if (string.IsNullOrEmpty(lane) || !SafePart.IsMatch(lane))
            throw new InvalidOperationException($"V01 name guard: invalid lane part '{lane}' (expected [a-z0-9_]+).");
        if (slot < 1)
            throw new InvalidOperationException("V01 name guard: slot must be >= 1.");
        var name = slot == 1 ? $"{Prefix}{task}_{lane}" : $"{Prefix}{task}_{lane}_s{slot}";
        ValidateName(name);
        return name;
    }

    internal static void ValidateName(string? name)
    {
        if (string.IsNullOrEmpty(name))
            throw new InvalidOperationException("V01 name guard: empty database name refused.");
        if (string.Equals(name, ApplicationDatabase, StringComparison.Ordinal))
            throw new InvalidOperationException("V01 name guard: refusing the application database goldsettle_stage_local.");
        if (DisposableName.IsMatch(name))
            throw new InvalidOperationException($"V01 name guard: refusing per-test disposable database name {name}.");
        if (name.Length > MaxIdentifierLength)
            throw new InvalidOperationException($"V01 name guard: database name {name} exceeds {MaxIdentifierLength} characters.");
        if (!TaskName.IsMatch(name))
            throw new InvalidOperationException($"V01 name guard: refusing non-task database name {name}; only goldsettle_stage_task_* is allowed.");
    }

    private static string ResolveRunId()
    {
        var configured = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_DB_RUN");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var value = configured.Trim();
            if (Regex.IsMatch(value, @"^[A-Za-z0-9_.:-]{1,48}$")) return value;
            Log("[V01][warn] GOLDSETTLE_TEST_DB_RUN rejected (expected 1-48 chars of [A-Za-z0-9_.:-]); using a generated run identifier.", stderr: true);
        }
        return $"run-{Environment.ProcessId}-{Guid.NewGuid().ToString("N")[..8]}";
    }

    private static string ResolveBaseName()
    {
        var task = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_DB_TASK");
        var lane = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_DB_LANE");
        if (string.IsNullOrEmpty(task)) task = "default";
        if (string.IsNullOrEmpty(lane)) lane = "l1";
        return CanonicalName(task, lane, 1);
    }

    // ---------- logging ----------

    private static void Log(string line, bool stderr = false)
    {
        var text = $"{DateTimeOffset.UtcNow:O} pid={Environment.ProcessId} {line}";
        try
        {
            var dir = Path.GetDirectoryName(LogFile)!;
            Directory.CreateDirectory(dir);
            lock (Gate) File.AppendAllText(LogFile, text + Environment.NewLine);
        }
        catch { /* logging must never break a test run */ }
        if (stderr) { try { Console.Error.WriteLine(text); } catch { /* stderr unavailable */ } }
    }

    private static void WriteSummary(string stage)
    {
        var s = Snapshot();
        Log($"[V01][summary] stage={stage} run={RunId} task={Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_DB_TASK") ?? "default"} lane={Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_DB_LANE") ?? "l1"} " +
            $"creates={s.CreatedTaskDatabases} drops={s.DroppedTaskDatabases} resets={s.Resets} fallbacks={s.Fallbacks} leaseRefusals={s.LeaseRefusals} leaseAcquisitions={s.LeaseAcquisitions} " +
            $"disposableCreates={s.DisposableCreates} disposableDrops={s.DisposableDrops}", stderr: true);
    }

    private static void OnProcessExit()
    {
        // Best-effort only: the test host does not reliably wait for network work (Npgsql connections
        // do not complete) during ProcessExit, so task-database cleanup is performed by the explicit
        // helper command (TaskTestDatabase.Cleanup / the V01_CleanupCommand test) after the run.
        try
        {
            WriteSummary("exit");
            ReleaseLeases();
        }
        catch (Exception ex)
        {
            Log($"[V01][process-exit-error] {ex.GetType().Name}: {ex.Message}", stderr: true);
        }
    }

    // ---------- slots ----------

    private static int ReserveSlot(string baseName)
    {
        lock (Gate)
        {
            if (!Slots.TryGetValue(baseName, out var set)) { set = new SortedSet<int>(); Slots[baseName] = set; }
            var slot = 1;
            while (set.Contains(slot)) slot++;
            set.Add(slot);
            return slot;
        }
    }

    private static void ReleaseSlot(string? baseName, int slot)
    {
        if (baseName is null || slot < 1) return;
        lock (Gate)
        {
            if (!Slots.TryGetValue(baseName, out var set)) return;
            set.Remove(slot);
            if (set.Count == 0) Slots.Remove(baseName);
        }
    }

    // ---------- acquisition ----------

    internal static Lease Acquire(string envConnection)
    {
        if (string.IsNullOrWhiteSpace(envConnection))
            throw new InvalidOperationException("V01: GOLDSETTLE_TEST_PG is required for the task test database.");
        var builder = new NpgsqlConnectionStringBuilder(envConnection);
        if (string.Equals(builder.Database, ApplicationDatabase, StringComparison.Ordinal))
            throw new InvalidOperationException("V01 name guard: GOLDSETTLE_TEST_PG must never point at the application database goldsettle_stage_local.");
        builder.Pooling = false;
        var admin = builder.ConnectionString;
        _ = RunId; // initialize once and record the run identifier

        string baseName;
        try { baseName = ResolveBaseName(); }
        catch (Exception ex)
        {
            Log($"[V01][fallback] reason=name-guard detail={ex.Message} db=<refused> slot=1 run={RunId}", stderr: true);
            return CreateFallback(admin, null, 1, "name-guard: " + ex.Message);
        }
        var slot = ReserveSlot(baseName);
        var name = slot == 1 ? baseName : $"{baseName}_s{slot}";
        try { ValidateName(name); }
        catch (Exception ex)
        {
            Log($"[V01][fallback] reason=name-guard detail={ex.Message} db={name} slot={slot} run={RunId}", stderr: true);
            return CreateFallback(admin, baseName, slot, "name-guard: " + ex.Message);
        }
        try
        {
            EnsureDatabase(admin, name);
            var lease = EnsureLease(admin, name);
            VerifyOwnershipAndIsolation(admin, lease, name);
            ResetToCleanBaseline(lease, name);
            return new Lease(admin, BuildTarget(admin, name), name, baseName, slot, usedFallback: false, reason: null, isDisposable: false);
        }
        catch (Exception ex)
        {
            // Only helper infrastructure/reset code runs inside this try block. Test bodies and their
            // assertions run later, outside any catch wrapper (approved safeguard 2).
            var kind = Classify(ex);
            Log($"[V01][fallback] reason={kind} detail={ex.Message} db={name} slot={slot} run={RunId}", stderr: true);
            return CreateFallback(admin, baseName, slot, $"{kind}: {ex.Message}");
        }
    }

    private static string Classify(Exception ex) =>
        ex is LeaseRefusedException ? "lease-refused"
        : ex.Message.StartsWith("V01 ownership", StringComparison.Ordinal) ? "ownership"
        : ex.Message.StartsWith("V01 isolation", StringComparison.Ordinal) ? "isolation"
        : "reset";

    private static string BuildTarget(string adminCs, string database)
    {
        var builder = new NpgsqlConnectionStringBuilder(adminCs)
        {
            Database = database,
            Pooling = false,
            ApplicationName = SandboxApplicationName
        };
        return builder.ConnectionString;
    }

    private static void EnsureDatabase(string adminCs, string name)
    {
        using var conn = new NpgsqlConnection(adminCs);
        conn.Open();
        using (var check = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = @name", conn))
        {
            check.Parameters.AddWithValue("name", name);
            if (check.ExecuteScalar() is not null) return;
        }
        try
        {
            using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", conn) { CommandTimeout = RealE2EFixture.DatabaseOperationTimeoutSeconds };
            create.ExecuteNonQuery();
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.DuplicateDatabase)
        {
            return; // another process created it between the check and CREATE
        }
        Interlocked.Increment(ref createdTaskDatabases);
        Log($"[V01] create db={name} run={RunId}");
    }

    private static LeaseConnection EnsureLease(string adminCs, string dbName)
    {
        lock (Gate)
        {
            if (HeldLeases.TryGetValue(dbName, out var existing)) return existing;
        }
        var builder = new NpgsqlConnectionStringBuilder(adminCs)
        {
            Database = dbName,
            Pooling = false,
            ApplicationName = LeaseApplicationName(RunId)
        };
        var connection = new NpgsqlConnection(builder.ConnectionString);
        try
        {
            connection.Open();
            bool acquired;
            using (var command = new NpgsqlCommand($"SELECT pg_try_advisory_lock({LeaseLockKey})", connection))
                acquired = command.ExecuteScalar() is true;
            if (!acquired)
            {
                var holder = DescribeLeaseHolder(adminCs, dbName);
                Interlocked.Increment(ref leaseRefusals);
                var message = $"V01 lease refused for database {dbName}: exclusive lease held by another run/session ({holder}); run={RunId}; reset refused, database untouched.";
                Log($"[V01][lease-refused] {message}", stderr: true);
                connection.Dispose();
                throw new LeaseRefusedException(message);
            }
            int pid;
            using (var command = new NpgsqlCommand("SELECT pg_backend_pid()", connection))
                pid = Convert.ToInt32(command.ExecuteScalar());
            var lease = new LeaseConnection(connection, pid);
            lock (Gate) { HeldLeases[dbName] = lease; }
            Interlocked.Increment(ref leaseAcquisitions);
            Log($"[V01] lease-acquired db={dbName} run={RunId} pid={pid}");
            return lease;
        }
        catch (LeaseRefusedException) { throw; }
        catch
        {
            try { connection.Dispose(); } catch { /* ignore */ }
            throw;
        }
    }

    private static string DescribeLeaseHolder(string adminCs, string dbName)
    {
        try
        {
            using var conn = new NpgsqlConnection(adminCs);
            conn.Open();
            using var cmd = new NpgsqlCommand("""
                SELECT coalesce(nullif(a.application_name, ''), '<unnamed>') || ' pid=' || l.pid
                FROM pg_locks l JOIN pg_stat_activity a ON a.pid = l.pid
                WHERE l.locktype = 'advisory' AND l.granted AND l.classid::bigint = 0 AND l.objid::bigint = @key AND l.objsubid = 1
                  AND l.database = (SELECT oid FROM pg_database WHERE datname = @name)
                ORDER BY l.pid LIMIT 1
                """, conn);
            cmd.Parameters.AddWithValue("key", LeaseLockKey);
            cmd.Parameters.AddWithValue("name", dbName);
            return cmd.ExecuteScalar() as string ?? "holder session not visible";
        }
        catch (Exception ex) { return "holder lookup failed: " + ex.Message; }
    }

    private static void VerifyOwnershipAndIsolation(string adminCs, LeaseConnection lease, string name)
    {
        // (1) exact computed database name
        using (var command = new NpgsqlCommand("SELECT current_database()", lease.Connection))
        {
            var current = command.ExecuteScalar() as string;
            if (!string.Equals(current, name, StringComparison.Ordinal))
                throw new InvalidOperationException($"V01 ownership check failed for {name}: current_database() returned '{current}'.");
        }
        using (var admin = new NpgsqlConnection(adminCs))
        {
            admin.Open();
            // (2) exists and owned by the current role (or the goldsettle admin role)
            string? owner = null, currentRole = null;
            using (var command = new NpgsqlCommand("SELECT pg_get_userbyid(datdba), current_user FROM pg_database WHERE datname = @name", admin))
            {
                command.Parameters.AddWithValue("name", name);
                using var reader = command.ExecuteReader();
                if (reader.Read()) { owner = reader.GetString(0); currentRole = reader.GetString(1); }
            }
            if (owner is null)
                throw new InvalidOperationException($"V01 ownership check failed: database {name} does not exist.");
            if (!string.Equals(owner, currentRole, StringComparison.Ordinal) && !string.Equals(owner, "goldsettle", StringComparison.Ordinal))
                throw new InvalidOperationException($"V01 ownership check failed for {name}: owned by '{owner}', expected '{currentRole}' (current role) or 'goldsettle'.");
            // (3) no other session connected. Our own lease backend and our own run's sandbox
            // connections (application_name gs-v01-sandbox:<run>) are excluded; a closed/leaked
            // connection from this run is not a foreign session. Retry briefly so a connection
            // closed by the previous test can finish disconnecting.
            var others = new List<string>();
            for (var attempt = 0; ; attempt++)
            {
                others.Clear();
                using (var command = new NpgsqlCommand("""
                    SELECT pid, coalesce(nullif(application_name, ''), '<unnamed>'), coalesce(usename, '')
                    FROM pg_stat_activity
                    WHERE datname = @name AND pid <> pg_backend_pid() AND pid <> @leasePid AND backend_type = 'client backend'
                      AND coalesce(application_name, '') <> @ownApp
                    ORDER BY pid
                    """, admin))
                {
                    command.Parameters.AddWithValue("name", name);
                    command.Parameters.AddWithValue("leasePid", lease.BackendPid);
                    command.Parameters.AddWithValue("ownApp", SandboxApplicationName);
                    using var reader = command.ExecuteReader();
                    while (reader.Read())
                        others.Add($"pid={reader.GetInt32(0)} application_name={reader.GetString(1)} user={reader.GetString(2)}");
                }
                if (others.Count == 0) break;
                if (attempt >= 10)
                    throw new InvalidOperationException($"V01 isolation check failed for {name}: other session(s) connected: {string.Join("; ", others)}.");
                Thread.Sleep(50);
            }
        }
        // (4) no non-system objects outside schema goldsettle (they are never dropped)
        using (var command = new NpgsqlCommand("""
            SELECT
              (SELECT count(*) FROM pg_namespace n
                WHERE n.nspname NOT IN ('pg_catalog', 'information_schema', 'pg_toast', 'public', 'goldsettle')
                  AND n.nspname !~ '^pg_(toast_)?temp')
            + (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname NOT IN ('pg_catalog', 'information_schema', 'pg_toast', 'goldsettle')
                  AND n.nspname !~ '^pg_(toast_)?temp'
                  AND c.relkind IN ('r', 'p', 'v', 'm', 'S', 'f', 'c'))
            + (SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
                WHERE n.nspname NOT IN ('pg_catalog', 'information_schema', 'pg_toast', 'goldsettle')
                  AND n.nspname !~ '^pg_(toast_)?temp')
            + (SELECT count(*) FROM pg_type t JOIN pg_namespace n ON n.oid = t.typnamespace
                WHERE n.nspname NOT IN ('pg_catalog', 'information_schema', 'pg_toast', 'goldsettle')
                  AND n.nspname !~ '^pg_(toast_)?temp'
                  AND t.typtype IN ('e', 'd', 'r', 'm'))
            """, lease.Connection))
        {
            var count = Convert.ToInt64(command.ExecuteScalar());
            if (count != 0)
                throw new InvalidOperationException($"V01 isolation check failed for {name}: {count} non-system object(s) exist outside schema goldsettle; refusing to drop anything else.");
        }
    }

    private static void ResetToCleanBaseline(LeaseConnection lease, string name)
    {
        // Verified clean baseline: drop only schema goldsettle, then assert the baseline is empty.
        // No EnsureCreated here: the code under test creates the schema lazily.
        using (var drop = new NpgsqlCommand("DROP SCHEMA IF EXISTS goldsettle CASCADE", lease.Connection))
            drop.ExecuteNonQuery();
        using (var verify = new NpgsqlCommand(
            "SELECT (SELECT count(*) FROM information_schema.schemata WHERE schema_name = 'goldsettle'), " +
            "(SELECT count(*) FROM information_schema.tables WHERE table_schema = 'goldsettle')", lease.Connection))
        {
            using var reader = verify.ExecuteReader();
            if (!reader.Read())
                throw new InvalidOperationException($"V01 baseline verification failed for {name}: no result.");
            var schema = reader.GetInt64(0);
            var tables = reader.GetInt64(1);
            if (schema != 0 || tables != 0)
                throw new InvalidOperationException($"V01 baseline verification failed for {name}: goldsettle schema={schema}, tables={tables}; expected empty.");
        }
        Interlocked.Increment(ref resets);
        Log($"[V01] reset db={name} run={RunId}");
    }

    // ---------- recorded fallback ----------

    private static Lease CreateFallback(string adminCs, string? baseName, int slot, string reason)
    {
        var name = "goldsettle_stage_" + Guid.NewGuid().ToString("N");
        try
        {
            using var conn = new NpgsqlConnection(adminCs);
            conn.Open();
            using var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", conn) { CommandTimeout = RealE2EFixture.DatabaseOperationTimeoutSeconds };
            create.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"V01 disposable fallback database creation failed ({reason}): {ex.Message}", ex);
        }
        Interlocked.Increment(ref disposableCreates);
        Interlocked.Increment(ref fallbacks);
        Log($"[V01][fallback-recorded] fallbackDatabase={name} reason={reason} taskDatabase={baseName ?? "<none>"} slot={slot} run={RunId} fallbackCount={Volatile.Read(ref fallbacks)}", stderr: true);
        return new Lease(adminCs, BuildTarget(adminCs, name), name, baseName, slot, usedFallback: true, reason, isDisposable: true);
    }

    // ---------- leases and cleanup ----------

    internal static bool ReleaseLease(string databaseName)
    {
        LeaseConnection? lease;
        lock (Gate)
        {
            if (!HeldLeases.TryGetValue(databaseName, out lease)) return false;
            HeldLeases.Remove(databaseName);
        }
        lease.Close();
        Log($"[V01] lease-released db={databaseName} run={RunId}");
        return true;
    }

    internal static int ReleaseLeases()
    {
        List<KeyValuePair<string, LeaseConnection>> held;
        lock (Gate)
        {
            held = HeldLeases.ToList();
            HeldLeases.Clear();
        }
        foreach (var entry in held) entry.Value.Close();
        if (held.Count > 0) Log($"[V01] leases-released count={held.Count} run={RunId}");
        return held.Count;
    }

    internal static string AdminConnectionFromEnvironment()
    {
        var raw = Environment.GetEnvironmentVariable("GOLDSETTLE_TEST_PG");
        if (string.IsNullOrWhiteSpace(raw))
            throw new InvalidOperationException("V01: GOLDSETTLE_TEST_PG is required for task database cleanup.");
        var builder = new NpgsqlConnectionStringBuilder(raw);
        if (string.Equals(builder.Database, ApplicationDatabase, StringComparison.Ordinal))
            throw new InvalidOperationException("V01 name guard: refusing to connect to the application database goldsettle_stage_local.");
        builder.Pooling = false;
        return builder.ConnectionString;
    }

    // Drops only goldsettle_stage_task_<task>_<lane> and its _s<n> slots, after the same name guards,
    // and only when this run owns the lease or no other session holds/connects. Returns dropped names.
    internal static IReadOnlyList<string> Cleanup(string task, string lane)
    {
        var baseName = CanonicalName(task, lane, 1);
        var adminCs = AdminConnectionFromEnvironment();
        var slotPattern = new Regex("^" + Regex.Escape(baseName) + @"_s([1-9][0-9]*)$", RegexOptions.Compiled);
        var candidates = new List<string>();
        using (var conn = new NpgsqlConnection(adminCs))
        {
            conn.Open();
            using var command = new NpgsqlCommand("SELECT datname FROM pg_database WHERE datname = @base OR datname LIKE @like ORDER BY datname", conn);
            command.Parameters.AddWithValue("base", baseName);
            command.Parameters.AddWithValue("like", baseName + "\\_s%");
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var name = reader.GetString(0);
                if (name == baseName || slotPattern.IsMatch(name)) candidates.Add(name);
            }
        }
        var dropped = new List<string>();
        Log($"[V01] cleanup-start task={task} lane={lane} candidates=[{string.Join(",", candidates)}]");
        foreach (var name in candidates)
        {
            ValidateName(name);
            bool ownedByThisRun;
            lock (Gate) ownedByThisRun = HeldLeases.ContainsKey(name);
            if (ownedByThisRun)
            {
                // The lease is held by this run, so any connection is this run's own (possibly a leaked
                // undisposed test connection). A foreign session still refuses the drop.
                var foreign = OtherSessions(adminCs, name, external: LeaseApplicationName(RunId),
                    excludedApplication: SandboxApplicationName);
                if (foreign.Count > 0)
                {
                    Log($"[V01][cleanup-skip] db={name} foreign session(s) connected: {string.Join("; ", foreign)}");
                    continue;
                }
                ReleaseLease(name);
                if (DropDatabase(adminCs, name, withForce: true)) dropped.Add(name);
                continue;
            }
            // Not leased by this run: take the exclusive lease briefly to prove no other session
            // owns it, and skip when another session holds it or is connected.
            var builder = new NpgsqlConnectionStringBuilder(adminCs)
            {
                Database = name,
                Pooling = false,
                ApplicationName = LeaseApplicationName(RunId)
            };
            bool free;
            try
            {
                using var probe = new NpgsqlConnection(builder.ConnectionString);
                probe.Open();
                using (var lockCommand = new NpgsqlCommand($"SELECT pg_try_advisory_lock({LeaseLockKey})", probe))
                {
                    if (lockCommand.ExecuteScalar() is not true)
                    {
                        Log($"[V01][cleanup-skip] db={name} lease held by another session");
                        continue;
                    }
                }
                using (var sessions = new NpgsqlCommand("SELECT count(*) FROM pg_stat_activity WHERE datname = @name AND pid <> pg_backend_pid() AND backend_type = 'client backend'", probe))
                {
                    sessions.Parameters.AddWithValue("name", name);
                    free = Convert.ToInt64(sessions.ExecuteScalar()) == 0;
                }
                if (!free) Log($"[V01][cleanup-skip] db={name} has another connected session");
                using var unlock = new NpgsqlCommand("SELECT pg_advisory_unlock_all()", probe);
                unlock.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Log($"[V01][cleanup-skip] db={name} probe failed: {ex.Message}");
                continue;
            }
            if (!free) continue;
            if (DropDatabase(adminCs, name, withForce: false)) dropped.Add(name);
        }
        Log($"[V01] cleanup task={task} lane={lane} dropped=[{string.Join(",", dropped)}]");
        return dropped;
    }

    private static bool DropDatabase(string adminCs, string name, bool withForce)
    {
        try
        {
            ValidateName(name);
            using var conn = new NpgsqlConnection(adminCs);
            conn.Open();
            using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{name}\"{(withForce ? " WITH (FORCE)" : "")}", conn) { CommandTimeout = RealE2EFixture.DatabaseOperationTimeoutSeconds };
            drop.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            Log($"[V01][cleanup-failed] db={name} error={ex.Message}", stderr: true);
            return false;
        }
        Interlocked.Increment(ref droppedTaskDatabases);
        Log($"[V01] cleanup-dropped db={name} withForce={withForce} run={RunId}");
        return true;
    }

    private static List<string> OtherSessions(string adminCs, string name, string external, string excludedApplication)
    {
        var others = new List<string>();
        using var conn = new NpgsqlConnection(adminCs);
        conn.Open();
        using var command = new NpgsqlCommand("""
            SELECT pid, coalesce(nullif(application_name, ''), '<unnamed>'), coalesce(usename, '')
            FROM pg_stat_activity
            WHERE datname = @name AND pid <> pg_backend_pid() AND backend_type = 'client backend'
              AND coalesce(application_name, '') <> @excluded
              AND coalesce(application_name, '') <> @external
            ORDER BY pid
            """, conn);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("excluded", excludedApplication);
        command.Parameters.AddWithValue("external", external);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            others.Add($"pid={reader.GetInt32(0)} application_name={reader.GetString(1)} user={reader.GetString(2)}");
        return others;
    }

    // ---------- sandbox handle ----------

    internal sealed class Lease : IDisposable
    {
        private readonly string admin;
        private bool disposed;

        internal Lease(string admin, string connection, string databaseName, string? baseName, int slot, bool usedFallback, string? reason, bool isDisposable)
        {
            this.admin = admin;
            Connection = connection;
            DatabaseName = databaseName;
            BaseName = baseName;
            Slot = slot;
            UsedFallback = usedFallback;
            FallbackReason = reason;
            IsDisposable = isDisposable;
        }

        internal string Connection { get; }
        internal string DatabaseName { get; }
        internal string? BaseName { get; }
        internal int Slot { get; }
        internal bool UsedFallback { get; }
        internal string? FallbackReason { get; }
        internal bool IsDisposable { get; }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try
            {
                if (IsDisposable)
                {
                    // Existing per-test disposable path: fresh goldsettle_stage_<guid> dropped WITH (FORCE).
                    using var conn = new NpgsqlConnection(admin);
                    conn.Open();
                    using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{DatabaseName}\" WITH (FORCE)", conn) { CommandTimeout = RealE2EFixture.DatabaseOperationTimeoutSeconds };
                    drop.ExecuteNonQuery();
                    Interlocked.Increment(ref disposableDrops);
                    Log($"[V01] fallback-drop db={DatabaseName}");
                }
            }
            finally
            {
                ReleaseSlot(BaseName, Slot);
            }
        }
    }
}
