using System.Diagnostics;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using NUnit.Framework;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using Shoebox.Api.Emit;

namespace Shoebox.Api.UnitTests.Emit
{
    /// <summary>
    /// The defences that only exist on the exporting path: the cardinality limit and its
    /// overflow series, the semconv buckets, cumulative temporality, and the settings that
    /// switch the metrics on and size them. Exported through a collecting exporter in place
    /// of OTLP, so the provider, views and reader are the real ones.
    /// </summary>
    [TestFixture]
    public class MessagingMetricsExportTests
    {
        /// <summary>One exported point: its metric, temporality, tags, and value or bucket bounds.</summary>
        private sealed record Exported(string Name, AggregationTemporality Temporality,
            IReadOnlyDictionary<string, object?> Tags, long Sum, double[] Bounds);

        private sealed class CollectingExporter : BaseExporter<Metric>
        {
            public List<Exported> Points { get; } = [];

            public override ExportResult Export(in Batch<Metric> batch)
            {
                Points.Clear();
                foreach (var metric in batch)
                {
                    foreach (ref readonly var point in metric.GetMetricPoints())
                    {
                        var tags = new Dictionary<string, object?>();
                        foreach (var tag in point.Tags) tags[tag.Key] = tag.Value;

                        var bounds = new List<double>();
                        long sum = 0;
                        if (metric.MetricType == MetricType.Histogram)
                        {
                            foreach (var bucket in point.GetHistogramBuckets())
                            {
                                if (!double.IsPositiveInfinity(bucket.ExplicitBound)) bounds.Add(bucket.ExplicitBound);
                            }
                            sum = point.GetHistogramCount();
                        }
                        else
                        {
                            sum = point.GetSumLong();
                        }

                        Points.Add(new Exported(metric.Name, metric.Temporality, tags, sum, bounds.ToArray()));
                    }
                }

                return ExportResult.Success;
            }
        }

        private static (MessagingMeters Meters, CollectingExporter Exporter) Build(int cardinalityLimit = 20)
        {
            var exporter = new CollectingExporter();
            var meters = new MessagingMeters(target: null, maxServices: 4, cardinalityLimit, metricsEndpoint: null,
                exporter: () => exporter);
            return (meters, exporter);
        }

        private static void Flush(MessagingMeters meters, string service) =>
            meters.For(service)!.Provider!.ForceFlush().Should().BeTrue();

        [Test]
        public void PastTheCardinalityLimit_NewSetsFoldIntoTheOverflowSeries()
        {
            var (meters, exporter) = Build(cardinalityLimit: 5);
            using var _ = meters;
            var sent = meters.For("orders-api")!.Sent;

            for (var i = 0; i < 50; i++)
            {
                sent.Add(1, new KeyValuePair<string, object?>("messaging.destination.name", $"queue-{i}"));
            }

            Flush(meters, "orders-api");
            var points = exporter.Points.Where(p => p.Name == MessagingMeters.SentName).ToList();

            points.Should().HaveCount(5 + 1, "the limit bounds the series a diagram can mint, plus exactly one overflow series");
            points.Should().Contain(p => p.Tags.ContainsKey("otel.metric.overflow"),
                "measurements past the limit are kept in the overflow series, not dropped");
            points.Sum(p => p.Sum).Should().Be(50, "nothing is lost, only folded");
        }

        [Test]
        public void ProcessDuration_UsesTheSemconvBuckets()
        {
            var (meters, exporter) = Build();
            using var _ = meters;
            meters.For("payment-service")!.ProcessDuration.Record(0.2);

            Flush(meters, "payment-service");

            exporter.Points.Single(p => p.Name == MessagingMeters.ProcessDurationName).Bounds
                .Should().Equal(MessagingMeters.DurationBoundaries);
        }

        [Test]
        public void EveryInstrument_IsCumulative()
        {
            // Prometheus-backed stores are cumulative-native; delta reads as zeros there.
            var (meters, exporter) = Build();
            using var _ = meters;
            var service = meters.For("orders-api")!;
            service.Sent.Add(1);
            service.Consumed.Add(1);
            service.ProcessDuration.Record(0.1);

            Flush(meters, "orders-api");

            exporter.Points.Should().HaveCount(3)
                .And.OnlyContain(p => p.Temporality == AggregationTemporality.Cumulative);
        }

