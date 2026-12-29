using System.Text.Json;
using Janus.Runtime;

namespace Janus.Host;

public sealed record HostModels(string[] Models, ModelDescriptor[] Descriptors, ModelRoutes? Routes)
{
    public string? CatalogPath { get; init; }
}

internal sealed class HostModelCatalog(Func<ProviderResolution>? load)
{
    public bool HasImageModel(ITurnEngine engine)
    {
        if (!TryLoad(out var resolution, out _) || resolution == null) return false;
        resolution = resolution with { DiscoverModel = null };
        return ChatClientFactory.ListModelDescriptors(resolution).Any(descriptor =>
            descriptor.Capabilities.ImageInput &&
            ChatClientFactory.TryResolveCatalogModel(resolution, descriptor.Id, out var model, out _) &&
            model != null && engine.SupportsImageInput(model, model.Model));
    }

    public bool TryList(out string[] modelIds, out string? error)
    {
        var ok = TryLoad(out var resolution, out error);
        modelIds = resolution is null ? [] : ChatClientFactory.ListModelIds(resolution).ToArray();
        return ok;
    }

    public bool TryListDescriptors(out ModelDescriptor[] descriptors, out string? error)
    {
        var ok = TryLoad(out var resolution, out error);
        descriptors = resolution is null ? [] : ChatClientFactory.ListModelDescriptors(resolution).ToArray();
        return ok;
    }

    public bool TryGetCatalog(out HostModels catalog, out string? error)
    {
        var ok = TryLoad(out var resolution, out error);
        catalog = resolution is null ? new([], [], null) : new(
            ChatClientFactory.ListModelIds(resolution).ToArray(),
            ChatClientFactory.ListModelDescriptors(resolution).ToArray(),
            resolution.Catalog.ModelRoutes) { CatalogPath = resolution.CatalogPath is { } path ? Path.GetFullPath(path) : null };
        return ok;
    }

    public bool SetRoute(string role, string? modelId, out string? error)
    {
        if (!TryLoad(out var resolution, out error))
        {
            return false;
        }
        if (resolution?.CatalogPath is not { } path)
        {
            error = "当前 Host 的模型配置为只读。";
            return false;
        }
        var disableVision = role == "vision" && modelId == ModelRoutes.VisionOff;
        if (modelId is not null && !disableVision && !ChatClientFactory.TryResolveCatalogModel(resolution, modelId, out _, out error))
        {
            return false;
        }
        if (role == "vision" && modelId != null && !disableVision && (!modelId.Contains('/') || ChatClientFactory.ResolveCapabilities(resolution, modelId)?.ImageInput != true))
        {
            error = "此模型未启用图像输入。";
            return false;
        }
        try
        {
            ProviderCatalog.SetModelRoute(role, modelId, path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            error = "无法保存模型设置：" + ex.Message;
            return false;
        }
    }

    public bool TryResolveTurnModel(string? modelId, bool external, out ProviderResolution? resolution, out ModelSettings? settings, out string? error)
    {
        settings = null;
        if (!TryLoad(out resolution, out error))
        {
            return false;
        }

        // External agents use their own model. Only the local summary may need a fallback.
        if (external && resolution?.Catalog.ModelRoutes.Compaction is not null)
        {
            return true;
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
