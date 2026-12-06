using System.Diagnostics;
using OpenTelemetry;

namespace Shoebox.Api.Emit;

/// <summary>
/// Derives the messaging client metrics from one pod's finished spans: a send counts a
/// sent message, a process counts a consumed message and times its processing.
///
/// Derived rather than recorded by the runner, as Snowglobe does, so the metrics agree
/// with the traces by construction: every publish span is one sent message, every consumer
/// span is one delivery. So sent above consumed is exactly the messages whose consumer
/// did not run: a phantom or broken consumer, and also a consumer the runner did not
/// reach (a budget or depth cut, or a service already on the causal path).
///
/// A queue drawn with several consumers delivers each message to each of them, as a topic
/// does. Every consumed message therefore carries <c>messaging.consumer.group.name</c>, the
/// consuming service, and "did this consumer get everything" is sent compared with that one
/// group's consumed. Summing consumed across groups counts a fan-out more than once.
///
/// The service gets its metrics slot on its first sent or processed message, not when its
/// pod is built, so services that never touch a queue never spend one.
///
/// The attribute set is an allowlist built here, never a copy of the span's: message ids
/// and the session tag stay off the metric.
/// </summary>
internal sealed class MessagingMetricsProcessor(MessagingMeters meters, string serviceName) : BaseProcessor<Activity>
{
    internal const string RoleSend = "send";
    internal const string RoleProcess = "process";

    /// <summary>The semconv well-known systems; anything else is <c>_OTHER</c>.</summary>
    private static readonly HashSet<string> KnownSystems =
    [
        "activemq", "aws_sqs", "aws.sns", "eventgrid", "eventhubs", "gcp_pubsub", "jms", "kafka",
        "pulsar", "rabbitmq", "rocketmq", "servicebus",
    ];

    /// <summary>The verbs Shoebox and common clients use; anything else is <c>_OTHER</c>.</summary>
    private static readonly HashSet<string> KnownOperations =
        ["publish", "send", "create", "receive", "process", "settle", "ack", "nack"];

    private MessagingMeters.ServiceMeters? _resolved;
    private volatile bool _refused;

    public override void OnEnd(Activity activity)
    {
        var (role, destination) = RoleOf(activity.Kind, activity.GetTagItem("messaging.operation.type") as string,
            activity.GetTagItem("messaging.destination.name") as string);
        if (role is null) return;

        // Required by semconv; a series without it joins nothing downstream.
        if (activity.GetTagItem("messaging.system") is not string system || system.Length == 0) return;
        if (!KnownSystems.Contains(system)) system = "_OTHER";

        var service = Resolve();
        if (service is null) return;

        var operation = activity.GetTagItem("messaging.operation.name") as string;
        operation = string.IsNullOrEmpty(operation) ? role
            : KnownOperations.Contains(operation) ? operation
            : "_OTHER";

        var tags = new TagList
        {
            { "messaging.system", system },
            { "messaging.operation.name", operation },
            { "messaging.destination.name", destination },
        };
        if (activity.Status == ActivityStatusCode.Error) tags.Add("error.type", "_OTHER");

        if (role == RoleSend)
        {
            service.Sent.Add(1, tags);
            return;
        }

        tags.Add("messaging.consumer.group.name", serviceName);
        service.Consumed.Add(1, tags);
        service.ProcessDuration.Record(activity.Duration.TotalSeconds, tags);
    }

    /// <summary>
    /// This service's instruments, asked for once: slots are never released, so a refusal
    /// stands and is not asked again on every span.
    /// </summary>
    private MessagingMeters.ServiceMeters? Resolve()
    {
        if (_resolved is { } known) return known;
        if (_refused) return null;

        MessagingMeters.ServiceMeters? resolved;
        try
        {
            resolved = meters.For(serviceName);
        }
        catch
        {
            // Metrics are a by-product of the run; a provider that failed to build must
            // not fail the request. Not cached: the slot was freed, so a later span retries.
            return null;
        }

        if (resolved is null) _refused = true;
        else _resolved = resolved;
        return resolved;
    }

    /// <summary>
    /// Whether a span sends or processes messages, and on which destination. A declared
    /// <c>messaging.operation.type</c> decides: send or process, and any other declared type
    /// (create, receive, settle) is neither. Only a span that declares no type falls back to
    /// its kind: Producer sends, Consumer processes. No destination, no role.
    /// </summary>
    internal static (string? Role, string Destination) RoleOf(ActivityKind kind, string? operationType, string? destination)
    {
        if (string.IsNullOrEmpty(destination)) return (null, "");

        return operationType switch
        {
            RoleSend => (RoleSend, destination),
            RoleProcess => (RoleProcess, destination),
            null or "" when kind == ActivityKind.Producer => (RoleSend, destination),
            null or "" when kind == ActivityKind.Consumer => (RoleProcess, destination),
            _ => (null, destination),
        };
    }
}
