namespace Janus.Runtime.Tests;

public class ReviewRoutingTests
{
    [Fact]
    public void MissingCredentialsNeverImplicitlyEnableDemo()
    {
        var source = ProviderResolution.Isolated(new Dictionary<string, string?>());
        Assert.IsType<ConfigErrorTurnEngine>(ChatClientFactory.CreateEngine(false, null, source));
    }

    [Fact]
    public void LiveTestResolvesOnlyItsIntendedEndpoint()
    {
        var model = MiniMaxLiveTests.ResolveLiveModel(k => k == "MiniMax" ? "fixture" : "unrelated");
        Assert.Equal("fixture", model.ApiKey);
        Assert.Equal(ChatClientFactory.MiniMaxBaseUrl, model.BaseUrl);
    }

    [Fact]
    public void SavedMainRouteWinsOverAutomaticProviderAndEndpoint()
    {
        var env = new Dictionary<string,string?> { ["JANUS_PROVIDER"]="explicit", ["JANUS_BASE_URL"]="https://explicit.invalid", ["JANUS_MODEL"]="beta" };
        ProviderDefinition Define(string id, string model) => new(id, id, "https://" + id + ".invalid", "dummy", [], model,
            new Dictionary<string, ProviderModel> { [model] = new(model, null) });
        var catalog = new ProviderCatalog(null, null, new Dictionary<string, ProviderDefinition> {
            ["saved"] = Define("saved", "alpha"), ["explicit"] = Define("explicit", "beta") });
        var explicitModel = ChatClientFactory.Resolve(ProviderResolution.Isolated(env, catalog));
        Assert.Equal("beta", explicitModel!.Model);
        var saved = ChatClientFactory.Resolve(ProviderResolution.Isolated(env, catalog with { ModelRoutes = new("saved/alpha") }));
        Assert.Equal("alpha", saved!.Model);
        Assert.Equal("https://saved.invalid", saved.BaseUrl);
    }
}
