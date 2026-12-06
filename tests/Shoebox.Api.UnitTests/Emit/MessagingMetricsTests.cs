using System.Diagnostics;
using System.Diagnostics.Metrics;
using FluentAssertions;
using NUnit.Framework;
using OpenTelemetry;
using Shoebox.Api.Emit;
using Shoebox.Api.Run;
using Shoebox.Api.Topology;

namespace Shoebox.Api.UnitTests.Emit
{
    /// <summary>
    /// Shoebox sent messaging spans and no messaging metrics, so a messaging dashboard fed
    /// by it stayed empty. These pin the derivation: what a drawn
    /// queue emits, the attribute allowlist, and the caps that keep a stranger's diagram from
    /// minting unbounded series.
    /// </summary>
    [TestFixture]
    public class MessagingMetricsTests
    {
        /// <summary>One recorded measurement: instrument, owning service meter, value, tags.</summary>
        private sealed record Measured(string Instrument, string Service, double Value, IReadOnlyDictionary<string, string> Tags);

        /// <summary>Records every messaging measurement made by one MessagingMeters instance.</summary>
        private sealed class Recorder : IDisposable
        {
            private readonly MeterListener _listener = new();
            private readonly List<Measured> _all = [];
            private readonly Lock _gate = new();

            public Recorder()
            {
                _listener.InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Meter.Name.StartsWith(MessagingMeters.MeterPrefix, StringComparison.Ordinal))
                        l.EnableMeasurementEvents(instrument);
                };
                _listener.SetMeasurementEventCallback<long>((i, v, tags, _) => Add(i, v, tags));
                _listener.SetMeasurementEventCallback<double>((i, v, tags, _) => Add(i, v, tags));
                _listener.Start();
            }

            private void Add(Instrument i, double v, ReadOnlySpan<KeyValuePair<string, object?>> tags)
            {
                var map = new Dictionary<string, string>();
                foreach (var t in tags) map[t.Key] = t.Value?.ToString() ?? "";
                lock (_gate) _all.Add(new Measured(i.Name, i.Meter.Name[MessagingMeters.MeterPrefix.Length..], v, map));
            }

            /// <summary>
            /// What one instrument recorded while this recorder listened. Each test makes its
            /// own recorder and the suite does not run tests in parallel, so nothing from
            /// another test lands here.
            /// </summary>
            public IReadOnlyList<Measured> Of(string instrument)
            {
                lock (_gate) return _all.Where(m => m.Instrument == instrument).ToList();
            }

            public void Dispose() => _listener.Dispose();
        }

        /// <summary>
        /// Runs one request through a diagram with metrics on. The pool owns and disposes the
        /// meters; the recorder already holds every measurement by then.
        /// </summary>
        private static Recorder Fire(string diagram)
        {
            var recorder = new Recorder();
            using var pool = new PodTracerPool(target: null, meters: new MessagingMeters(target: null));
            new TopologyRunner(pool).Run(MermaidParser.Parse(diagram), 1, "test");
            return recorder;
        }

        private static double Sum(IEnumerable<Measured> measured) => measured.Sum(m => m.Value);

        private const string Drained = @"
