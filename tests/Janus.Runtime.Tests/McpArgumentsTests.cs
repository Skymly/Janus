using System.Diagnostics;
using System.Text.Json.Nodes;
using Janus.Runtime;

namespace Janus.Runtime.Tests;

public class McpArgumentsTests
{
    [Fact]
    public void JsonArrayKeepsArgumentsThatContainSpaces()
    {
        var encoded = McpArguments.Encode(new JsonArray("foo bar", "baz"));
        var start = new ProcessStartInfo();
        McpArguments.Apply(start, encoded);
        Assert.Equal("", start.Arguments);
        Assert.Equal(new[] { "foo bar", "baz" }, start.ArgumentList);
    }

    [Fact]
    public void PlainArgumentStringStaysOneArgumentsValue()
    {
        var start = new ProcessStartInfo();
        McpArguments.Apply(start, "foo bar");
        Assert.Equal("foo bar", start.Arguments);
        Assert.Empty(start.ArgumentList);
    }
}
