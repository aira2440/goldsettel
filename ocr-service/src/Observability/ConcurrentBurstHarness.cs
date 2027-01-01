using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace GoldSettle.Ocr.Observability;

/// <summary>Cold or warm phase label for a burst measurement.</summary>
public enum BurstPhase
{
    Cold,
    Warm,
}

/// <summary>Inputs for one real concurrent burst run. These are measurement inputs, not policy thresholds.</summary>
public sealed record BurstPlan(BurstPhase Phase, int JobCount, TimeSpan PollInterval, TimeSpan DrainTimeout);

/// <summary>Disposition of one submitted burst job (fixed vocabulary; no job identifiers).</summary>
public enum BurstSubmitDisposition
{
    Created,
    Duplicate,
    Backpressured,
    Conflict,
    Failed,
}

/// <summary>Pending queue snapshot source supplied by the caller (e.g. the real OCR store query).</summary>
public sealed record BurstQueueSample(long PendingDepth, TimeSpan? OldestJobAge);

/// <summary>
/// Aggregate-only burst report. It contains counters, gauges, quantiles with denominators and rates only —
/// never job ids, attachment ids, digests, association ids, paths, keys or exception messages.
/// </summary>
public sealed record BurstReport(
    BurstPhase Phase,
    int JobCount,
    long Submitted,
    long Admitted,
    long Backpressured,
    long Duplicate,
    long Conflict,
    long SubmissionFailed,
    long Succeeded,
    long Failed,
    long Retried,
    long Cancelled,
    long BackpressuredOutcomes,
    long ReadingsTotal,
    long SecondPassTotal,
    long ReviewRequiredTotal,
    long AutoApprovalEligibleTotal,
    double SecondPassRate,
    double ReviewRate,
    double AutoApprovalEligibleRate,
    long QueueDepthPeak,
    double? JobAgeP50Ms,
    double? JobAgeP95Ms,
    double? JobAgeMaxMs,
    long JobAgeP95N,
    double? QueueWaitP50Ms,
    double? QueueWaitP95Ms,
    double? QueueWaitMaxMs,
    long QueueWaitP95N,
    double? ReadDurationP50Ms,
    double? ReadDurationP95Ms,
    double? ReadDurationMaxMs,
    long ReadDurationP95N,
    IReadOnlyDictionary<string, long> FailureClasses,
    IReadOnlyDictionary<string, long> ReadingOutcomes,
    IReadOnlyDictionary<string, long> UnavailableComponents,
    double? FirstCompletionMs,
    double WallClockElapsedMs,
    double ThroughputJobsPerSecond)
{
    public string ToJson(bool indented = true)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = indented }))
        {
            writer.WriteStartObject();
            writer.WriteString("phase", PhaseLabel(Phase));
            writer.WriteNumber("jobCount", JobCount);
            writer.WriteNumber("submitted", Submitted);
            writer.WriteNumber("admitted", Admitted);
            writer.WriteNumber("backpressured", Backpressured);
            writer.WriteNumber("duplicate", Duplicate);
            writer.WriteNumber("conflict", Conflict);
            writer.WriteNumber("submissionFailed", SubmissionFailed);
            writer.WriteNumber("succeeded", Succeeded);
            writer.WriteNumber("failed", Failed);
            writer.WriteNumber("retried", Retried);
            writer.WriteNumber("cancelled", Cancelled);
            writer.WriteNumber("backpressuredOutcomes", BackpressuredOutcomes);
            writer.WriteNumber("readingsTotal", ReadingsTotal);
            writer.WriteNumber("secondPassTotal", SecondPassTotal);
            writer.WriteNumber("reviewRequiredTotal", ReviewRequiredTotal);
            writer.WriteNumber("autoApprovalEligibleTotal", AutoApprovalEligibleTotal);
            WriteNullableNumber(writer, "secondPassRate", SecondPassRate);
            WriteNullableNumber(writer, "reviewRate", ReviewRate);
            WriteNullableNumber(writer, "autoApprovalEligibleRate", AutoApprovalEligibleRate);
            writer.WriteNumber("queueDepthPeak", QueueDepthPeak);
            WriteNullableNumber(writer, "jobAgeP50Ms", JobAgeP50Ms);
            WriteNullableNumber(writer, "jobAgeP95Ms", JobAgeP95Ms);
            WriteNullableNumber(writer, "jobAgeMaxMs", JobAgeMaxMs);
            writer.WriteNumber("jobAgeP95N", JobAgeP95N);
            WriteNullableNumber(writer, "queueWaitP50Ms", QueueWaitP50Ms);
            WriteNullableNumber(writer, "queueWaitP95Ms", QueueWaitP95Ms);
            WriteNullableNumber(writer, "queueWaitMaxMs", QueueWaitMaxMs);
            writer.WriteNumber("queueWaitP95N", QueueWaitP95N);
            WriteNullableNumber(writer, "readDurationP50Ms", ReadDurationP50Ms);
            WriteNullableNumber(writer, "readDurationP95Ms", ReadDurationP95Ms);
            WriteNullableNumber(writer, "readDurationMaxMs", ReadDurationMaxMs);
            writer.WriteNumber("readDurationP95N", ReadDurationP95N);
            WriteMap(writer, "failureClasses", FailureClasses);
            WriteMap(writer, "readingOutcomes", ReadingOutcomes);
            WriteMap(writer, "unavailableComponents", UnavailableComponents);
            WriteNullableNumber(writer, "firstCompletionMs", FirstCompletionMs);
            WriteNullableNumber(writer, "wallClockElapsedMs", WallClockElapsedMs);
            WriteNullableNumber(writer, "throughputJobsPerSecond", ThroughputJobsPerSecond);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public void WriteJsonFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("path: required", nameof(path));
        }

        File.WriteAllText(path, ToJson());
    }

    private static string PhaseLabel(BurstPhase phase) => phase switch
    {
        BurstPhase.Cold => "cold",
        BurstPhase.Warm => "warm",
        _ => throw new ArgumentOutOfRangeException(nameof(phase), "phase: unsupported burst phase"),
    };

    private static void WriteNullableNumber(Utf8JsonWriter writer, string name, double? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
            return;
        }

        writer.WriteNumber(name, Math.Round(value.Value, 3));
    }

    private static void WriteMap(Utf8JsonWriter writer, string name, IReadOnlyDictionary<string, long> values)
    {
        writer.WriteStartObject(name);
        foreach (var entry in values.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            writer.WriteNumber(entry.Key, entry.Value);
        }

        writer.WriteEndObject();
    }
}

