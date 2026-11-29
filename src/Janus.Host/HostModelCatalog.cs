using System.Text.Json;
using Janus.Runtime;

namespace Janus.Host;

internal sealed class HostModelCatalog(Func<ProviderResolution>? load)
{
    public bool TryList(out string[] modelIds, out string? error)
    {
        var ok = TryLoad(out var resolution, out error);
        modelIds = resolution is null ? [] : ChatClientFactory.ListModelIds(resolution).ToArray();
        return ok;
    }

    public bool TryResolve(string? modelId, out ModelSettings? settings, out string? error)
    {
        settings = null;
        if (!TryLoad(out var resolution, out error))
        {
            return false;
        }

        if (modelId is null)
        {
            return resolution is null || ChatClientFactory.TryResolveDefault(resolution, out settings, out error);
        }

        if (resolution is null)
        {
            error = $"Model '{modelId}' is unavailable in the Host catalog.";
            return false;
        }

        return ChatClientFactory.TryResolveCatalogModel(resolution, modelId, out settings, out error);
    }

    private bool TryLoad(out ProviderResolution? resolution, out string? error)
    {
        try
        {
            resolution = load?.Invoke();
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            resolution = null;
            error = "Could not read the Host model catalog.";
            return false;
        }
    }
}
