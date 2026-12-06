using System.Text.Json;
using Ace.Core.Extraction;
using Ace.Core.Indexing;
using Ace.Core.Models;
using Ace.Core.Platform;

namespace Ace.Core.Graph;

/// <summary>
/// Policy governing graph loading staleness checks (REQ-DC001-41).
/// </summary>
public sealed record GraphLoadPolicy(
    int CurrentSchemaVersion,
    string CurrentAnalyzerVersion,
    string RepositoryRoot);

/// <summary>
/// JSON persistence for the code graph at <c>&lt;repo&gt;/.ace/graph.json</c>
/// (camelCase per §9). Writes go through a temp file + rename so a failed write
/// preserves the previous valid graph (SRS §17).
/// </summary>
/// <remarks>
/// ACE-DC-002 Phase A (design §1.4, §2.2 rule 1): this class <b>is</b> the stage-7
/// <see cref="IGraphRepository"/> — no wrapper or adapter type. The interface is satisfied by adding
/// <see cref="Load(string, GraphLoadPolicy, string)"/>, <see cref="Exists"/> and <see cref="Delete"/>;
/// the pre-existing <c>LoadGraph</c>/<c>Save</c>/<c>Load(ICodeGraph)</c> members keep their exact
/// signatures and semantics because production call sites are unchanged in this slice.
/// </remarks>
public sealed class JsonGraphStore : IGraphRepository
{
    private static readonly JsonSerializerOptions SerializerOptions = CreateSerializerOptions();

    private readonly IFileSystemService _fileSystem;

    public JsonGraphStore(IFileSystemService fileSystem)
    {
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
    }

    /// <summary>Path of the graph file for a repository root.</summary>
    public static string GetGraphPath(string repositoryRoot, string indexDirectory = ".ace")
        => Path.Combine(repositoryRoot, indexDirectory, "graph.json");

    /// <summary>Loads the persisted graph as ICodeGraph, or null when absent or corrupt (SRS §17).</summary>
    public ICodeGraph? Load(string repositoryRoot, string indexDirectory = ".ace")
    {
        var document = LoadDocument(repositoryRoot, indexDirectory);
        if (document is null)
        {
            return null;
        }

        var graph = new InMemoryCodeGraph();
        foreach (var node in document.Nodes ?? [])
        {
            graph.AddNode(node);
        }

        foreach (var edge in document.Edges ?? [])
        {
            graph.AddEdge(edge);
        }

        return graph;
    }

    /// <summary>
    /// Loads a RelationshipGraph with full metadata validation and staleness detection.
    /// Returns null if the graph should be rebuilt (schema mismatch, analyzer mismatch, foreign repo, corrupt).
    /// </summary>
    public RelationshipGraph? LoadGraph(string repositoryRoot, GraphLoadPolicy policy, string indexDirectory = ".ace")
    {
        var document = LoadDocument(repositoryRoot, indexDirectory);
        if (document is null)
        {
            return null;
        }

        // Schema version gate (ADR-004)
        if (document.Metadata is not null && document.Metadata.SchemaVersion != policy.CurrentSchemaVersion)
        {
            return null;
        }

        // Analyzer version gate
        if (document.Metadata is not null &&
            !string.Equals(document.Metadata.AnalyzerVersion, policy.CurrentAnalyzerVersion, StringComparison.Ordinal))
        {
            return null;
        }

        // Legacy graph (no metadata block) loads with defaults and is flagged stale → rebuild
        var graph = new InMemoryCodeGraph();
        foreach (var node in document.Nodes ?? [])
        {
            graph.AddNode(node);
        }

        foreach (var edge in document.Edges ?? [])
        {
            graph.AddEdge(edge);
        }

        if (document.Metadata is null)
        {
            // Legacy file: construct synthetic metadata (stale → caller rebuilds)
            var legacyMeta = new GraphMetadata
            {
                GraphId = string.Empty,
                RepositoryRoot = repositoryRoot,
                RepositoryRevision = "unknown",
                AnalyzerVersion = "unknown",
                SchemaVersion = GraphSchema.CurrentVersion,
                BuiltAtUtc = DateTime.MinValue,
                NodeCount = (document.Nodes ?? []).Count,
                EdgeCount = (document.Edges ?? []).Count
            };
            return RelationshipGraph.Create(graph, legacyMeta);
        }

        return RelationshipGraph.Create(graph, document.Metadata);
    }

    /// <summary>Persists the graph atomically (temp file + rename).</summary>
    public void Save(ICodeGraph graph, string repositoryRoot, string indexDirectory = ".ace")
    {
        ArgumentNullException.ThrowIfNull(graph);

        var document = new GraphDocument
        {
            Repository = repositoryRoot,
            Nodes = graph.GetNodes().OrderBy(n => n.Id, StringComparer.Ordinal).ToList(),
            Edges = SortEdges(graph.GetEdges()),
        };

        SaveDocument(document, repositoryRoot, indexDirectory);
    }

    /// <summary>Persists a RelationshipGraph snapshot with full metadata block.</summary>
    public void Save(RelationshipGraph graph, string repositoryRoot, string indexDirectory = ".ace")
    {
        ArgumentNullException.ThrowIfNull(graph);

        // Collect annotated edges from the aggregate index (these carry RelationshipId)
        var annotatedEdges = new List<GraphEdge>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kvp in graph.OutgoingIndex)
        {
            foreach (var edge in kvp.Value)
            {
                if (edge.RelationshipId is not null && seen.Add(edge.RelationshipId))
                {
                    annotatedEdges.Add(edge);
                }
            }
        }

