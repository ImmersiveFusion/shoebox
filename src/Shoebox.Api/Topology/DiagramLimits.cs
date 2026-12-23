using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Shoebox.Api.Topology;

/// <summary>
/// What /run and /topology/parse will accept at all. RunLimits bounds what a run
/// emits; these bound what the endpoints take in, so a pathological diagram is
/// refused in milliseconds instead of being tokenised, parsed and walked first.
/// A real architecture diagram is 1 to 3 KB with a few dozen nodes, so these are
/// generous by an order of magnitude.
/// </summary>
public static class DiagramLimits
{
    public const int MaxBytes = 16 * 1024;
    public const int MaxNodes = 100;
    public const int MaxEdges = 300;

    /// <summary>
    /// The one path both endpoints use: size in bytes, then parse with the node and edge
    /// limits enforced during parsing, then the final count. On refusal, <paramref name="refusal"/>
    /// is the message returned to the caller as a 400.
    /// </summary>
    public static bool TryParse(string? diagram,
        [NotNullWhen(true)] out Graph? graph,
        [NotNullWhen(false)] out string? refusal)
    {
        graph = null;
        refusal = RejectSource(diagram);
        if (refusal is not null) return false;

        try
        {
            graph = MermaidParser.Parse(diagram ?? string.Empty, MaxNodes, MaxEdges);
        }
        catch (DiagramTooLargeException e)
        {
            refusal = e.Message;
            return false;
        }

        refusal = RejectGraph(graph);
        if (refusal is not null)
        {
            graph = null;
            return false;
        }

        return true;
    }

    /// <summary>
    /// Checked before parsing. Returns the refusal message, or null if the diagram may be parsed.
    /// </summary>
    public static string? RejectSource(string? diagram)
    {
        var bytes = Encoding.UTF8.GetByteCount(diagram ?? string.Empty);
        return bytes <= MaxBytes
            ? null
            : $"diagram too large: {bytes} bytes, limit is {MaxBytes}";
    }

    /// <summary>
    /// Checked after parsing, for the final count. Returns the refusal message, or null if the graph is within limits.
    /// </summary>
    public static string? RejectGraph(Graph graph)
    {
        if (graph.Pods.Count > MaxNodes)
            return NodeRefusal(graph.Pods.Count, MaxNodes);
        if (graph.Calls.Count > MaxEdges)
            return EdgeRefusal(graph.Calls.Count, MaxEdges);
        return null;
    }

    public static string NodeRefusal(int count, int limit) => $"diagram too large: {count} nodes, limit is {limit}";

    public static string EdgeRefusal(int count, int limit) => $"diagram too large: {count} edges, limit is {limit}";
}

/// <summary>
/// Thrown by <see cref="MermaidParser.Parse(string, int, int)"/> the moment a limit is exceeded.
/// The message is the caller-facing refusal.
/// </summary>
public sealed class DiagramTooLargeException(string message) : Exception(message);
