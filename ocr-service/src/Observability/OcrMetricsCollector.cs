using System.Globalization;
using System.Text;
using GoldSettle.Ocr.Jobs;

namespace GoldSettle.Ocr.Observability;

/// <summary>Bounded summary of one observation window (quantiles computed over the retained samples).</summary>
public sealed record QuantileSnapshot(
    double? P50Seconds,
    double? P95Seconds,
    double? MaxSeconds,
    long QuantileN,
    long TotalCount,
    double SumSeconds);

/// <summary>Immutable PII-free snapshot of all OCR observability metrics.</summary>
public sealed record OcrMetricsSnapshot(
    bool IsReady,
    long QueueDepth,
    long QueueDepthPeak,
    IReadOnlyDictionary<string, long> DependencyReady,
    QuantileSnapshot JobAgeSeconds,
    QuantileSnapshot QueueWaitSeconds,
    QuantileSnapshot ReadDurationSeconds,
    IReadOnlyDictionary<string, long> JobOutcomes,
    IReadOnlyDictionary<string, long> FailureClasses,
    IReadOnlyDictionary<string, long> ReadingOutcomes,
    IReadOnlyDictionary<string, long> UnavailableComponents,
    long ReadingsTotal,
    long SecondPassTotal,
    long ReviewRequiredTotal,
    long AutoApprovalEligibleTotal,
    double SecondPassRate,
    double ReviewRate,
    double AutoApprovalEligibleRate,
    ModelLoadState ModelLoadState,
    long? PeakRssBytes,
    long? PeakVramBytes);

/// <summary>
/// PII-free counters/histograms for OCR-service observability. Every label is a fixed contract vocabulary value
/// (outcome, failure class, dependency, reason, model state); callers cannot supply raw job ids, attachment ids,
/// digests, association ids, file paths, exception messages or receipt values. Quantiles use nearest-rank over
/// a bounded observation window (capacity <see cref="WindowCapacity"/>) and report their denominator via
/// <see cref="QuantileSnapshot.QuantileN"/> (exposed as <c>*_quantile_n</c> in Prometheus text).
/// </summary>
public sealed class OcrMetricsCollector
{
    public const int WindowCapacity = 4096;

    private static readonly string[] OutcomeLabels = Enum.GetValues<JobOutcomeKind>()
        .Select(ObservabilityLabels.Label)
        .OrderBy(value => value, StringComparer.Ordinal)
        .ToArray();

    private static readonly string[] ReadingOutcomeLabels = Enum.GetValues<ReadingOutcome>()
        .Select(ObservabilityLabels.Label)
        .OrderBy(value => value, StringComparer.Ordinal)
        .ToArray();

    private static readonly string[] ComponentLabels = Enum.GetValues<UnavailableComponent>()
        .Select(ObservabilityLabels.Label)
        .OrderBy(value => value, StringComparer.Ordinal)
        .ToArray();

    private static readonly string[] DependencyLabels = Enum.GetValues<ReadinessDependency>()
        .Select(ObservabilityLabels.Label)
        .OrderBy(value => value, StringComparer.Ordinal)
        .ToArray();

    private static readonly string[] ModelStateLabels = Enum.GetValues<ModelLoadState>()
        .Select(ObservabilityLabels.Label)
        .OrderBy(value => value, StringComparer.Ordinal)
        .ToArray();

    private readonly object _gate = new();
    private readonly BoundedObservationWindow _jobAge = new(WindowCapacity);
    private readonly BoundedObservationWindow _queueWait = new(WindowCapacity);
    private readonly BoundedObservationWindow _readDuration = new(WindowCapacity);
    private readonly Dictionary<string, long> _dependencyReady = DependencyLabels.ToDictionary(label => label, _ => 0L, StringComparer.Ordinal);
    private readonly Dictionary<string, long> _jobOutcomes = OutcomeLabels.ToDictionary(label => label, _ => 0L, StringComparer.Ordinal);
    private readonly Dictionary<string, long> _failureClasses = FailureClasses.All.ToDictionary(label => label, _ => 0L, StringComparer.Ordinal);
    private readonly Dictionary<string, long> _readingOutcomes = ReadingOutcomeLabels.ToDictionary(label => label, _ => 0L, StringComparer.Ordinal);
    private readonly Dictionary<string, long> _unavailableComponents = ComponentLabels.ToDictionary(label => label, _ => 0L, StringComparer.Ordinal);
    private long _queueDepth;
    private long _queueDepthPeak;
    private long _readingsTotal;
    private long _secondPassTotal;
    private long _reviewRequiredTotal;
    private long _autoApprovalEligibleTotal;
    private bool _ready;
    private ModelLoadState _modelLoadState = ModelLoadState.Unloaded;
    private long? _peakRssBytes;
    private long? _peakVramBytes;

