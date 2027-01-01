using System.ComponentModel;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace GoldSettle.Ocr.Jobs;

/// <summary>Admission result of <see cref="OcrWorker.EnqueueWithBackpressureAsync"/>.</summary>
public enum WorkerEnqueueStatus
{
    Created,
    Duplicate,
    Conflict,
    Backpressure,
}

/// <summary>
/// Outcome of a backpressure-aware enqueue. <see cref="WorkerEnqueueStatus.Backpressure"/> means the bounded
/// queue was at its configured depth: no job row was written, the request was neither dropped nor mutated,
/// and the original input stays with its caller (manual review / later retry).
/// </summary>
public sealed record WorkerEnqueueResult(WorkerEnqueueStatus Status, OcrJob? Job)
{
    public bool IsCreated => Status == WorkerEnqueueStatus.Created;

    public bool IsDuplicate => Status == WorkerEnqueueStatus.Duplicate;

    public bool IsConflict => Status == WorkerEnqueueStatus.Conflict;

    public bool IsBackpressured => Status == WorkerEnqueueStatus.Backpressure;
}

/// <summary>
/// Explicit worker settings (OCR-07B). Every value is required and validated — there are no hidden defaults.
/// <see cref="CanAcceptQueueDepth"/> and <see cref="JobTimeout"/> are supplied from the validated
/// <c>OcrLimits</c> configuration by the host wiring (e.g. <c>limits.CanAcceptQueueDepth</c> and
/// <c>limits.JobTimeout</c>), keeping this project free of a Storage/Npgsql compile dependency.
/// </summary>
public sealed record OcrWorkerOptions
{
    /// <summary>Lease owner identifier written to <c>lease_owner</c> for jobs this worker claims.</summary>
    public required string WorkerId { get; init; }

    /// <summary>Upper bound on jobs processed simultaneously by this worker (bounded concurrency semaphore).</summary>
    public required int MaxConcurrency { get; init; }

    /// <summary>Per-job wall-clock bound; when exceeded the job token is cancelled (child processes are killed).</summary>
    public required TimeSpan JobTimeout { get; init; }

    /// <summary>Lease duration granted on claim and extended on each heartbeat.</summary>
    public required TimeSpan LeaseDuration { get; init; }

    /// <summary>Interval between lease heartbeats while a job is processed (must be less than <see cref="LeaseDuration"/>).</summary>
    public required TimeSpan HeartbeatInterval { get; init; }

    /// <summary>Idle poll interval of the claim loop when no job is claimable.</summary>
    public required TimeSpan PollInterval { get; init; }

    /// <summary>
    /// Admission predicate for bounded queue backpressure (same rule as <c>OcrLimits.CanAcceptQueueDepth</c>):
    /// true when another pending job may be admitted at the given queue depth.
    /// </summary>
    public required Func<long, bool> CanAcceptQueueDepth { get; init; }

    /// <summary>Bounded retry classification/backoff policy for failed attempts.</summary>
    public required RetryPolicy RetryPolicy { get; init; }
}

/// <summary>
/// Result of one job attempt returned by a <see cref="JobProcessor"/>. <see cref="Failed"/> validates the
/// failure class against the frozen contract classes; success carries no failure class.
/// </summary>
public sealed record JobExecutionOutcome
{
    private JobExecutionOutcome(bool succeeded, string? failureClass)
    {
        Succeeded = succeeded;
        FailureClass = failureClass;
    }

    public bool Succeeded { get; }

    public string? FailureClass { get; }

    public static JobExecutionOutcome Success { get; } = new(true, null);

    public static JobExecutionOutcome Failed(string failureClass)
    {
        if (!FailureClasses.IsValid(failureClass))
        {
            throw new ArgumentException("failureClass: unsupported contract failure class", nameof(failureClass));
        }

        return new JobExecutionOutcome(false, failureClass);
    }
}

