namespace Janus.Host.Tests;

public class WorkspacePathTests
{
    [Fact]
    public void CodingRequiresExistingFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "janus-ws-path-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        Assert.True(WorkspacePath.TryAccept("coding", folder, out var accepted, out var error));
        Assert.Equal(folder, accepted);
        Assert.Null(error);
        Assert.False(WorkspacePath.TryAccept("coding", "", out _, out error));
        Assert.Equal(WorkspacePath.MissingFolder, error);
        Assert.False(WorkspacePath.TryAccept("coding", Path.Combine(folder, "missing"), out _, out error));
        Assert.Equal(WorkspacePath.MissingFolder, error);
    }

    [Fact]
    public void CoworkAllowsEmptyAndRequiresFolderWhenSet()
    {
        Assert.True(WorkspacePath.TryAccept("cowork", "", out var accepted, out var error));
        Assert.Equal("", accepted);
        Assert.Null(error);
        var folder = Path.Combine(Path.GetTempPath(), "janus-ws-path-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        Assert.True(WorkspacePath.TryAccept("cowork", folder, out accepted, out error));
        Assert.Equal(folder, accepted);
        Assert.Null(error);
        Assert.False(WorkspacePath.TryAccept("cowork", Path.Combine(folder, "missing"), out _, out error));
        Assert.Equal(WorkspacePath.MissingFolder, error);
    }
}