flowchart LR
  gw[API Gateway] --> orders[Orders API]
  orders --> q[[orders.created]]
  q --> pay[Payment Service]";

        [Test]
        public void AQueueWithOneConsumer_SendsOneAndConsumesOne()
        {
            using var rec = Fire(Drained);

            var sent = rec.Of(MessagingMeters.SentName);
            var consumed = rec.Of(MessagingMeters.ConsumedName);

            Sum(sent).Should().Be(1);
            Sum(consumed).Should().Be(1);
            sent.Single().Service.Should().Be("orders-api", "sent is the producer's series");
            sent.Single().Tags.Should().BeEquivalentTo(new Dictionary<string, string>
            {
                ["messaging.system"] = "rabbitmq",
                ["messaging.operation.name"] = "publish",
                ["messaging.destination.name"] = "orders-created",
            }, "the message id and session tag must not reach the metric");
            consumed.Single().Service.Should().Be("payment-service", "consumed is the consumer's series");
            consumed.Single().Tags.Should().BeEquivalentTo(new Dictionary<string, string>
            {
                ["messaging.system"] = "rabbitmq",
                ["messaging.operation.name"] = "process",
                ["messaging.destination.name"] = "orders-created",
                ["messaging.consumer.group.name"] = "payment-service",
            });
        }

        [Test]
        public void AProcessSpan_IsTimedInSeconds()
        {
            using var rec = Fire(Drained);

            var duration = rec.Of(MessagingMeters.ProcessDurationName).Single();
            duration.Value.Should().BeGreaterThan(0).And.BeLessThan(10,
                "a modelled consumer takes milliseconds, so a value in the hundreds would be milliseconds");
        }

        [Test]
        public void APhantomConsumer_LeavesSentAboveConsumed()
        {
            // The loss the diagram describes is the loss the metrics show.
            using var rec = Fire(@"
flowchart LR
  gw[API Gateway] --> orders[Orders API]
  orders --> q[[orders.created]]
  q -->|phantom| pay[Payment Service]");

            Sum(rec.Of(MessagingMeters.SentName)).Should().Be(1);
            Sum(rec.Of(MessagingMeters.ConsumedName)).Should().Be(0);
        }

        [Test]
        public void ABrokenConsumer_LeavesSentAboveConsumed()
        {
            using var rec = Fire(@"
flowchart LR
  gw[API Gateway] --> orders[Orders API]
  orders --> q[[orders.created]]
  q -->|broken: handler threw| pay[Payment Service]");

            Sum(rec.Of(MessagingMeters.SentName)).Should().Be(1);
            Sum(rec.Of(MessagingMeters.ConsumedName)).Should().Be(0);
        }

        [Test]
        public void AFanOut_DeliversToEachConsumerGroupOnce()
        {
            // Two consumers each get the message, as a topic delivers it. Each consumed
            // message names its consumer group, so per group, sent and consumed compare one
            // to one; summing consumed across groups would count the fan-out twice.
            using var rec = Fire(@"
flowchart LR
  gw[API Gateway] --> orders[Orders API]
  orders --> q[[orders.created]]
  q --> pay[Payment Service]
  q --> mail[Mailer]");

            Sum(rec.Of(MessagingMeters.SentName)).Should().Be(1);
            var consumed = rec.Of(MessagingMeters.ConsumedName);
            consumed.Should().HaveCount(2);
            consumed.GroupBy(c => c.Tags["messaging.consumer.group.name"])
                .Should().HaveCount(2).And.OnlyContain(g => g.Sum(c => c.Value) == 1);
            consumed.Should().OnlyContain(c => c.Tags["messaging.consumer.group.name"] == c.Service);
        }

        [Test]
        public void AFanOutWithOnePhantom_ShowsTheLossInThatGroup()
        {
            using var rec = Fire(@"
flowchart LR
  gw[API Gateway] --> orders[Orders API]
  orders --> q[[orders.created]]
  q --> pay[Payment Service]
  q -->|phantom| mail[Mailer]");

            Sum(rec.Of(MessagingMeters.SentName)).Should().Be(1);
            rec.Of(MessagingMeters.ConsumedName)
                .Should().ContainSingle(c => c.Tags["messaging.consumer.group.name"] == "payment-service")
                .And.HaveCount(1, "the phantom group consumed nothing, which is its loss");
        }

        [Test]
        public void ATerminalQueue_SendsAndNothingConsumes()
        {
            using var rec = Fire(@"
flowchart LR
  gw[API Gateway] --> orders[Orders API]
  orders --> q[[Job Queue]]");

            Sum(rec.Of(MessagingMeters.SentName)).Should().Be(1);
            rec.Of(MessagingMeters.ConsumedName).Should().BeEmpty();
        }

        [Test]
        public void ServicesThatNeverTouchAQueue_SpendNoSlot()
        {
            // The slot is taken on a service's first message, not when its pod is built.
            var meters = new MessagingMeters(target: null);
            using (var pool = new PodTracerPool(target: null, meters))
            {
                new TopologyRunner(pool).Run(MermaidParser.Parse(Drained), 1, "test");
                meters.ServiceCount.Should().Be(2, "orders-api publishes and payment-service consumes; api-gateway never touches the queue");
            }
        }

        [Test]
        public void ThePool_DisposesItsMeters()
        {
            var meters = new MessagingMeters(target: null);
            using (var pool = new PodTracerPool(target: null, meters))
            {
                new TopologyRunner(pool).Run(MermaidParser.Parse(Drained), 1, "test");
            }

            meters.For("after").Should().BeNull("a disposed MessagingMeters admits nothing");
        }

        [Test]
        public void AKafkaQueue_IsLabelledKafka()
        {
            using var rec = Fire(@"
flowchart LR
  gw[API Gateway] --> orders[Orders API]
  orders --> q[[Kafka events]]
  q --> pay[Payment Service]");

            rec.Of(MessagingMeters.SentName).Single().Tags["messaging.system"].Should().Be("kafka");
        }

        [TestCase(ActivityKind.Producer, null, "send")]
        [TestCase(ActivityKind.Consumer, null, "process")]
        [TestCase(ActivityKind.Producer, "process", "process")]
        [TestCase(ActivityKind.Consumer, "send", "send")]
        [TestCase(ActivityKind.Producer, "create", null)]
        [TestCase(ActivityKind.Consumer, "receive", null)]
        [TestCase(ActivityKind.Consumer, "settle", null)]
        [TestCase(ActivityKind.Client, null, null)]
        public void TheDeclaredTypeDecides_ThenTheKind(ActivityKind kind, string? type, string? role)
        {
            MessagingMetricsProcessor.RoleOf(kind, type, "q").Role.Should().Be(role);
        }

        [Test]
        public void NoDestination_NoRole()
        {
            MessagingMetricsProcessor.RoleOf(ActivityKind.Producer, "send", null).Role.Should().BeNull();
        }

        private static List<Measured> Emit(string service, ActivityKind kind, ActivityStatusCode status,
            params (string Key, object Value)[] tags)
        {
            using var rec = new Recorder();
            using var meters = new MessagingMeters(target: null);
            using var processor = new MessagingMetricsProcessor(meters, service);
            using var source = new ActivitySource("test." + service);
            using var listener = new ActivityListener
            {
                ShouldListenTo = s => ReferenceEquals(s, source),
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            };
            ActivitySource.AddActivityListener(listener);

            var start = new DateTimeOffset(2026, 12, 6, 0, 0, 0, TimeSpan.Zero);
            using (var activity = source.StartActivity("msg", kind, default(ActivityContext), startTime: start)!)
            {
                foreach (var (k, v) in tags) activity.SetTag(k, v);
                activity.SetStatus(status);
                activity.SetEndTime(start.AddMilliseconds(250).UtcDateTime);
                activity.Stop();
                processor.OnEnd(activity);
            }

            return rec.Of(MessagingMeters.SentName)
                .Concat(rec.Of(MessagingMeters.ConsumedName))
                .Concat(rec.Of(MessagingMeters.ProcessDurationName))
                .Where(m => m.Service == service)
                .ToList();
        }

        [Test]
        public void UnknownSystemAndVerb_AreOther_AndAMissingVerbTakesTheRole()
        {
            var unknown = Emit("svc-unknown", ActivityKind.Producer, ActivityStatusCode.Unset,
                ("messaging.system", "carrier-pigeon"), ("messaging.operation.name", "launch"),
                ("messaging.destination.name", "q"));
            unknown.Single().Tags["messaging.system"].Should().Be("_OTHER");
            unknown.Single().Tags["messaging.operation.name"].Should().Be("_OTHER");

            var missing = Emit("svc-missing", ActivityKind.Consumer, ActivityStatusCode.Unset,
                ("messaging.system", "kafka"), ("messaging.destination.name", "q"));
            missing.Where(m => m.Instrument == MessagingMeters.ConsumedName).Single()
                .Tags["messaging.operation.name"].Should().Be("process");
        }

        [Test]
        public void NoSystem_NoMetric()
        {
            Emit("svc-nosystem", ActivityKind.Producer, ActivityStatusCode.Unset,
                ("messaging.destination.name", "q")).Should().BeEmpty("messaging.system is Required");
        }

        [Test]
        public void AFailedProcess_CarriesErrorType_AndIsTimedInSeconds()
        {
            var measured = Emit("svc-failed", ActivityKind.Consumer, ActivityStatusCode.Error,
                ("messaging.system", "rabbitmq"), ("messaging.destination.name", "q"));

            measured.Should().OnlyContain(m => m.Tags["error.type"] == "_OTHER");
            measured.Single(m => m.Instrument == MessagingMeters.ProcessDurationName).Value.Should().Be(0.25);
        }

        [Test]
        public void ServicesPastTheCap_GetNoMetrics()
        {
            using var meters = new MessagingMeters(target: null, maxServices: 3);
            for (var i = 0; i < 3; i++)
            {
                meters.For($"svc-{i}").Should().NotBeNull();
            }

            meters.For("one-too-many").Should().BeNull();
            meters.For("svc-0").Should().NotBeNull("a service admitted before the cap keeps its metrics");
            meters.ServiceCount.Should().Be(3);
            meters.Refused.Should().Be(1);
        }

        [Test]
        public void AdmissionUnderARace_NeverPassesTheCap()
        {
            using var meters = new MessagingMeters(target: null, maxServices: 8);
            Parallel.For(0, 200, i => meters.For($"svc-{i % 40}"));
            meters.ServiceCount.Should().Be(8);
        }

        [Test]
        public void AfterDispose_NoServiceIsAdmitted()
        {
            var meters = new MessagingMeters(target: null);
            meters.Dispose();
            meters.For("late").Should().BeNull();
        }

        [Test]
        public void WithATarget_EachServiceExportsUnderItsOwnNameAndNoInstanceId()
        {
            // Nothing listens on the port; the provider is built and disposed, and an
            // export that cannot connect is dropped by the SDK, not thrown.
            using var meters = new MessagingMeters(new OtlpTarget(new Uri("http://127.0.0.1:9"), ""));
            var provider = meters.For("orders-api")!.Provider;

            provider.Should().NotBeNull();
            var resource = provider!.GetResource().Attributes.ToDictionary(a => a.Key, a => a.Value);
            resource["service.name"].Should().Be("orders-api");
            resource.Should().NotContainKey("service.instance.id",
                "per-pod identity would multiply every series by the replica count");
        }

        [Test]
        public void WithoutMeters_ThePoolTracesAndRecordsNoMetric()
        {
            using var rec = new Recorder();
            using var pool = new PodTracerPool(target: null);
            var result = new TopologyRunner(pool).Run(MermaidParser.Parse(Drained), 1, "test");

            result.SpanCount.Should().BeGreaterThan(0);
            rec.Of(MessagingMeters.SentName).Should().BeEmpty();
            pool.Meters.Should().BeNull();
        }

        [Test]
        public void AWildcardInAServiceName_GetsNoMeter()
        {
            using var meters = new MessagingMeters(target: null);
            meters.For("svc-*").Should().BeNull("OpenTelemetry reads * in a meter name as a wildcard");
        }

        [TestCase("http://collector:4318", "http://collector:4318/v1/metrics")]
        [TestCase("http://collector:4318/v1/traces", "http://collector:4318/v1/metrics")]
        [TestCase("http://collector:4318/otlp/v1/traces", "http://collector:4318/otlp/v1/metrics")]
        [TestCase("http://collector:4318/v1/metrics", "http://collector:4318/v1/metrics")]
        public void OverHttpProtobuf_MetricsGoToTheMetricsPath(string configured, string expected)
        {
            MessagingMeters.MetricsEndpointFor(new Uri(configured), OpenTelemetry.Exporter.OtlpExportProtocol.HttpProtobuf)
                .Should().Be(new Uri(expected));
        }

        [Test]
        public void OverGrpc_TheEndpointIsUsedAsGiven()
        {
            var endpoint = new Uri("https://otlp.example.com:443");
            MessagingMeters.MetricsEndpointFor(endpoint, OpenTelemetry.Exporter.OtlpExportProtocol.Grpc).Should().Be(endpoint);
        }
    }
}