/// <summary>
/// Job attempt processor. It receives the claimed job and the per-job cancellation token (cancelled on the
/// worker's per-job timeout or on worker shutdown). Processors must honor the token, terminate any child
/// tools when cancelled (see <see cref="ChildProcessRunner"/>), and publish outputs atomically only when
/// returning <see cref="JobExecutionOutcome.Success"/> — a crash or cancellation never leaves a committed
/// partial result. The worker commits only the final job state (<c>succeeded</c>/<c>failed</c>) after the
/// processor reports success or an attempt failure.
/// </summary>
public delegate Task<JobExecutionOutcome> JobProcessor(OcrJob job, CancellationToken cancellationToken);

/// <summary>Child process invocation: file name plus verbatim arguments (no shell interpolation).</summary>
public sealed record ChildProcessSpec(string FileName, IReadOnlyList<string> Arguments, string? WorkingDirectory = null);

/// <summary>Result of a child process run; <see cref="Cancelled"/> is true when the run was terminated by cancellation.</summary>
public sealed record ChildProcessResult(int ExitCode, bool Cancelled, string StandardOutput, string StandardError);

/// <summary>
/// Child tool/model process runner for OCR jobs: starts the process without a shell, captures bounded
/// stdout/stderr, and on cancellation (per-job timeout, worker shutdown or caller cancellation) terminates the
/// entire process tree so no descendant keeps running or holds output handles.
/// </summary>
public sealed class ChildProcessRunner
{
    public const int DefaultMaxCaptureChars = 64 * 1024;
    private static readonly TimeSpan ExitWaitGrace = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan OutputDrainGrace = TimeSpan.FromSeconds(5);

    private readonly int _maxCaptureChars;

    public ChildProcessRunner(int maxCaptureChars = DefaultMaxCaptureChars)
    {
        if (maxCaptureChars < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCaptureChars), "Capture limit must be zero or positive.");
        }

        _maxCaptureChars = maxCaptureChars;
    }

    public async Task<ChildProcessResult> RunAsync(ChildProcessSpec spec, CancellationToken cancellationToken)
    {
        if (spec is null)
        {
            throw new ArgumentNullException(nameof(spec));
        }

        if (string.IsNullOrWhiteSpace(spec.FileName))
        {
            throw new ArgumentException("FileName: required", nameof(spec));
        }

        if (spec.Arguments is null)
        {
            throw new ArgumentException("Arguments: required", nameof(spec));
        }

        if (spec.WorkingDirectory is not null && string.IsNullOrWhiteSpace(spec.WorkingDirectory))
        {
            throw new ArgumentException("WorkingDirectory: must be null or non-whitespace", nameof(spec));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var info = new ProcessStartInfo(spec.FileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (spec.WorkingDirectory is not null)
        {
            info.WorkingDirectory = spec.WorkingDirectory;
        }

        foreach (var argument in spec.Arguments)
        {
            if (argument is null)
            {
                throw new ArgumentException("Arguments: entries must not be null", nameof(spec));
            }

            info.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = info };
        if (!process.Start())
        {
            throw new InvalidOperationException("Child process could not be started.");
        }

        var stdout = new CaptureSink(_maxCaptureChars);
        var stderr = new CaptureSink(_maxCaptureChars);
        var stdoutPump = PumpAsync(process.StandardOutput, stdout);
        var stderrPump = PumpAsync(process.StandardError, stderr);

        var cancelled = false;
        using (cancellationToken.Register(static state => KillTree((Process)state!), process))
        {
            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                KillTree(process);
                await WaitForExitBoundedAsync(process).ConfigureAwait(false);
            }
        }

        await WaitForPumpsBoundedAsync(stdoutPump, stderrPump).ConfigureAwait(false);

        var exitCode = -1;
        try
        {
            if (process.HasExited)
            {
                exitCode = process.ExitCode;
            }
        }
        catch (InvalidOperationException)
        {
            // Process handle not associated with a started process; keep the sentinel exit code.
        }

        return new ChildProcessResult(exitCode, cancelled, stdout.ToString(), stderr.ToString());
    }

    private static async Task PumpAsync(StreamReader reader, CaptureSink sink)
    {
        var buffer = new char[4096];
        try
        {
            while (true)
            {
                var read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false);
                if (read <= 0)
                {
                    return;
                }

                sink.Append(buffer.AsSpan(0, read));
            }
        }
        catch (Exception)
        {
            // Pipe closed by process termination; captured output is best-effort metadata only.
        }
    }

    private static async Task WaitForExitBoundedAsync(Process process)
    {
        try
        {
            await process.WaitForExitAsync(CancellationToken.None).WaitAsync(ExitWaitGrace).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The tree kill was requested; do not hang the worker on an unkillable child.
        }
        catch (Exception)
        {
            // Process already exited or handle disposed; cancellation result is still reported.
        }
    }

    private static async Task WaitForPumpsBoundedAsync(params Task[] pumps)
    {
        try
        {
            await Task.WhenAll(pumps).WaitAsync(OutputDrainGrace).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // An escaped descendant still holds the pipe; bounded captures are reported as-is.
        }
        catch (Exception)
        {
            // Pump failures are already contained; output is best-effort metadata only.
        }
    }

    private static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Process already exited.
        }
        catch (Win32Exception)
        {
            // Process already gone or not killable.
        }
        catch (NotSupportedException)
        {
            // Platform does not support tree termination; best effort only.
        }
    }

    private sealed class CaptureSink
    {
        private readonly int _limit;
        private readonly StringBuilder _builder = new();
        private readonly object _gate = new();

        public CaptureSink(int limit)
        {
            _limit = limit;
        }

        public void Append(ReadOnlySpan<char> chars)
        {
            lock (_gate)
            {
                var remaining = _limit - _builder.Length;
                if (remaining <= 0)
                {
                    return;
                }

                _builder.Append(chars[..Math.Min(remaining, chars.Length)]);
            }
        }

        public override string ToString()
        {
            lock (_gate)
            {
                return _builder.ToString();
            }
        }
    }
}

