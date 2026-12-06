using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

namespace Shoebox.Api.Emit;

/// <summary>
/// The OpenTelemetry messaging client metrics, one set per service:
/// <c>messaging.client.sent.messages</c>, <c>messaging.client.consumed.messages</c> and
/// <c>messaging.process.duration</c>.
///
/// They are derived from the spans a run already emits (see
/// <see cref="MessagingMetricsProcessor"/>), the way Snowglobe derives its metrics, so the
/// metrics agree with the traces by construction and the runner needs no second code path.
///
/// One MeterProvider per SERVICE, not per pod. The resource is what fixes series
/// identity, and backends key the service on <c>service.name</c> from it, so each service
/// needs its own; a per-pod provider would also stamp <c>service.instance.id</c> on every
/// series and multiply them by the replica count, which is the cardinality Snowglobe keeps
/// off by default for the same reason.
///
/// Diagrams are pasted by strangers, so names are not ours to bound. Two caps keep the
/// series count finite whatever is drawn, both settable by the operator: at most
/// <see cref="MaxServices"/> services get metrics (traces are unaffected), admitted only
/// when a service first sends or processes a message, and each instrument keeps at most
/// <see cref="CardinalityLimit"/> attribute sets per service, past which the SDK folds new
/// ones into one overflow series rather than minting more. Worst case at the defaults,
/// counting that overflow series and the 17 series of each histogram (15 buckets, sum and
/// count): 32 x (21 + 21 + 21 x 17) = 12,768 series. A typical demo diagram is tens.
/// </summary>
public sealed class MessagingMeters : IDisposable
{
    /// <summary>Default for how many services get metrics. Past this, a new service traces only.</summary>
    public const int DefaultMaxServices = 32;

    /// <summary>Default for attribute sets kept per instrument per service before the SDK overflows.</summary>
    public const int DefaultCardinalityLimit = 20;

    /// <summary>How often each service exports, as Snowglobe's default.</summary>
    public static readonly TimeSpan ExportInterval = TimeSpan.FromSeconds(15);

    /// <summary>The semconv duration boundaries, in seconds, as for HTTP server duration.</summary>
    internal static readonly double[] DurationBoundaries =
        [0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10];

    /// <summary>The prefix of every service's Meter name. A test listener subscribes by it.</summary>
    internal const string MeterPrefix = "Shoebox.Messaging.";

    internal const string SentName = "messaging.client.sent.messages";
    internal const string ConsumedName = "messaging.client.consumed.messages";
    internal const string ProcessDurationName = "messaging.process.duration";

    private readonly ConcurrentDictionary<string, Lazy<ServiceMeters?>> _services = new();
    private readonly OtlpTarget? _target;
    private readonly Uri? _metricsEndpoint;
    private readonly Func<BaseExporter<Metric>>? _exporter;
    private readonly Lock _admission = new();
    private readonly HashSet<string> _reserved;
    private volatile bool _disposed;
    private int _refused;

    /// <param name="target">Where to export, or null to record without exporting.</param>
    /// <param name="maxServices">How many services get metrics.</param>
    /// <param name="cardinalityLimit">Attribute sets kept per instrument per service.</param>
    /// <param name="metricsEndpoint">
    /// A metrics-only endpoint (OTEL_EXPORTER_OTLP_METRICS_ENDPOINT), used as given;
    /// otherwise the target's endpoint, with the signal path fixed for http/protobuf.
    /// </param>
    /// <param name="reservedServices">
    /// Services always admitted, past the cap: the instance's own demo, so a stranger's
    /// diagram that fills the cap first cannot switch its metrics off. Bounded by the list.
    /// </param>
    public MessagingMeters(OtlpTarget? target, int maxServices = DefaultMaxServices,
        int cardinalityLimit = DefaultCardinalityLimit, Uri? metricsEndpoint = null,
        IEnumerable<string>? reservedServices = null)
        : this(target, maxServices, cardinalityLimit, metricsEndpoint, exporter: null, reservedServices)
    {
    }

    /// <summary>A test seam: export through <paramref name="exporter"/> instead of OTLP.</summary>
    internal MessagingMeters(OtlpTarget? target, int maxServices, int cardinalityLimit, Uri? metricsEndpoint,
        Func<BaseExporter<Metric>>? exporter, IEnumerable<string>? reservedServices = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxServices, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(cardinalityLimit, 1);
        _reserved = new HashSet<string>(reservedServices ?? [], StringComparer.Ordinal);
        _target = target;
        _metricsEndpoint = metricsEndpoint;
        _exporter = exporter;
        MaxServices = maxServices;
        CardinalityLimit = cardinalityLimit;
    }

    /// <summary>How many services get metrics.</summary>
    public int MaxServices { get; }

    /// <summary>Attribute sets kept per instrument per service.</summary>
    public int CardinalityLimit { get; }

    /// <summary>How many services have metrics now.</summary>
    public int ServiceCount => _services.Count(e => e.Value.IsValueCreated && e.Value.Value is not null);

    /// <summary>
    /// How many pods asked for a slot and were refused by the cap. Each pod asks once, so
    /// a refused service with three replicas counts three.
    /// </summary>
    public int Refused => Volatile.Read(ref _refused);

    /// <summary>The services admitted past the cap.</summary>
    public IReadOnlyCollection<string> Reserved => _reserved;