        var document = new GraphDocument
        {
            Repository = repositoryRoot,
            Metadata = graph.Metadata,
            Nodes = graph.Nodes.OrderBy(n => n.Id, StringComparer.Ordinal).ToList(),
            Edges = annotatedEdges
                .OrderBy(e => e.RelationshipId, StringComparer.Ordinal)
                .ToList(),
        };

        SaveDocument(document, repositoryRoot, indexDirectory);
    }

    /// <summary>
    /// Stage-7 contract entry point (design §2.2): loads the persisted snapshot under the staleness gates,
    /// or <c>null</c> when it must be rebuilt. Delegates to <see cref="LoadGraph"/> so behaviour is
    /// byte-for-byte the production path the facade already uses.
    /// </summary>
    /// <param name="repositoryRoot">Absolute repository root.</param>
    /// <param name="policy">Staleness gates (schema-major, analyzer, revision).</param>
    /// <param name="indexDirectory">Repository-relative artefact directory, default <c>.ace</c>.</param>
    public RelationshipGraph? Load(string repositoryRoot, GraphLoadPolicy policy, string indexDirectory = ".ace")
        => LoadGraph(repositoryRoot, policy, indexDirectory);

    /// <summary>
    /// True when a graph artefact is present for the repository. Absence is a normal state (first run),
    /// never an error, and is reported through <c>AceStatus</c> rather than an exception.
    /// </summary>
    /// <param name="repositoryRoot">Absolute repository root.</param>
    /// <param name="indexDirectory">Repository-relative artefact directory, default <c>.ace</c>.</param>
    public bool Exists(string repositoryRoot, string indexDirectory = ".ace")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        return _fileSystem.FileExists(GetGraphPath(repositoryRoot, indexDirectory));
    }

    /// <summary>
    /// Explicitly removes the graph artefact (design §2.2, ADR-012 D4). Reserved for repair commands: a
    /// rejected or stale artefact is never auto-deleted, because the previous valid graph is the rollback
    /// target. A delete that fails for I/O reasons reports <c>false</c> instead of throwing.
    /// </summary>
    /// <param name="repositoryRoot">Absolute repository root.</param>
    /// <param name="indexDirectory">Repository-relative artefact directory, default <c>.ace</c>.</param>
    /// <returns>True when an artefact was present and removed.</returns>
    public bool Delete(string repositoryRoot, string indexDirectory = ".ace")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryRoot);
        var path = GetGraphPath(repositoryRoot, indexDirectory);
        if (!_fileSystem.FileExists(path))
        {
            return false;
        }

        try
        {
            // Same direct-File precedent as the temp cleanup in SaveDocument: IFileSystemService has no
            // delete member and widening it is outside this slice's permitted files.
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private GraphDocument? LoadDocument(string repositoryRoot, string indexDirectory)
    {
        var path = GetGraphPath(repositoryRoot, indexDirectory);
        if (!_fileSystem.FileExists(path))
        {
            return null;
        }

        try
        {
            var json = _fileSystem.ReadAllText(path);
            var document = JsonSerializer.Deserialize<GraphDocument>(json, SerializerOptions);
            if (document is null)
            {
                return null;
            }

            // A graph stamped for a different repository root is treated as absent →
            // rebuild (SRS §17). Legacy graphs without a stamp are still accepted.
            if (!string.IsNullOrEmpty(document.Repository) &&
                !RepositoryIndex.IsSamePath(document.Repository, repositoryRoot))
            {
                return null;
            }

            return document;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void SaveDocument(GraphDocument document, string repositoryRoot, string indexDirectory)
    {
        var destination = GetGraphPath(repositoryRoot, indexDirectory);
        _fileSystem.CreateDirectory(Path.GetDirectoryName(destination)!);

        var tempPath = destination + ".tmp." + Guid.NewGuid().ToString("N")[..8];
        try
        {
            var json = JsonSerializer.Serialize(document, SerializerOptions);
            _fileSystem.WriteAllText(tempPath, json);
            _fileSystem.ReplaceFile(tempPath, destination);
        }
        finally
        {
            if (_fileSystem.FileExists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Best effort only; a leftover temp file is harmless.
                }
            }
        }
    }

    /// <summary>Sort edges by RelationshipId (null-safe fallback to SourceId→Type→TargetId) for determinism.</summary>
    private static List<GraphEdge> SortEdges(IEnumerable<GraphEdge> edges)
        => edges
            .OrderBy(e => e.RelationshipId ?? RelationshipGraph.ComputeRelationshipId(e.SourceId, e.Type, e.TargetId), StringComparer.Ordinal)
            .ToList();

    private static JsonSerializerOptions CreateSerializerOptions()
    {
        // AceJson conventions (camelCase, enums as strings, nulls omitted) with
        // indentation for human inspection of .ace artifacts.
        var options = new JsonSerializerOptions(AceJson.Options)
        {
            WriteIndented = true,
        };

        return options;
    }

    internal sealed class GraphDocument
    {
        /// <summary>Repository root the graph was built for (validated on load).</summary>
        public string? Repository { get; set; }

        /// <summary>Metadata block; absent on legacy files (REQ-DC001-40).</summary>
        public GraphMetadata? Metadata { get; set; }

        public List<GraphNode>? Nodes { get; set; }

        public List<GraphEdge>? Edges { get; set; }
    }
}
