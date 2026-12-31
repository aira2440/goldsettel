namespace GoldSettle.Ocr.Host;

/// <summary>Safe route template label used for metrics and Problem <c>instance</c> (never a raw request path).</summary>
public sealed record RouteLabelMetadata(string Route);

/// <summary>Marks an endpoint as requiring a valid service credential with the required scope.</summary>
public sealed class ServiceAuthMetadata
{
    public static readonly ServiceAuthMetadata Instance = new();

    private ServiceAuthMetadata()
    {
    }
}

/// <summary>Readiness probe evaluated by <c>/health/ready</c>; extensions (store/tools) register more probes later.</summary>
public interface IReadinessProbe
{
    bool IsReady();
}

/// <summary>Fail-closed readiness: the service is not ready unless at least one enabled service key is configured.</summary>
public sealed class ServiceKeyReadinessProbe : IReadinessProbe
{
    private readonly GoldSettle.Ocr.Auth.ServiceKeySet _serviceKeys;

    public ServiceKeyReadinessProbe(GoldSettle.Ocr.Auth.ServiceKeySet serviceKeys)
    {
        _serviceKeys = serviceKeys;
    }

    public bool IsReady() => _serviceKeys.HasEnabledKeys;
}