/// <summary>
/// Async durable OCR job worker loop (OCR-07B) over <see cref="JobStore"/>:
/// <list type="bullet">
/// <item><description><b>Restart recovery:</b> <see cref="RunAsync"/> first calls
/// <see cref="JobStore.RequeueExpiredAsync"/>; abandoned running jobs whose lease expired are returned to
/// <c>queued</c> (attempts/started_at preserved) and processed again with no partial output because a
/// processor commits outputs atomically only on success and the worker marks <c>succeeded</c> only after the
/// processor reports success.</description></item>
/// <item><description><b>Bounded concurrency:</b> a <see cref="SemaphoreSlim"/> of
/// <see cref="OcrWorkerOptions.MaxConcurrency"/> slots bounds claimed/processing jobs; processing runs off
/// the claim loop, so a slow or timed-out job never blocks other jobs.</description></item>
/// <item><description><b>Per-job timeout and cancellation:</b> each attempt runs with a token linked to the
/// worker stopping token and auto-cancelled after <see cref="OcrWorkerOptions.JobTimeout"/>; timeout records
/// the <c>tool-timeout</c> failure class, and processors kill child processes through
/// <see cref="ChildProcessRunner"/>. Shutdown cancellation leaves the job recoverable (running, lease
/// shortened to the minimum positive duration) instead of recording a terminal failure.</description></item>
/// <item><description><b>Lease heartbeat:</b> while a job is processed the lease is extended every
/// <see cref="OcrWorkerOptions.HeartbeatInterval"/>; a lost lease cancels the attempt and prevents any
/// terminal commit.</description></item>
/// <item><description><b>Bounded retries:</b> transient failures (<see cref="RetryPolicy"/>) with remaining
/// budget (at most 2 retries) are rescheduled by shortening the lease to the computed backoff — the job
/// becomes claimable again when the backoff elapses, incrementing its persisted <c>attempts</c> and
/// preserving <c>started_at</c>. Permanent failures and exhausted transient failures are recorded as
/// terminal <c>failed</c> with the contract <c>failureClass</c>.</description></item>
/// <item><description><b>Backpressure:</b> <see cref="EnqueueWithBackpressureAsync"/> admits new work only when
/// <see cref="OcrWorkerOptions.CanAcceptQueueDepth"/> accepts the current pending depth (queued + running
/// jobs); at the configured cap it returns <see cref="WorkerEnqueueStatus.Backpressure"/> without writing or
/// mutating anything, so the original input is never dropped.</description></item>
/// </list>
/// The worker writes no logs, metrics or output files of its own and never touches GoldSettle tables; every
/// job transition goes through <see cref="JobStore"/>.
/// </summary>
public sealed class OcrWorker
{
    private const string PendingDepthSql =
        "SELECT count(*) FROM ocr.\"Jobs\" WHERE state IN ('queued', 'running')";
    private const string IdempotencyKeyExistsSql =
        "SELECT 1 FROM ocr.\"Jobs\" WHERE idempotency_key = @idempotencyKey LIMIT 1";

