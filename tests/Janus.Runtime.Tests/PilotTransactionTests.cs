namespace Janus.Runtime.Tests;

public class PilotTransactionTests
{
    [Fact]
    public void InvalidCatalogCannotChangeKeyAndFailedKeyRestoresCatalog()
    {
        using var temp = new TempWorkspace();
        var path = Path.Combine(temp.FullName,"providers.json");
        var keys = Path.Combine(temp.FullName,"keys");
        var models = new Dictionary<string,ProviderModel> { ["demo"] = new("demo",null) };
        void Save(string root) => ProviderCatalog.SavePilotWithKey("deepseek","demo",models,path,"test-new",root);
        if (OperatingSystem.IsWindows()) Assert.True(PilotKeyStore.TrySave(keys,"deepseek","test-old",out _));
        File.WriteAllText(path,"{\"pilotModels\":false}");
        Assert.Throws<System.Text.Json.JsonException>(()=>Save(keys));
        if (OperatingSystem.IsWindows()) Assert.Equal("test-old",PilotKeyStore.Read(keys,"deepseek"));
        var blocked = Path.Combine(temp.FullName,"blocked");
        File.WriteAllText(blocked,"file");
        File.WriteAllText(path,"{  }");
        Assert.Throws<IOException>(()=>Save(blocked));
        Assert.Equal("{  }",File.ReadAllText(path));
        if (OperatingSystem.IsWindows())
        {
            Save(keys);
            Assert.Equal("test-new",PilotKeyStore.Read(keys,"deepseek"));
            Assert.Contains("demo",File.ReadAllText(path));
        }
    }
}