        private static IConfiguration Config(params (string Key, string Value)[] values) =>
            new ConfigurationBuilder()
                .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
                .Build();

        private static readonly OtlpTarget Target = new(new Uri("http://127.0.0.1:9"), "");

        [TestCase("false")]
        [TestCase("FALSE")]
        [TestCase("0")]
        [TestCase("off")]
        [TestCase(" no ")]
        public void TheSwitch_TurnsMetricsOff(string value)
        {
            MessagingMetricsSettings.Create(Config(("Otlp:Metrics", value)), Target).Should().BeNull();
        }

        [TestCase(null)]
        [TestCase("true")]
        [TestCase("1")]
        public void TheSwitch_LeavesMetricsOnOtherwise(string? value)
        {
            var config = value is null ? Config() : Config(("Otlp:Metrics", value));
            using var meters = MessagingMetricsSettings.Create(config, Target);
            meters.Should().NotBeNull();
        }

        [Test]
        public void NoTarget_NoMetrics()
        {
            MessagingMetricsSettings.Create(Config(), target: null).Should().BeNull();
        }

        [Test]
        public void TheCaps_AreTheOperators()
        {
            using var meters = MessagingMetricsSettings.Create(
                Config(("Otlp:MetricsMaxServices", "5"), ("Otlp:MetricsCardinalityLimit", "7")), Target)!;

            meters.MaxServices.Should().Be(5);
            meters.CardinalityLimit.Should().Be(7);
        }

        [Test]
        public void TheDefaults_AreTheDocumentedOnes()
        {
            using var meters = MessagingMetricsSettings.Create(Config(), Target)!;

            meters.MaxServices.Should().Be(32);
            meters.CardinalityLimit.Should().Be(20);
        }

        [TestCase("0")]
        [TestCase("-3")]
        [TestCase("lots")]
        public void AnUnusableCap_RefusesStartupByName(string value)
        {
            var act = () => MessagingMetricsSettings.Create(Config(("Otlp:MetricsMaxServices", value)), Target);
            act.Should().Throw<InvalidOperationException>().WithMessage("*Otlp:MetricsMaxServices*");
        }

        [Test]
        public void ReservedServices_AreRead()
        {
            using var meters = MessagingMetricsSettings.Create(
                Config(("Otlp:MetricsReservedServices", "orders-api, payment-service")), Target)!;
            meters.Reserved.Should().BeEquivalentTo("orders-api", "payment-service");
        }

        [Test]
        public void ReservedServices_AreAdmittedPastTheCap()
        {
            // A stranger's diagram that fills the cap first cannot switch the demo's metrics off.
            using var meters = new MessagingMeters(target: null, maxServices: 2, reservedServices: ["orders-api"]);
            meters.For("stranger-a").Should().NotBeNull();
            meters.For("stranger-b").Should().NotBeNull();
            meters.For("stranger-c").Should().BeNull();
            meters.For("orders-api").Should().NotBeNull();
        }

        [Test]
        public void AWildcardName_SpendsNoSlot()
        {
            using var meters = new MessagingMeters(target: null, maxServices: 1);
            meters.For("svc-*").Should().BeNull();
            meters.For("real").Should().NotBeNull("the wildcard name did not take the only slot");
        }

        [Test]
        public void AProviderThatFailsToBuild_NeverFailsTheRun()
        {
            // Metrics are a by-product: a span whose service's provider throws still ends.
            using var meters = new MessagingMeters(target: null, maxServices: 4, cardinalityLimit: 20, metricsEndpoint: null,
                exporter: () => throw new InvalidOperationException("boom"));
            using var pool = new PodTracerPool(target: null, meters);
            var act = () => new Shoebox.Api.Run.TopologyRunner(pool).Run(Shoebox.Api.Topology.MermaidParser.Parse(@"
flowchart LR
  orders[Orders API] --> q[[orders.created]]
  q --> pay[Payment Service]"), 1, "test");

            act.Should().NotThrow();
            meters.ServiceCount.Should().Be(0, "a failed build frees its slot");
        }

        [Test]
        public void AMalformedMetricsEndpoint_IsRefusedAtStartup()
        {
            var act = () => MessagingMetricsSettings.Create(
                Config(("OTEL_EXPORTER_OTLP_METRICS_ENDPOINT", "ftp://nope")), Target);
            act.Should().Throw<InvalidOperationException>();
        }
    }
}