    /// <summary>Sets the current pending queue depth (queued + running) and updates the observed peak.</summary>
    public void SetQueueDepth(long depth)
    {
        if (depth < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(depth), "queue depth must be zero or positive");
        }

        lock (_gate)
        {
            _queueDepth = depth;
            if (depth > _queueDepthPeak)
            {
                _queueDepthPeak = depth;
            }
        }
    }

    /// <summary>Records the age of a pending job sample.</summary>
    public void RecordJobAge(TimeSpan age)
    {
        RequireNonNegative(age, nameof(age));
        lock (_gate)
        {
            _jobAge.Add(age);
        }
    }

    /// <summary>Records a terminal successful job attempt.</summary>
    public void RecordJobSucceeded(TimeSpan queueWait, TimeSpan readDuration)
    {
        RequireNonNegative(queueWait, nameof(queueWait));
        RequireNonNegative(readDuration, nameof(readDuration));
        lock (_gate)
        {
            _jobOutcomes[ObservabilityLabels.Label(JobOutcomeKind.Succeeded)]++;
            _queueWait.Add(queueWait);
            _readDuration.Add(readDuration);
        }
    }

    /// <summary>Records a failed job attempt; <paramref name="willRetry"/> selects retried vs terminal failed.</summary>
    public void RecordJobFailed(string failureClass, TimeSpan queueWait, TimeSpan readDuration, bool willRetry)
    {
        RequireFailureClass(failureClass);
        RequireNonNegative(queueWait, nameof(queueWait));
        RequireNonNegative(readDuration, nameof(readDuration));
        lock (_gate)
        {
            _failureClasses[failureClass]++;
            _jobOutcomes[ObservabilityLabels.Label(willRetry ? JobOutcomeKind.Retried : JobOutcomeKind.Failed)]++;
            _queueWait.Add(queueWait);
            _readDuration.Add(readDuration);
        }
    }

    /// <summary>Records a job attempt cancelled by service shutdown or timeout before producing a terminal outcome.</summary>
    public void RecordJobCancelled(TimeSpan readDuration)
    {
        RequireNonNegative(readDuration, nameof(readDuration));
        lock (_gate)
        {
            _jobOutcomes[ObservabilityLabels.Label(JobOutcomeKind.Cancelled)]++;
            _readDuration.Add(readDuration);
        }
    }

    /// <summary>Records a bounded-queue backpressure rejection (no job row written or dropped).</summary>
    public void RecordBackpressure()
    {
        lock (_gate)
        {
            _jobOutcomes[ObservabilityLabels.Label(JobOutcomeKind.Backpressured)]++;
        }
    }

    /// <summary>Records one terminal reading observation sample (outcome, second pass, review and eligibility flags).</summary>
    public void RecordReading(ReadingObservation observation)
    {
        if (observation is null)
        {
            throw new ArgumentNullException(nameof(observation));
        }

        if (!Enum.IsDefined(observation.Outcome))
        {
            throw new ArgumentException("outcome: unsupported reading outcome", nameof(observation));
        }

        if (observation.FailureClass is not null)
        {
            RequireFailureClass(observation.FailureClass);
        }

        var outcomeLabel = ObservabilityLabels.Label(observation.Outcome);
        lock (_gate)
        {
            _readingOutcomes[outcomeLabel]++;
            _readingsTotal++;
            if (observation.SecondPassUsed)
            {
                _secondPassTotal++;
            }

            if (observation.ReviewRequired)
            {
                _reviewRequiredTotal++;
            }

            if (observation.AutoApprovalEligible)
            {
                _autoApprovalEligibleTotal++;
            }

            if (observation.Unavailable is not null)
            {
                foreach (var component in observation.Unavailable)
                {
                    if (!Enum.IsDefined(component))
                    {
                        throw new ArgumentException("unavailable: unsupported component", nameof(observation));
                    }

                    _unavailableComponents[ObservabilityLabels.Label(component)]++;
                }
            }
        }
    }

    /// <summary>Updates the readiness gauge for one dependency and the overall readiness gauge.</summary>
    public void RecordDependencyReadiness(ReadinessDependency dependency, bool isReady, ReadinessReason reason)
    {
        if (!Enum.IsDefined(dependency))
        {
            throw new ArgumentOutOfRangeException(nameof(dependency), "dependency: unsupported readiness dependency");
        }

        if (!Enum.IsDefined(reason))
        {
            throw new ArgumentOutOfRangeException(nameof(reason), "reason: unsupported readiness reason");
        }

        if (isReady != (reason == ReadinessReason.Ready))
        {
            throw new ArgumentException("reason: readiness reason must match readiness state", nameof(reason));
        }

        lock (_gate)
        {
            _dependencyReady[ObservabilityLabels.Label(dependency)] = isReady ? 1 : 0;
        }
    }

    public void SetReady(bool ready)
    {
        lock (_gate)
        {
            _ready = ready;
        }
    }

    public void SetModelLoadState(ModelLoadState state)
    {
        if (!Enum.IsDefined(state))
        {
            throw new ArgumentOutOfRangeException(nameof(state), "state: unsupported model load state");
        }

        lock (_gate)
        {
            _modelLoadState = state;
        }
    }

    /// <summary>Records measured resource peaks; only non-null measured values are rendered (no fabricated values).</summary>
    public void SetPeakResources(long? peakRssBytes, long? peakVramBytes = null)
    {
        if (peakRssBytes is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(peakRssBytes), "peakRssBytes must be zero or positive");
        }

        if (peakVramBytes is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(peakVramBytes), "peakVramBytes must be zero or positive");
        }

        lock (_gate)
        {
            if (peakRssBytes is not null)
            {
                _peakRssBytes = peakRssBytes;
            }

            if (peakVramBytes is not null)
            {
                _peakVramBytes = peakVramBytes;
            }
        }
    }

    /// <summary>Returns a consistent immutable snapshot of all counters, gauges and quantiles.</summary>
    public OcrMetricsSnapshot Snapshot()
    {
        lock (_gate)
        {
            var readingOutcomes = CopySorted(_readingOutcomes);
            var jobOutcomes = CopySorted(_jobOutcomes);
            var failureClasses = CopySorted(_failureClasses);
            var unavailableComponents = CopySorted(_unavailableComponents);
            var dependencyReady = CopySorted(_dependencyReady);
            var secondPassRate = _readingsTotal == 0 ? 0d : (double)_secondPassTotal / _readingsTotal;
            var reviewRate = _readingsTotal == 0 ? 0d : (double)_reviewRequiredTotal / _readingsTotal;
            var eligibleRate = _readingsTotal == 0 ? 0d : (double)_autoApprovalEligibleTotal / _readingsTotal;
            return new OcrMetricsSnapshot(
                _ready,
                _queueDepth,
                _queueDepthPeak,
                dependencyReady,
                _jobAge.Snapshot(),
                _queueWait.Snapshot(),
                _readDuration.Snapshot(),
                jobOutcomes,
                failureClasses,
                readingOutcomes,
                unavailableComponents,
                _readingsTotal,
                _secondPassTotal,
                _reviewRequiredTotal,
                _autoApprovalEligibleTotal,
                secondPassRate,
                reviewRate,
                eligibleRate,
                _modelLoadState,
                _peakRssBytes,
                _peakVramBytes);
        }
    }

    /// <summary>Renders Prometheus text format containing only fixed label values and numeric observations.</summary>
    public string Render()
    {
        var snapshot = Snapshot();
        var builder = new StringBuilder();
        AppendGauge(builder, "goldsettle_ocr_ready", "Current OCR readiness state across required dependencies (1 ready, 0 not ready).", snapshot.IsReady ? 1 : 0);
        AppendGauge(builder, "goldsettle_ocr_queue_depth", "Current pending OCR queue depth (queued plus running).", snapshot.QueueDepth);
        AppendGauge(builder, "goldsettle_ocr_queue_depth_peak", "Maximum observed pending OCR queue depth.", snapshot.QueueDepthPeak);

        builder.Append("# HELP goldsettle_ocr_dependency_ready Dependency readiness by fixed dependency name (1 ready, 0 not ready).\n");
        builder.Append("# TYPE goldsettle_ocr_dependency_ready gauge\n");
        foreach (var entry in snapshot.DependencyReady)
        {
            builder.Append("goldsettle_ocr_dependency_ready{dependency=\"")
                .Append(entry.Key)
                .Append("\"} ")
                .Append(entry.Value.ToString(CultureInfo.InvariantCulture))
                .Append('\n');
        }

        AppendSummary(builder, "goldsettle_ocr_job_age_seconds", "Age observations of pending OCR jobs in seconds.", snapshot.JobAgeSeconds);
        AppendSummary(builder, "goldsettle_ocr_queue_wait_seconds", "Queue wait observations of OCR job attempts in seconds.", snapshot.QueueWaitSeconds);
        AppendSummary(builder, "goldsettle_ocr_read_duration_seconds", "Read duration observations of OCR job attempts in seconds.", snapshot.ReadDurationSeconds);

        AppendCounterMap(builder, "goldsettle_ocr_job_outcomes_total", "PII-free OCR job attempt outcomes by fixed outcome label.", "outcome", snapshot.JobOutcomes);
        AppendCounterMap(builder, "goldsettle_ocr_job_failure_classes_total", "PII-free OCR job failure observations by contract failure class.", "failure_class", snapshot.FailureClasses);
        AppendCounterMap(builder, "goldsettle_ocr_reading_outcomes_total", "PII-free OCR reading outcome observations by contract outcome.", "outcome", snapshot.ReadingOutcomes);
        AppendCounterMap(builder, "goldsettle_ocr_unavailable_component_total", "PII-free unavailable component observations by fixed component class.", "component", snapshot.UnavailableComponents);

        builder.Append("# HELP goldsettle_ocr_readings_total PII-free terminal reading observation samples.\n");
        builder.Append("# TYPE goldsettle_ocr_readings_total counter\n");
        builder.Append("goldsettle_ocr_readings_total ").Append(snapshot.ReadingsTotal.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("# HELP goldsettle_ocr_second_pass_total Reading observations that used the bounded second pass.\n");
        builder.Append("# TYPE goldsettle_ocr_second_pass_total counter\n");
        builder.Append("goldsettle_ocr_second_pass_total ").Append(snapshot.SecondPassTotal.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("# HELP goldsettle_ocr_review_required_total Reading observations requiring manual review.\n");
        builder.Append("# TYPE goldsettle_ocr_review_required_total counter\n");
        builder.Append("goldsettle_ocr_review_required_total ").Append(snapshot.ReviewRequiredTotal.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append("# HELP goldsettle_ocr_auto_approval_eligible_total Reading observations marked auto-approval eligible (evidence flag only).\n");
        builder.Append("# TYPE goldsettle_ocr_auto_approval_eligible_total counter\n");
        builder.Append("goldsettle_ocr_auto_approval_eligible_total ").Append(snapshot.AutoApprovalEligibleTotal.ToString(CultureInfo.InvariantCulture)).Append('\n');

        AppendGauge(builder, "goldsettle_ocr_second_pass_rate", "Fraction of reading observations that used the bounded second pass (0 when no readings).", snapshot.SecondPassRate);
        AppendGauge(builder, "goldsettle_ocr_review_rate", "Fraction of reading observations requiring manual review (0 when no readings).", snapshot.ReviewRate);
        AppendGauge(builder, "goldsettle_ocr_auto_approval_eligible_rate", "Fraction of reading observations marked auto-approval eligible (0 when no readings).", snapshot.AutoApprovalEligibleRate);

        builder.Append("# HELP goldsettle_ocr_model_load_state Current local model load state (1 for current state, 0 otherwise).\n");
        builder.Append("# TYPE goldsettle_ocr_model_load_state gauge\n");
        var currentState = ObservabilityLabels.Label(snapshot.ModelLoadState);
        foreach (var stateLabel in ModelStateLabels)
        {
            builder.Append("goldsettle_ocr_model_load_state{state=\"")
                .Append(stateLabel)
                .Append("\"} ")
                .Append(string.Equals(stateLabel, currentState, StringComparison.Ordinal) ? "1" : "0")
                .Append('\n');
        }

        if (snapshot.PeakRssBytes is not null)
        {
            AppendGauge(builder, "goldsettle_ocr_peak_rss_bytes", "Measured peak resident set size of the OCR service process in bytes.", snapshot.PeakRssBytes.Value);
        }

        if (snapshot.PeakVramBytes is not null)
        {
            AppendGauge(builder, "goldsettle_ocr_peak_vram_bytes", "Measured peak local model VRAM use in bytes.", snapshot.PeakVramBytes.Value);
        }

        return builder.ToString();
    }

    private static void AppendGauge(StringBuilder builder, string name, string help, long value)
    {
        builder.Append("# HELP ").Append(name).Append(' ').Append(help).Append('\n');
        builder.Append("# TYPE ").Append(name).Append(" gauge\n");
        builder.Append(name).Append(' ').Append(value.ToString(CultureInfo.InvariantCulture)).Append('\n');
    }

    private static void AppendGauge(StringBuilder builder, string name, string help, double value)
    {
        builder.Append("# HELP ").Append(name).Append(' ').Append(help).Append('\n');
        builder.Append("# TYPE ").Append(name).Append(" gauge\n");
        builder.Append(name).Append(' ').Append(FormatDouble(value)).Append('\n');
    }

    private static void AppendSummary(StringBuilder builder, string name, string help, QuantileSnapshot snapshot)
    {
        builder.Append("# HELP ").Append(name).Append(' ').Append(help).Append('\n');
        builder.Append("# TYPE ").Append(name).Append(" summary\n");
        if (snapshot.P50Seconds is not null)
        {
            builder.Append(name).Append("{quantile=\"0.5\"} ").Append(FormatDouble(snapshot.P50Seconds.Value)).Append('\n');
        }

        if (snapshot.P95Seconds is not null)
        {
            builder.Append(name).Append("{quantile=\"0.95\"} ").Append(FormatDouble(snapshot.P95Seconds.Value)).Append('\n');
        }

        builder.Append(name).Append("_sum ").Append(FormatDouble(snapshot.SumSeconds)).Append('\n');
        builder.Append(name).Append("_count ").Append(snapshot.TotalCount.ToString(CultureInfo.InvariantCulture)).Append('\n');
        builder.Append(name).Append("_quantile_n ").Append(snapshot.QuantileN.ToString(CultureInfo.InvariantCulture)).Append('\n');
    }

    private static void AppendCounterMap(StringBuilder builder, string name, string help, string labelName, IReadOnlyDictionary<string, long> values)
    {
        builder.Append("# HELP ").Append(name).Append(' ').Append(help).Append('\n');
        builder.Append("# TYPE ").Append(name).Append(" counter\n");
        foreach (var entry in values)
        {
            builder.Append(name).Append('{').Append(labelName).Append("=\"").Append(entry.Key).Append("\"} ")
                .Append(entry.Value.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
    }

    private static string FormatDouble(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static IReadOnlyDictionary<string, long> CopySorted(Dictionary<string, long> source)
    {
        var copy = new SortedDictionary<string, long>(StringComparer.Ordinal);
        foreach (var entry in source)
        {
            copy[entry.Key] = entry.Value;
        }

        return copy;
    }

    private static void RequireFailureClass(string failureClass)
    {
        if (!FailureClasses.IsValid(failureClass))
        {
            throw new ArgumentException("failureClass: unsupported contract failure class", nameof(failureClass));
        }
    }

    private static void RequireNonNegative(TimeSpan value, string parameterName)
    {
        if (value < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(parameterName, "observation duration must be zero or positive");
        }
    }

    private sealed class BoundedObservationWindow
    {
        private readonly Queue<double> _window;
        private readonly int _capacity;
        private double _totalSumSeconds;
        private long _totalCount;

        public BoundedObservationWindow(int capacity)
        {
            _capacity = capacity;
            _window = new Queue<double>(capacity);
        }

        public void Add(TimeSpan value)
        {
            var seconds = value.TotalSeconds;
            _totalCount++;
            _totalSumSeconds += seconds;
            if (_window.Count == _capacity)
            {
                _window.Dequeue();
            }

            _window.Enqueue(seconds);
        }

        public QuantileSnapshot Snapshot()
        {
            var samples = _window.ToArray();
            Array.Sort(samples);
            return new QuantileSnapshot(
                Quantile(samples, 0.50d),
                Quantile(samples, 0.95d),
                samples.Length == 0 ? null : samples[^1],
                samples.Length,
                _totalCount,
                _totalSumSeconds);
        }

        private static double? Quantile(double[] sorted, double q)
        {
            if (sorted.Length == 0)
            {
                return null;
            }

            var rank = (int)Math.Ceiling(q * sorted.Length);
            var index = Math.Clamp(rank - 1, 0, sorted.Length - 1);
            return sorted[index];
        }
    }
}