/// <summary>
/// Concurrent burst measurement harness for the OCR queue. Submits the plan's jobs concurrently, samples the
/// real queue depth/job age through caller-supplied probes, drains until the admitted jobs are terminal, and
/// produces an aggregate-only <see cref="BurstReport"/> from the PII-free metrics collector. No fixed
/// latency/throughput threshold is encoded: reports are measurements only (targets remain evaluation inputs).
/// </summary>
public sealed class ConcurrentBurstHarness
{
    private readonly OcrMetricsCollector _metrics;
    private readonly SafeOperationalLog? _log;

    public ConcurrentBurstHarness(OcrMetricsCollector metrics, SafeOperationalLog? log = null)
    {
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        _log = log;
    }

    public async Task<BurstReport> RunAsync(
        BurstPlan plan,
        Func<int, CancellationToken, Task<BurstSubmitDisposition>> submitAsync,
        Func<CancellationToken, Task<BurstQueueSample>> sampleQueueAsync,
        Func<CancellationToken, Task<long>> countTerminalAsync,
        CancellationToken cancellationToken = default)
    {
        if (plan is null)
        {
            throw new ArgumentNullException(nameof(plan));
        }

        if (!Enum.IsDefined(plan.Phase))
        {
            throw new ArgumentException("phase: unsupported burst phase", nameof(plan));
        }

        if (plan.JobCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(plan), "JobCount must be one or greater");
        }

