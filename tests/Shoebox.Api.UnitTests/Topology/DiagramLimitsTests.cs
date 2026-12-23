using System.Text;
using FluentAssertions;
using NUnit.Framework;
using Shoebox.Api.Topology;

namespace Shoebox.Api.UnitTests.Topology
{
    [TestFixture]
    public class DiagramLimitsTests
    {
        [Test]
        public void Diagram_Over_The_Byte_Limit_Is_Refused_Before_Parsing()
        {
            var diagram = "flowchart LR\n" + new string('x', DiagramLimits.MaxBytes);
            var bytes = Encoding.UTF8.GetByteCount(diagram);

            DiagramLimits.RejectSource(diagram)
                .Should().Be($"diagram too large: {bytes} bytes, limit is {DiagramLimits.MaxBytes}");
        }

        [Test]
        public void Diagram_Exactly_At_The_Byte_Limit_Is_Accepted()
        {
            var diagram = new string('x', DiagramLimits.MaxBytes);

            DiagramLimits.RejectSource(diagram).Should().BeNull();
        }

        [Test]
        public void Byte_Limit_Counts_UTF8_Bytes_Not_Characters()
        {
            // 'é' is one UTF-16 char but two UTF-8 bytes, so this is under the limit by
            // character count and over it by byte count.
            var diagram = new string('é', DiagramLimits.MaxBytes / 2 + 1);
            var bytes = Encoding.UTF8.GetByteCount(diagram);

            diagram.Length.Should().BeLessThan(DiagramLimits.MaxBytes);
            bytes.Should().BeGreaterThan(DiagramLimits.MaxBytes);
            DiagramLimits.RejectSource(diagram)
                .Should().Be($"diagram too large: {bytes} bytes, limit is {DiagramLimits.MaxBytes}");
        }

        [Test]
        public void Graph_Over_The_Node_Limit_Is_Refused_Once_Parsed()
        {
            var lines = Enumerable.Range(0, DiagramLimits.MaxNodes)
                .Select(i => $"n{i}[S{i}] --> n{i + 1}[S{i + 1}]");
            var graph = MermaidParser.Parse("flowchart LR\n" + string.Join("\n", lines));

            graph.Pods.Count.Should().Be(DiagramLimits.MaxNodes + 1);
            DiagramLimits.RejectGraph(graph)
                .Should().Be($"diagram too large: {DiagramLimits.MaxNodes + 1} nodes, limit is {DiagramLimits.MaxNodes}");
        }

        [Test]
        public void Graph_Over_The_Edge_Limit_Is_Refused_Once_Parsed()
        {
            // Ten nodes, so the node cap is not what trips. Each line is a distinct edge.
            var lines = Enumerable.Range(0, DiagramLimits.MaxEdges + 1)
                .Select(i => $"n{i % 10}[S{i % 10}] -->|call {i}| n{(i + 1) % 10}[S{(i + 1) % 10}]");
            var graph = MermaidParser.Parse("flowchart LR\n" + string.Join("\n", lines));

            graph.Calls.Count.Should().Be(DiagramLimits.MaxEdges + 1);
            DiagramLimits.RejectGraph(graph)
                .Should().Be($"diagram too large: {DiagramLimits.MaxEdges + 1} edges, limit is {DiagramLimits.MaxEdges}");
        }

        [Test]
        public void Parse_Stops_As_Soon_As_The_Node_Limit_Is_Exceeded()
        {
            var lines = Enumerable.Range(0, 1000)
                .Select(i => $"n{i}[S{i}]");

            var act = () => MermaidParser.Parse("flowchart LR\n" + string.Join("\n", lines), DiagramLimits.MaxNodes, DiagramLimits.MaxEdges);

            act.Should().Throw<DiagramTooLargeException>()
                .WithMessage($"diagram too large: * nodes, limit is {DiagramLimits.MaxNodes}");
        }

        [Test]
        public void TryParse_Refuses_An_Oversized_Source_Without_Parsing()
        {
            var diagram = new string('x', DiagramLimits.MaxBytes + 1);
            var bytes = Encoding.UTF8.GetByteCount(diagram);

            var accepted = DiagramLimits.TryParse(diagram, out var graph, out var refusal);

            accepted.Should().BeFalse();
            graph.Should().BeNull();
            refusal.Should().Be($"diagram too large: {bytes} bytes, limit is {DiagramLimits.MaxBytes}");
        }

        [Test]
        public void TryParse_Refuses_A_Small_Source_That_Expands_Past_The_Node_Limit()
        {
            // 16 KB of source expanding into well over 100 nodes is refused during parsing.
            var lines = Enumerable.Range(0, DiagramLimits.MaxNodes + 50)
                .Select(i => $"n{i}[S{i}]");
            var diagram = "flowchart LR\n" + string.Join("\n", lines);

            var accepted = DiagramLimits.TryParse(diagram, out var graph, out var refusal);

            accepted.Should().BeFalse();
            graph.Should().BeNull();
            refusal.Should().Be($"diagram too large: {DiagramLimits.MaxNodes + 1} nodes, limit is {DiagramLimits.MaxNodes}");
        }

        [Test]
        public void Ordinary_Diagram_Is_Accepted()
        {
            var diagram = "flowchart LR\n  api[Orders API] --> db[(Postgres)]";

            DiagramLimits.TryParse(diagram, out var graph, out var refusal).Should().BeTrue();
            refusal.Should().BeNull();
            graph!.Pods.Count.Should().Be(2);
            DiagramLimits.RejectSource(diagram).Should().BeNull();
            DiagramLimits.RejectGraph(graph).Should().BeNull();
        }
    }
}
