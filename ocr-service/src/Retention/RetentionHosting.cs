using System.Data.Common;

namespace GoldSettle.Ocr.Retention;

/// <summary>
/// Host-agnostic daily scheduler for the existing <see cref="RetentionCleanupJob"/> (OCR-14A).
///
/// <para><b>Schedule:</b> the loop waits for <see cref="RetentionSchedule.NextDailyRunUtc(DateTimeOffset)"/>
/// (next 00:00 UTC strictly after the injected clock's current instant) and then invokes
/// <see cref="RetentionCleanupJob.RunAsync"/>. After a run completes it recomputes the next UTC daily boundary.
/// The loop uses the injected <see cref="TimeProvider"/> for both the schedule instant and the wait, so a test
/// harness can supply a deterministic clock through DI without any production clock override.</para>
///
/// <para><b>Policy unchanged:</b> this type adds no configuration to the job itself — the explicit actor,
/// batch size and bounded retries come from <see cref="RetentionCleanupOptions"/> and the fixed 30-day
/// derived-only policy, idempotency and ledger/fail-closed SQL remain in <see cref="RetentionCleanupJob"/>.
/// Connections are created through the injected <see cref="Func{DbConnection}"/>; no GoldSettle schema or
/// database is referenced here.</para>
///
/// <para><b>Fail closed:</b> if the cleanup pass throws (for example because the store is unavailable and the
/// ledger row cannot be written before deletion), the scheduler does not delete anything, stays alive and
/// retries at the next daily UTC boundary. Cancellation stops the wait/run cleanly.</para>
/// </summary>
public sealed class RetentionHosting
{
    private readonly RetentionCleanupJob _job;
    private readonly TimeProvider _clock;

    public RetentionHosting(Func<DbConnection> connectionFactory, RetentionCleanupOptions options, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(connectionFactory);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        _job = new RetentionCleanupJob(connectionFactory, options, clock);
    }

    /// <summary>
    /// Runs the daily loop until <paramref name="stoppingToken"/> is cancelled. The first run is scheduled at the
    /// next 00:00 UTC strictly after the clock's current instant; each invocation executes the existing
    /// idempotent <see cref="RetentionCleanupJob.RunAsync"/> at the current clock instant.
    /// </summary>
    public async Task RunAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var nextRunUtc = RetentionSchedule.NextDailyRunUtc(_clock.GetUtcNow());
            if (!await WaitUntilAsync(nextRunUtc, stoppingToken).ConfigureAwait(false))
            {
                return;
            }

            if (stoppingToken.IsCancellationRequested)
            {
                return;
            }

            try
            {
                await _job.RunAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                // Fail closed: the cleanup job writes its ledger row before any deletion and throws only when the
                // ledger itself cannot be written (example: store outage), so zero rows were deleted. Stay alive and
                // try again at the next daily boundary; no logs or raw error details are emitted here.
            }
        }
    }

    private async Task<bool> WaitUntilAsync(DateTimeOffset dueAtUtc, CancellationToken stoppingToken)
    {
        while (true)
        {
            if (stoppingToken.IsCancellationRequested)
            {
                return false;
            }

            var delay = dueAtUtc - _clock.GetUtcNow();
            if (delay <= TimeSpan.Zero)
            {
                return true;
            }

            try
            {
                await Task.Delay(delay, _clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return false;
            }
        }
    }
}