    /// <summary>Minimal positive lease duration used to release a lease early for immediate restart recovery.</summary>
    public static readonly TimeSpan ReleaseLeaseDuration = TimeSpan.FromMilliseconds(1);

    private readonly JobStore _store;
    private readonly Func<DbConnection> _connectionFactory;
    private readonly OcrWorkerOptions _options;
    private readonly JobProcessor _processJob;
    private readonly TimeProvider _clock;
    private readonly RetryPolicy _retryPolicy;
    private readonly SemaphoreSlim _slots;
    private readonly SemaphoreSlim _admission = new(1, 1);
    private JobInputStaging? _inputStaging;
    private int _running;

    public OcrWorker(
        JobStore store,
        Func<DbConnection> connectionFactory,
        OcrWorkerOptions options,
        JobProcessor processJob,
        TimeProvider? clock = null,
        JobInputStaging? inputStaging = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _processJob = processJob ?? throw new ArgumentNullException(nameof(processJob));
        _clock = clock ?? TimeProvider.System;
        _inputStaging = inputStaging;
        ValidateOptions(options);
        _retryPolicy = options.RetryPolicy;
        _slots = new SemaphoreSlim(options.MaxConcurrency, options.MaxConcurrency);
    }

    /// <summary>True while <see cref="RunAsync"/> is executing on this instance.</summary>
    public bool IsRunning => Volatile.Read(ref _running) == 1;

    /// <summary>
    /// OCR-18 Host wiring hook: attaches the protected temporary input staging used by the worker input claim
    /// gate and terminal/timeout deletion hooks. Called once by the Host before any job is claimed; rejects a
    /// second attachment (never replaces a configured staging instance) and preserves the null default for
    /// existing metadata-only/worker callers. No bytes, digests or values are logged.
    /// </summary>
    public void AttachInputStaging(JobInputStaging inputStaging)
    {
        if (inputStaging is null)
        {
            throw new ArgumentNullException(nameof(inputStaging));
        }

        if (Interlocked.CompareExchange(ref _inputStaging, inputStaging, null) is not null)
        {
            throw new InvalidOperationException("Input staging is already attached to this worker.");
        }
    }

