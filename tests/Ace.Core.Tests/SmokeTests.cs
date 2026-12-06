using Ace.Core.Models;

namespace Ace.Core.Tests;

/// <summary>Scaffold smoke test: the Ace.Core assembly loads and exposes the core model surface.</summary>
public class SmokeTests
{
    [Fact]
    public void CoreAssembly_ExposesFoundationalModels()
    {
        var assembly = typeof(GraphNode).Assembly;

        Assert.Equal("Ace.Core", assembly.GetName().Name);
        // ACE-DC-002 (ADR-010 D2): NodeType grows 17 -> 20 by APPENDING Struct, Enum, Constructor at
        // ordinals 17, 18, 19. The ordinals below are asserted deliberately: the count alone would pass
        // even if an existing member were reordered, which is exactly what ADR-010 forbids
        // (name-serialized enums make a reorder a wire-compatibility break).
        Assert.Equal(20, Enum.GetValues<NodeType>().Length);
        Assert.Equal(17, (int)NodeType.Struct);
        Assert.Equal(18, (int)NodeType.Enum);
        Assert.Equal(19, (int)NodeType.Constructor);
        Assert.Equal(0, (int)NodeType.Repository);
        Assert.Equal(16, (int)NodeType.Configuration);
        Assert.Equal(12, Enum.GetValues<EdgeType>().Length);
        Assert.Equal(3, Enum.GetValues<Confidence>().Length);
    }
}