        if (plan.PollInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(plan), "PollInterval must be positive");
        }

        if (plan.DrainTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(plan), "DrainTimeout must be positive");
        }

        if (submitAsync is null)
        {
            throw new ArgumentNullException(nameof(submitAsync));
        }

        if (sampleQueueAsync is null)
        {
            throw new ArgumentNullException(nameof(sampleQueueAsync));
        }

        if (countTerminalAsync is null)
        {
            throw new ArgumentNullException(nameof(countTerminalAsync));
        }

        var state = new MonitorState { Metrics = _metrics };
        var stopwatch = Stopwatch.StartNew();
        using var monitorStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var monitorTask = MonitorAsync(plan, sampleQueueAsync, countTerminalAsync, state, stopwatch, monitorStop.Token);

        long submitted = 0;
        long admitted = 0;
        long backpressured = 0;
        long duplicate = 0;
        long conflict = 0;
        long submissionFailed = 0;
        try
        {
            var submitTasks = Enumerable.Range(0, plan.JobCount).Select(index => SubmitOneAsync(index)).ToArray();
            await Task.WhenAll(submitTasks).ConfigureAwait(false);

            var deadline = DateTime.UtcNow + plan.DrainTimeout;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var terminal = await countTerminalAsync(cancellationToken).ConfigureAwait(false);
                if (terminal > 0)
                {
                    MarkFirstCompletion(state, stopwatch);
                }

                if (terminal >= admitted)
                {
                    break;
                }

                if (DateTime.UtcNow >= deadline)
                {
                    throw new TimeoutException("burst drain timed out");
                }

                await Task.Delay(plan.PollInterval, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            monitorStop.Cancel();
            try
            {
                await monitorTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Normal monitor stop.
            }
        }

        if (state.Error is not null)
        {
            throw new InvalidOperationException("burst queue monitor failed");
        }

        var finalSample = await sampleQueueAsync(cancellationToken).ConfigureAwait(false);
        _metrics.SetQueueDepth(finalSample.PendingDepth);
        if (finalSample.OldestJobAge is { } finalAge && finalAge >= TimeSpan.Zero)
        {
            _metrics.RecordJobAge(finalAge);
        }

        stopwatch.Stop();
        var snapshot = _metrics.Snapshot();
        var elapsedSeconds = stopwatch.Elapsed.TotalSeconds;
        var firstCompletionMs = state.FirstCompletionTicks >= 0
            ? state.FirstCompletionTicks * 1000d / Stopwatch.Frequency
            : (double?)null;
        var throughput = elapsedSeconds > 0 && admitted > 0 ? admitted / elapsedSeconds : 0d;

        return new BurstReport(
            plan.Phase,
            plan.JobCount,
            submitted,
            admitted,
            backpressured,
            duplicate,
            conflict,
            submissionFailed,
            GetOutcome(snapshot, JobOutcomeKind.Succeeded),
            GetOutcome(snapshot, JobOutcomeKind.Failed),
            GetOutcome(snapshot, JobOutcomeKind.Retried),
            GetOutcome(snapshot, JobOutcomeKind.Cancelled),
            GetOutcome(snapshot, JobOutcomeKind.Backpressured),
            snapshot.ReadingsTotal,
            snapshot.SecondPassTotal,
            snapshot.ReviewRequiredTotal,
            snapshot.AutoApprovalEligibleTotal,
            snapshot.SecondPassRate,
            snapshot.ReviewRate,
            snapshot.AutoApprovalEligibleRate,
            snapshot.QueueDepthPeak,
            ToMilliseconds(snapshot.JobAgeSeconds.P50Seconds),
            ToMilliseconds(snapshot.JobAgeSeconds.P95Seconds),
            ToMilliseconds(snapshot.JobAgeSeconds.MaxSeconds),
            snapshot.JobAgeSeconds.QuantileN,
            ToMilliseconds(snapshot.QueueWaitSeconds.P50Seconds),
            ToMilliseconds(snapshot.QueueWaitSeconds.P95Seconds),
            ToMilliseconds(snapshot.QueueWaitSeconds.MaxSeconds),
            snapshot.QueueWaitSeconds.QuantileN,
            ToMilliseconds(snapshot.ReadDurationSeconds.P50Seconds),
            ToMilliseconds(snapshot.ReadDurationSeconds.P95Seconds),
            ToMilliseconds(snapshot.ReadDurationSeconds.MaxSeconds),
            snapshot.ReadDurationSeconds.QuantileN,
            snapshot.FailureClasses,
            snapshot.ReadingOutcomes,
            snapshot.UnavailableComponents,
            firstCompletionMs,
            stopwatch.Elapsed.TotalMilliseconds,
            throughput);

        async Task SubmitOneAsync(int index)
        {
            Interlocked.Increment(ref submitted);
            BurstSubmitDisposition disposition;
            try
            {
                disposition = await submitAsync(index, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                Interlocked.Increment(ref submissionFailed);
                return;
            }

            switch (disposition)
            {
                case BurstSubmitDisposition.Created:
                    Interlocked.Increment(ref admitted);
                    break;
                case BurstSubmitDisposition.Backpressured:
                    Interlocked.Increment(ref backpressured);
                    _metrics.RecordBackpressure();
                    _log?.Record(SafeEventKind.BackpressureRejected, count: 1);
                    break;
                case BurstSubmitDisposition.Duplicate:
                    Interlocked.Increment(ref duplicate);
                    break;
                case BurstSubmitDisposition.Conflict:
                    Interlocked.Increment(ref conflict);
                    break;
                default:
                    Interlocked.Increment(ref submissionFailed);
                    break;
            }
        }
    }

    private static async Task MonitorAsync(
        BurstPlan plan,
        Func<CancellationToken, Task<BurstQueueSample>> sampleQueueAsync,
        Func<CancellationToken, Task<long>> countTerminalAsync,
        MonitorState state,
        Stopwatch stopwatch,
        CancellationToken monitorToken)
    {
        try
        {
            while (!monitorToken.IsCancellationRequested)
            {
                var sample = await sampleQueueAsync(monitorToken).ConfigureAwait(false);
                var metrics = state.Metrics;
                if (metrics is not null)
                {
                    metrics.SetQueueDepth(sample.PendingDepth);
                    if (sample.OldestJobAge is { } age && age >= TimeSpan.Zero)
                    {
                        metrics.RecordJobAge(age);
                    }
                }

                var terminal = await countTerminalAsync(monitorToken).ConfigureAwait(false);
                if (terminal > 0)
                {
                    MarkFirstCompletion(state, stopwatch);
                }

                await Task.Delay(plan.PollInterval, monitorToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (monitorToken.IsCancellationRequested)
        {
            // Normal monitor stop.
        }
        catch (Exception exception)
        {
            lock (state.Gate)
            {
                state.Error = exception.GetType().Name;
            }
        }
    }

    private static void MarkFirstCompletion(MonitorState state, Stopwatch stopwatch)
    {
        if (Volatile.Read(ref state.FirstCompletionTicks) >= 0)
        {
            return;
        }

        Interlocked.CompareExchange(ref state.FirstCompletionTicks, stopwatch.ElapsedTicks, -1);
    }

    private static long GetOutcome(OcrMetricsSnapshot snapshot, JobOutcomeKind outcome) =>
        snapshot.JobOutcomes.TryGetValue(ObservabilityLabels.Label(outcome), out var value) ? value : 0L;

    private static double? ToMilliseconds(double? seconds) =>
        seconds is null ? null : seconds.Value * 1000d;

    private sealed class MonitorState
    {
        public readonly object Gate = new();
        public long FirstCompletionTicks = -1;
        public string? Error;
        public required OcrMetricsCollector Metrics { get; init; }
    }
}