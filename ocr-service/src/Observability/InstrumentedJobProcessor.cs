using System.Diagnostics;
using GoldSettle.Ocr.Jobs;

namespace GoldSettle.Ocr.Observability;

/// <summary>Sanitized processor exception representing a child tool crash (maps to contract class tool-crash).</summary>
public sealed class ToolCrashException : Exception
{
    public ToolCrashException()
        : base("tool process crashed")
    {
    }
}

/// <summary>Sanitized processor exception representing an unavailable model (maps to model-unavailable).</summary>
public sealed class ModelUnavailableException : Exception
{
    public ModelUnavailableException()
        : base("model unavailable")
    {
    }
}

/// <summary>Maps processor exceptions to the frozen contract failure classes without retaining raw messages.</summary>
public static class FailureClassifier
{
    public static string FromException(Exception exception)
    {
        if (exception is null)
        {
            throw new ArgumentNullException(nameof(exception));
        }

        return exception switch
        {
            ToolCrashException => FailureClasses.ToolCrash,
            ModelUnavailableException => FailureClasses.ModelUnavailable,
            TimeoutException => FailureClasses.ToolTimeout,
            _ => FailureClasses.Internal,
        };
    }
}

/// <summary>
/// Resilience and observability decorator around an <see cref="JobProcessor"/>. It isolates a job attempt's
/// tool crash / model unavailability / unexpected exceptions into bounded contract failure outcomes, rethrows
/// cancellation so the worker can apply timeout/shutdown recovery, records PII-free attempt metrics and safe
/// log events, and optionally maps terminal outcomes to a PII-free <see cref="ReadingObservation"/> sample.
///
/// Host/worker wiring is intentionally external: callers pass <see cref="CreateDelegate"/> to the worker, so
/// this project owns no Host or Jobs source changes.
/// </summary>
public sealed class InstrumentedJobProcessor
{
    private readonly JobProcessor _inner;
    private readonly OcrMetricsCollector _metrics;
    private readonly RetryPolicy _retryPolicy;
    private readonly SafeOperationalLog? _log;
    private readonly Func<OcrJob, JobExecutionOutcome, ReadingObservation?>? _readingObservationFactory;

    public InstrumentedJobProcessor(
        JobProcessor inner,
        OcrMetricsCollector metrics,
        RetryPolicy retryPolicy,
        SafeOperationalLog? log = null,
        Func<OcrJob, JobExecutionOutcome, ReadingObservation?>? readingObservationFactory = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        _retryPolicy = retryPolicy ?? throw new ArgumentNullException(nameof(retryPolicy));
        _log = log;
        _readingObservationFactory = readingObservationFactory;
    }

    /// <summary>Delegate compatible with <see cref="JobProcessor"/> for <see cref="OcrWorker"/> construction.</summary>
    public JobProcessor CreateDelegate() => ProcessAsync;

    private async Task<JobExecutionOutcome> ProcessAsync(OcrJob job, CancellationToken cancellationToken)
    {
        if (job is null)
        {
            throw new ArgumentNullException(nameof(job));
        }

        var queueWait = job.StartedAt is { } started ? started - job.CreatedAt : TimeSpan.Zero;
        if (queueWait < TimeSpan.Zero)
        {
            queueWait = TimeSpan.Zero;
        }

        var stopwatch = Stopwatch.StartNew();
        JobExecutionOutcome? outcome;
        try
        {
            outcome = await _inner(job, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            _metrics.RecordJobCancelled(stopwatch.Elapsed);
            _log?.Record(SafeEventKind.JobCancelled, durationMs: stopwatch.Elapsed.TotalMilliseconds);
            throw;
        }
        catch (Exception exception)
        {
            stopwatch.Stop();
            outcome = JobExecutionOutcome.Failed(FailureClassifier.FromException(exception));
        }

        stopwatch.Stop();
        var duration = stopwatch.Elapsed;
        if (outcome is null)
        {
            outcome = JobExecutionOutcome.Failed(FailureClasses.Internal);
        }

        if (outcome.Succeeded)
        {
            _metrics.RecordJobSucceeded(queueWait, duration);
            RecordReading(job, outcome);
            return outcome;
        }

        var failureClass = outcome.FailureClass;
        if (failureClass is null || !FailureClasses.IsValid(failureClass))
        {
            failureClass = FailureClasses.Internal;
        }

        var willRetry = _retryPolicy.ShouldRetry(failureClass, job.Attempts);
        _metrics.RecordJobFailed(failureClass, queueWait, duration, willRetry);
        if (willRetry)
        {
            _log?.Record(SafeEventKind.JobRetried, failureClass: failureClass, durationMs: duration.TotalMilliseconds);
        }
        else
        {
            _log?.Record(SafeEventKind.JobFailed, failureClass: failureClass, durationMs: duration.TotalMilliseconds);
            RecordReading(job, outcome);
        }

        return outcome;
    }

    private void RecordReading(OcrJob job, JobExecutionOutcome outcome)
    {
        if (_readingObservationFactory is null)
        {
            return;
        }

        var observation = _readingObservationFactory(job, outcome);
        if (observation is not null)
        {
            _metrics.RecordReading(observation);
        }
    }
}