    /// <summary>
    /// The instruments for one service, created on first use, or null once
    /// <see cref="MaxServices"/> services already have them, or after Dispose.
    /// </summary>
    internal ServiceMeters? For(string serviceName)
    {
        if (_disposed) return null;
        if (_services.TryGetValue(serviceName, out var known)) return Resolve(serviceName, known);

        // OpenTelemetry reads * and ? in a meter name as wildcards. Shoebox slugs never
        // contain them; refuse before admission, so such a name spends no slot either.
        if (serviceName.AsSpan().IndexOfAny('*', '?') >= 0) return null;

        // A new service is rare (once per service per process), so admission takes a
        // lock: two racing first uses of two new services cannot both squeeze under the
        // cap. The Lazy builds outside it.
        Lazy<ServiceMeters?> entry;
        lock (_admission)
        {
            if (_disposed) return null;
            if (!_services.TryGetValue(serviceName, out entry!))
            {
                if (!_reserved.Contains(serviceName)
                    && _services.Keys.Count(k => !_reserved.Contains(k)) >= MaxServices)
                {
                    Interlocked.Increment(ref _refused);
                    return null;
                }

                entry = new Lazy<ServiceMeters?>(() => Build(serviceName), LazyThreadSafetyMode.ExecutionAndPublication);
                _services[serviceName] = entry;
            }
        }

        return Resolve(serviceName, entry);
    }

    private ServiceMeters? Resolve(string serviceName, Lazy<ServiceMeters?> entry)
    {
        try
        {
            return entry.Value;
        }
        catch
        {
            // A Lazy keeps the exception it was built with; drop it and free the slot so
            // the next span tries again rather than this service failing for good.
            _services.TryRemove(new KeyValuePair<string, Lazy<ServiceMeters?>>(serviceName, entry));
            throw;
        }
    }

    private ServiceMeters? Build(string serviceName)
    {
        var meter = new Meter(MeterPrefix + serviceName);
        MeterProvider? provider = null;

        if (_target is not null || _exporter is not null)
        {
            var builder = Sdk.CreateMeterProviderBuilder()
                // No service.instance.id and no service.version: see the class remarks.
                .SetResourceBuilder(ResourceBuilder.CreateDefault()
                    .AddService(serviceName, autoGenerateServiceInstanceId: false))
                .AddMeter(meter.Name)
                .AddView(instrument => instrument.Name == ProcessDurationName
                    ? new ExplicitBucketHistogramConfiguration
                    {
                        Boundaries = DurationBoundaries,
                        CardinalityLimit = CardinalityLimit,
                    }
                    : new MetricStreamConfiguration { CardinalityLimit = CardinalityLimit });

            if (_exporter is not null)
            {
                builder.AddReader(new PeriodicExportingMetricReader(_exporter(), (int)ExportInterval.TotalMilliseconds)
                {
                    TemporalityPreference = MetricReaderTemporalityPreference.Cumulative,
                });
            }
            else
            {
                var target = _target!;
                var explicitEndpoint = _metricsEndpoint;
                builder.AddOtlpExporter((options, reader) =>
                {
                    options.Endpoint = explicitEndpoint ?? MetricsEndpointFor(target.Endpoint, options.Protocol);
                    if (target.Headers.Length > 0) options.Headers = target.Headers;
                    reader.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = (int)ExportInterval.TotalMilliseconds;
                    // Prometheus-backed stores are cumulative-native: rate() and increase()
                    // read delta samples as zeros and phantom resets.
                    reader.TemporalityPreference = MetricReaderTemporalityPreference.Cumulative;
                });
            }

            provider = builder.Build();
        }

        var meters = new ServiceMeters(meter, provider);

        // Built while Dispose ran: nothing would ever dispose it.
        if (_disposed)
        {
            meters.Dispose();
            return null;
        }

        return meters;
    }

    /// <summary>
    /// The metrics URL for a target configured for traces. gRPC takes the endpoint as it
    /// is. http/protobuf posts to the URL given, so a traces path becomes the metrics path
    /// and a bare host gets it, rather than metrics landing on the traces route.
    /// </summary>
    internal static Uri MetricsEndpointFor(Uri endpoint, OtlpExportProtocol protocol)
    {
        if (protocol != OtlpExportProtocol.HttpProtobuf) return endpoint;

        var path = endpoint.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/v1/traces", StringComparison.OrdinalIgnoreCase))
        {
            path = path[..^"/v1/traces".Length];
        }
        else if (path.EndsWith("/v1/metrics", StringComparison.OrdinalIgnoreCase))
        {
            return endpoint;
        }

        return new UriBuilder(endpoint) { Path = path + "/v1/metrics" }.Uri;
    }

    public void Dispose()
    {
        lock (_admission) _disposed = true;

        // In parallel: each provider flushes its last interval and may wait on a slow
        // backend, and one at a time that wait multiplies by the service count.
        var built = _services.Values.Where(e => e.IsValueCreated).ToList();
        Parallel.ForEach(built, entry =>
        {
            try
            {
                entry.Value?.Dispose();
            }
            catch
            {
                // A Lazy whose build threw has nothing to dispose.
            }
        });

        _services.Clear();
    }

    /// <summary>One service's instruments and the provider that exports them.</summary>
    internal sealed class ServiceMeters : IDisposable
    {
        public ServiceMeters(Meter meter, MeterProvider? provider)
        {
            Meter = meter;
            Provider = provider;
            Sent = meter.CreateCounter<long>(SentName, "{message}",
                "Number of messages producer attempted to send to the broker.");
            Consumed = meter.CreateCounter<long>(ConsumedName, "{message}",
                "Number of messages that were delivered to the application.");
            ProcessDuration = meter.CreateHistogram<double>(ProcessDurationName, "s",
                "Duration of processing operation.");
        }

        public Meter Meter { get; }
        public MeterProvider? Provider { get; }
        public Counter<long> Sent { get; }
        public Counter<long> Consumed { get; }
        public Histogram<double> ProcessDuration { get; }

        /// <summary>The provider first, so it flushes its last interval, then the meter.</summary>
        public void Dispose()
        {
            Provider?.Dispose();
            Meter.Dispose();
        }
    }
}
