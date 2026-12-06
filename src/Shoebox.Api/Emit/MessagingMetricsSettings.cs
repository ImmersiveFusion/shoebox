namespace Shoebox.Api.Emit;

/// <summary>
/// The operator's settings for the messaging metrics, read once at startup.
///
/// <list type="table">
/// <item><term>Otlp:Metrics</term><description>false, 0, off or no turns them off. On by default whenever an endpoint is set.</description></item>
/// <item><term>Otlp:MetricsMaxServices</term><description>Services that get metrics (default 32).</description></item>
/// <item><term>Otlp:MetricsCardinalityLimit</term><description>Attribute sets per instrument per service (default 20).</description></item>
/// <item><term>Otlp:MetricsReservedServices</term><description>Comma-separated services always admitted past the cap: the instance's own demo.</description></item>
/// <item><term>OTEL_EXPORTER_OTLP_METRICS_ENDPOINT</term><description>A metrics-only endpoint, used as given.</description></item>
/// </list>
/// </summary>
public static class MessagingMetricsSettings
{
    /// <summary>The metrics to feed, or null when there is no target or they are switched off.</summary>
    public static MessagingMeters? Create(IConfiguration config, OtlpTarget? target)
    {
        if (target is null || IsOff(config["Otlp:Metrics"])) return null;

        Uri? metricsEndpoint = null;
        var raw = config["OTEL_EXPORTER_OTLP_METRICS_ENDPOINT"];
        if (!string.IsNullOrWhiteSpace(raw))
        {
            if (!OtlpTarget.TryParseEndpoint(raw, out metricsEndpoint, out var error))
            {
                throw new InvalidOperationException($"OTEL_EXPORTER_OTLP_METRICS_ENDPOINT is not usable: {error}");
            }
        }

        var reserved = (config["Otlp:MetricsReservedServices"] ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return new MessagingMeters(
            target,
            PositiveInt(config, "Otlp:MetricsMaxServices", MessagingMeters.DefaultMaxServices),
            PositiveInt(config, "Otlp:MetricsCardinalityLimit", MessagingMeters.DefaultCardinalityLimit),
            metricsEndpoint,
            reserved);
    }

    /// <summary>A positive whole number, or the default when unset; anything else refuses startup by name.</summary>
    private static int PositiveInt(IConfiguration config, string key, int fallback)
    {
        var raw = config[key];
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        if (int.TryParse(raw.Trim(), out var value) && value >= 1) return value;
        throw new InvalidOperationException($"{key} must be a whole number of at least 1, not '{raw}'");
    }

    /// <summary>Whether a switch value turns the metrics off: false, 0, off or no, in any case.</summary>
    internal static bool IsOff(string? value) =>
        value?.Trim().ToLowerInvariant() is "false" or "0" or "off" or "no";
}