    /// <summary>
    /// Current bounded queue depth: jobs in a non-terminal state (<c>queued</c> plus <c>running</c>). The
    /// admission predicate <see cref="OcrWorkerOptions.CanAcceptQueueDepth"/> is evaluated against this value.
    /// </summary>
    public async Task<long> GetQueueDepthAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = _connectionFactory();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = PendingDepthSql;
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        var depth = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        return depth < 0 ? 0 : depth;
    }

    /// <summary>
    /// Bounded-queue enqueue admission. An existing idempotency key is always resolved by
    /// <see cref="JobStore.EnqueueAsync"/> (duplicate or conflict — no new work is admitted, so backpressure
    /// does not apply to it). Otherwise the current pending queue depth is checked with
    /// <see cref="OcrWorkerOptions.CanAcceptQueueDepth"/>; when the cap is reached the request is rejected
    /// with <see cref="WorkerEnqueueStatus.Backpressure"/> and nothing is written, dropped or mutated.
    /// Admission checks are serialized in-process; the store's unique key constraint still resolves races.
    /// </summary>
    public async Task<WorkerEnqueueResult> EnqueueWithBackpressureAsync(
        EnqueueRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null)
        {
            throw new JobStoreValidationException("request: required");
        }

        await _admission.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var keyUsable = !string.IsNullOrWhiteSpace(request.IdempotencyKey)
                && request.IdempotencyKey.Length <= JobStore.MaxIdempotencyKeyLength;
            if (keyUsable && await IdempotencyKeyExistsAsync(request.IdempotencyKey, cancellationToken).ConfigureAwait(false))
            {
                return MapEnqueueResult(await _store.EnqueueAsync(request, cancellationToken).ConfigureAwait(false));
            }

            var depth = await GetQueueDepthAsync(cancellationToken).ConfigureAwait(false);
            if (!_options.CanAcceptQueueDepth(depth))
            {
                return new WorkerEnqueueResult(WorkerEnqueueStatus.Backpressure, null);
            }

            return MapEnqueueResult(await _store.EnqueueAsync(request, cancellationToken).ConfigureAwait(false));
        }
        finally
        {
            _admission.Release();
        }
    }

    /// <summary>
    /// Runs the worker loop until <paramref name="stoppingToken"/> is cancelled. On start it recovers expired
    /// running jobs; it then claims the next queued job while a concurrency slot is free and processes each
    /// claimed job in its own task. Cancelling <paramref name="stoppingToken"/> cancels in-flight attempts
    /// (killing child processes through their tokens) and shortens their leases so a restart recovers them
    /// immediately; the method returns after all in-flight attempts have stopped.
    /// </summary>
    public async Task RunAsync(CancellationToken stoppingToken = default)
    {
        if (Interlocked.Exchange(ref _running, 1) != 0)
        {
            throw new InvalidOperationException("The worker is already running.");
        }

        try
        {
            await RecoverExpiredAtStartupAsync(stoppingToken).ConfigureAwait(false);

            var inFlight = new List<Task>();
            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    await _slots.WaitAsync(stoppingToken).ConfigureAwait(false);

                    OcrJob? job;
                    try
                    {
                        job = await _store.ClaimNextAsync(_options.WorkerId, _options.LeaseDuration, stoppingToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        _slots.Release();
                        break;
                    }
                    catch (Exception)
                    {
                        // Store error while claiming: back off for one poll interval and retry; never crash the loop.
                        _slots.Release();
                        await Task.Delay(_options.PollInterval, _clock, stoppingToken).ConfigureAwait(false);
                        continue;
                    }

                    if (job is null)
                    {
                        _slots.Release();
                        await Task.Delay(_options.PollInterval, _clock, stoppingToken).ConfigureAwait(false);
                        continue;
                    }

                    inFlight.RemoveAll(static task => task.IsCompleted);
                    inFlight.Add(ProcessClaimedJobAsync(job, stoppingToken));
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Normal shutdown: fall through to wait for in-flight attempts.
            }
            finally
            {
                await Task.WhenAll(inFlight).ConfigureAwait(false);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
        }
    }

    private async Task RecoverExpiredAtStartupAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _store.RequeueExpiredAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Cancelled before startup recovery completed: the loop below exits without claiming anything.
        }
        catch (Exception)
        {
            // Store unavailable at startup: the claim loop keeps retrying after PollInterval.
        }
    }

    private async Task ProcessClaimedJobAsync(OcrJob job, CancellationToken stoppingToken)
    {
        try
        {
            if (_inputStaging is not null)
            {
                // OCR-18 worker input claim gate: never invoke the processor/pipeline on missing or corrupt
                // staged input, and never fabricate readings. Fail closed to a terminal permanent decode
                // failure and remove any corrupt bytes; valid bytes stay until terminal completion/failure.
                JobInputState inputState;
                try
                {
                    inputState = await _inputStaging.ValidateAsync(job, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    inputState = JobInputState.Corrupt;
                }

                if (inputState != JobInputState.Valid)
                {
                    await FailQuietlyAsync(job, FailureClasses.DecodeFailed).ConfigureAwait(false);
                    DeleteStagedInputQuietly(job);
                    return;
                }
            }

            using var timeoutCts = new CancellationTokenSource(_options.JobTimeout, _clock);
            using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timeoutCts.Token);

            var lease = new LeaseState();
            using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(jobCts.Token);
            var heartbeatTask = HeartbeatLoopAsync(job, heartbeatCts.Token, jobCts, lease);

            JobExecutionOutcome? outcome = null;
            var handlerFailed = false;
            try
            {
                outcome = await _processJob(job, jobCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (jobCts.IsCancellationRequested)
            {
                // Timeout or shutdown cancellation: classified below.
            }
            catch (Exception)
            {
                handlerFailed = true;
            }

            heartbeatCts.Cancel();
            await IgnoreErrorsAsync(heartbeatTask).ConfigureAwait(false);

            if (stoppingToken.IsCancellationRequested)
            {
                // Shutdown cancellation is not a job failure: leave the job running and shorten its lease to
                // the minimum positive duration so the next worker/restart recovers it immediately.
                await ReleaseLeaseForRecoveryAsync(job).ConfigureAwait(false);
                return;
            }

            if (lease.Lost)
            {
                // The lease was lost while processing: another claim owns (or will own) the job. Never commit.
                return;
            }

            if (timeoutCts.IsCancellationRequested)
            {
                outcome = JobExecutionOutcome.Failed(FailureClasses.ToolTimeout);
            }
            else if (handlerFailed || outcome is null)
            {
                outcome = JobExecutionOutcome.Failed(FailureClasses.Internal);
            }

            if (outcome.Succeeded)
            {
                if (await CompleteQuietlyAsync(job).ConfigureAwait(false))
                {
                    DeleteStagedInputQuietly(job);
                }

                return;
            }

            var failureClass = outcome.FailureClass!;
            if (_retryPolicy.ShouldRetry(failureClass, job.Attempts))
            {
                var backoff = _retryPolicy.GetBackoff(job.Attempts);
                await ScheduleRetryAsync(job, backoff).ConfigureAwait(false);
            }
            else
            {
                if (await FailQuietlyAsync(job, failureClass).ConfigureAwait(false))
                {
                    DeleteStagedInputQuietly(job);
                }
            }
        }
        catch (Exception)
        {
            // A job-level failure must never terminate the worker loop or block other jobs.
        }
        finally
        {
            _slots.Release();
        }
    }

    private async Task HeartbeatLoopAsync(
        OcrJob job,
        CancellationToken heartbeatToken,
        CancellationTokenSource jobCts,
        LeaseState lease)
    {
        while (!heartbeatToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_options.HeartbeatInterval, _clock, heartbeatToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                await _store.HeartbeatAsync(job.JobId, _options.WorkerId, _options.LeaseDuration, heartbeatToken).ConfigureAwait(false);
            }
            catch (JobTransitionException)
            {
                lease.Lost = true;
                CancelQuietly(jobCts);
                return;
            }
            catch (JobNotFoundException)
            {
                lease.Lost = true;
                CancelQuietly(jobCts);
                return;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                // Transient store error: retry at the next heartbeat interval (the lease remains valid until expiry).
            }
        }
    }

    private async Task<bool> CompleteQuietlyAsync(OcrJob job)
    {
        try
        {
            await _store.CompleteAsync(job.JobId, _options.WorkerId, CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (Exception)
        {
            // Lease lost/expired or store error: never mutate terminal state outside the store's guarded transition.
            return false;
        }
    }

    private async Task<bool> FailQuietlyAsync(OcrJob job, string failureClass)
    {
        try
        {
            await _store.FailAsync(job.JobId, _options.WorkerId, failureClass, CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch (Exception)
        {
            // Lease lost/expired or store error: the job is recovered by lease expiry instead.
            return false;
        }
    }

    // OCR-18 deletion hook: valid staged input is removed only after the durable terminal transition
    // (succeeded/failed, including terminal timeout exhaustion), never on a retryable/requeued attempt
    // where the bytes are still required. Request cancellation during upload deletes its temporary file
    // in JobInputStaging.StoreAsync; startup sweep removes any files left by a crash.
    private void DeleteStagedInputQuietly(OcrJob job)
    {
        if (_inputStaging is null)
        {
            return;
        }

        try
        {
            _inputStaging.TryDeleteInput(job.JobId);
        }
        catch (Exception)
        {
            // Startup orphan sweep retries terminal/missing cleanup; never crash the worker loop.
        }
    }

    private async Task ScheduleRetryAsync(OcrJob job, TimeSpan backoff)
    {
        try
        {
            // Shorten the lease so it expires exactly when the backoff elapses; the next ClaimNextAsync then
            // requeues the expired job and claims it as the next attempt (attempts + 1, started_at preserved).
            await _store.HeartbeatAsync(job.JobId, _options.WorkerId, backoff, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Lease already expired/lost: the claim loop recovers the job by expiry (retry without extra delay).
        }
    }

    private async Task ReleaseLeaseForRecoveryAsync(OcrJob job)
    {
        try
        {
            await _store.HeartbeatAsync(job.JobId, _options.WorkerId, ReleaseLeaseDuration, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Lease already expired/lost: the job is recovered by expiry as usual.
        }
    }

    private async Task<bool> IdempotencyKeyExistsAsync(string idempotencyKey, CancellationToken cancellationToken)
    {
        await using var connection = _connectionFactory();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = IdempotencyKeyExistsSql;
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@idempotencyKey";
        parameter.Value = idempotencyKey;
        command.Parameters.Add(parameter);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is not null && result is not DBNull;
    }

    private static WorkerEnqueueResult MapEnqueueResult(EnqueueResult result) => result.Status switch
    {
        EnqueueStatus.Created => new WorkerEnqueueResult(WorkerEnqueueStatus.Created, result.Job),
        EnqueueStatus.Duplicate => new WorkerEnqueueResult(WorkerEnqueueStatus.Duplicate, result.Job),
        EnqueueStatus.Conflict => new WorkerEnqueueResult(WorkerEnqueueStatus.Conflict, result.Job),
        _ => throw new InvalidOperationException("Unexpected enqueue status."),
    };

    private static async Task IgnoreErrorsAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Heartbeat failures are contained; lease loss is tracked through LeaseState.
        }
    }

    private static void CancelQuietly(CancellationTokenSource source)
    {
        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The attempt already finished and disposed its token source.
        }
        catch (AggregateException)
        {
            // Cancellation callbacks failing must not tear down the heartbeat loop.
        }
    }

    private static void ValidateOptions(OcrWorkerOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.WorkerId))
        {
            throw new ArgumentException("WorkerId: required", nameof(options));
        }

        if (options.MaxConcurrency < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxConcurrency: must be 1 or greater");
        }

        if (options.JobTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "JobTimeout: must be positive");
        }

        if (options.LeaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "LeaseDuration: must be positive");
        }

        if (options.HeartbeatInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "HeartbeatInterval: must be positive");
        }

        if (options.HeartbeatInterval >= options.LeaseDuration)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "HeartbeatInterval: must be less than LeaseDuration");
        }

        if (options.PollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "PollInterval: must be positive");
        }

        if (options.CanAcceptQueueDepth is null)
        {
            throw new ArgumentException("CanAcceptQueueDepth: required", nameof(options));
        }

        if (options.RetryPolicy is null)
        {
            throw new ArgumentException("RetryPolicy: required", nameof(options));
        }
    }

    private sealed class LeaseState
    {
        public volatile bool Lost;
    }
}