using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Janus.Host;
using Janus.Runtime;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Janus.Protocols.Acp.Tests;

public sealed class AcpMediaTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("janus-acp-media-");
    private readonly Capture _model = new();
    private static readonly byte[] Red = Png(SKColors.Red);
    private static readonly byte[] Blue = Png(SKColors.Blue);

    private static void AssertNoImages(string jsonLines)
    {
        static string Fields(string line) =>
            JsonNode.Parse(line)!.ToJsonString(new System.Text.Json.JsonSerializerOptions
            { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        var decoded = string.Join("\n", jsonLines.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Fields));
        foreach (var image in new[] { Red, Blue })
        {
            var payload = Convert.ToBase64String(image);
            Assert.Contains(payload, Fields(System.Text.Json.JsonSerializer.Serialize(new { payload })));
            Assert.DoesNotContain(payload, decoded);
        }
    }

    public void Dispose() => _root.Delete(true);

    private static byte[] Png(SKColor color)
    {
        using var bitmap = new SKBitmap(2, 3);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static object Image(byte[] bytes) => new
    {
        type = "image", mimeType = "image/png", data = Convert.ToBase64String(bytes), uri = "file:///private-source"
    };

    private static object Text(string text) => new { type = "text", text };
    private static object Resource(string text) => new { type = "resource", resource = new { uri = "file:///note", text } };
    private static object Link => new { type = "resource_link", name = "ref", uri = "file:///README.md" };
    private static ProviderResolution Providers() => ProviderResolution.Isolated(new Dictionary<string, string?>(),
        ProviderCatalog.Parse("""
            {"model":"local/eyes","providers":{"local":{"baseUrl":"http://localhost:1234/v1",
              "models":{"eyes":{"imageInput":true,"fast":{"fastModel":"text"}},"text":{}}}}}
            """));

    private static async Task<string> OpenAsync(AcpPipeFixture pipe)
    {
        var initialized = await pipe.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.True(initialized["agentCapabilities"]!["promptCapabilities"]!["image"]?.GetValue<bool>() == true);
        Assert.Null(initialized["agentCapabilities"]!["promptCapabilities"]!["audio"]);
        var created = await pipe.RequestAsync("session/new", new { cwd = pipe.Workspace, mcpServers = Array.Empty<object>() });
        return created["sessionId"]!.GetValue<string>();
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task AllowAsync(AcpPipeFixture pipe, JsonObject message, string option = "allow_once")
    {
        var permission = message["params"]!;
        Assert.Contains("local/eyes", permission["toolCall"]!["title"]!.GetValue<string>());
        Assert.Equal(["allow_once", "reject_once"], permission["options"]!.AsArray().Select(o => o!["optionId"]!.GetValue<string>()));
        await pipe.RespondAsync(message["id"], new { outcome = new { outcome = "selected", optionId = option } });
    }

    private static async Task<int> AllowUntilDoneAsync(AcpPipeFixture pipe, Task<JsonObject> pending)
    {
        int count = 0;
        while (!pending.IsCompleted)
        {
            JsonObject request;
            try { request = await pipe.WaitForAsync(IsPermission, TimeSpan.FromMilliseconds(100)); }
            catch (TimeoutException) { continue; }
            count++;
            await AllowAsync(pipe, request);
        }
        Assert.Equal("end_turn", (await pending)["stopReason"]!.GetValue<string>());
        return count;
    }

    private static bool IsPermission(JsonObject message) => message["method"]?.GetValue<string>() == "session/request_permission";

    private static void AssertImage(AIContent part, byte[] expected)
    {
        var image = Assert.IsType<DataContent>(part);
        Assert.Equal("image/png", image.MediaType);
        Assert.Equal(expected, image.Data.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrderedBlocksReachModelWithPerImageConsentAndNoPersistentPayload(bool attached)
    {
        var engine = new CodingLiteTurnEngine(_model);
        var port = FreePort();
        var workspace = _root.CreateSubdirectory("ws").FullName;
        string id;
        await using (var owner = attached ? await LocalAhp.ListenAsync(_root.FullName, engine, port, providers: Providers) : null)
        await using (var pipe = attached ? await AcpPipeFixture.AttachAsync(_root.FullName, workspace, port)
            : AcpPipeFixture.Start(_root.FullName, engine, Providers))
        {
            Assert.Equal(!attached, pipe.OwnsHost);
            id = await OpenAsync(pipe);
            object[] blocks = [Text("before"), Image(Red), Resource("embedded"), Image(Blue), Link, Text("after")];
            var pending = pipe.RequestAsync("session/prompt", new { sessionId = id, prompt = blocks });
            var permissions = await AllowUntilDoneAsync(pipe, pending);
            var actual = Assert.Single(_model.Inputs);
            Assert.Equal(2, actual.OfType<DataContent>().Count());
            Assert.Equal(2, permissions);
            Assert.Collection(actual,
                p => Assert.Equal("before", Assert.IsType<TextContent>(p).Text),
                p => AssertImage(p, Red),
                p => Assert.Equal("embedded", Assert.IsType<TextContent>(p).Text),
                p => AssertImage(p, Blue),
                p => Assert.Equal("ref (file:///README.md)", Assert.IsType<TextContent>(p).Text),
                p => Assert.Equal("after", Assert.IsType<TextContent>(p).Text));
            Assert.Single(pipe.Client.FindSession(id)!.Turns);
        }
        var log = File.ReadAllText(Path.Combine(_root.FullName, "rollout.jsonl"));
        AssertNoImages(log);
        Assert.DoesNotContain("private-source", log);
        Assert.DoesNotContain("embedded", log);
        await using var restarted = new JanusHost(_root.FullName, new CodingLiteTurnEngine(_model), Providers);
        var turn = Assert.Single(restarted.FindSession(id)!.Turns);
        Assert.False(restarted.TryRecoverTurn(id, turn.Id, true, out var error));
        Assert.Contains("图片", error);
        Assert.Single(_model.Inputs);
    }

    private static byte[] Wav(int hz)
    {
        using var file = new MemoryStream();
        using var writer = new BinaryWriter(file, Encoding.ASCII);
        const int rate = 8000, frames = rate / 10;
        writer.Write("RIFF"u8);
        writer.Write(36 + 2 * frames);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(2 * frames);
        for (int i = 0; i < frames; i++)
            writer.Write((short)(12000 * Math.Sin(2 * Math.PI * i * hz / rate)));
        return file.ToArray();
    }

    private static Task<JsonObject> Prompt(AcpPipeFixture pipe, string sessionId, params object[] prompt) =>
        pipe.RequestAsync("session/prompt", new { sessionId, prompt });

    [Fact]
    public async Task InvalidOrUnsupportedBlocksRejectTheWholePromptBeforeStartingATurn()
    {
        await using var pipe = AcpPipeFixture.Start(_root.FullName, new CodingLiteTurnEngine(_model), Providers);
        var id = await OpenAsync(pipe);
        async Task Reject(string message, params object[] prompt)
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Prompt(pipe, id, prompt));
            Assert.Contains("-32602", ex.Message);
            Assert.Contains(message, ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("private", ex.Message);
            Assert.Empty(pipe.Client.FindSession(id)!.Turns);
            Assert.Empty(_model.Inputs);
        }

        Assert.False(Wav(440).SequenceEqual(Wav(880)));
        foreach (var hz in new[] { 440, 880 })
        {
            var audio = new { type = "audio", mimeType = "audio/wav", data = Convert.ToBase64String(Wav(hz)) };
            await Reject("audio", audio);
            await Reject("audio", Text("private"), Image(Red), audio);
        }
        var blob = new { type = "resource", resource = new { uri = "file:///private", blob = Convert.ToBase64String(Blue) } };
        await Reject("blob", blob);
        await Reject("blob", Text("private"), blob);
        await Reject("blob", new { type = "resource", resource = new { uri = "file:///private", text = "private", blob = "YQ==" } });
        await Reject("Base64", Text("private"), new { type = "image", mimeType = "image/png", data = "private!!" });
        await Reject("image", new { type = "image", mimeType = "image/png", data = 3 });
        await Reject("image/png", new { type = "image", mimeType = "image/svg+xml", data = Convert.ToBase64String(Red) });
        await Reject("PNG", Image(Wav(440)));
        await Reject("PNG", Image(Red[..^1]));
        await Reject("PNG", Image([.. Red[..12], .. new byte[30], .. Red[^12..]]));
        await Reject("2 MiB", Image(new byte[2 * 1024 * 1024 + 1]));
        await Reject("2 MiB", Image(Blue), Image(new byte[2 * 1024 * 1024]));
        await Reject("budget", Enumerable.Repeat(Image(Red), 9).ToArray());
        await Reject("block count", [Image(Red), .. Enumerable.Repeat(Text("t"), 64)]);
        await Reject("block count", [Image(Red), .. Enumerable.Repeat(Text(""), 64)]);
        await Reject("too much text", Text(new string('a', 131073)), Image(Red));
        await Reject("unsupported", Text("private"), new { type = "unknown" });

        Assert.Equal("end_turn", (await Prompt(pipe, id, Text("plain")))["stopReason"]!.GetValue<string>());
        Assert.Equal("plain", Assert.IsType<TextContent>(Assert.Single(Assert.Single(_model.Inputs))).Text);
        await Prompt(pipe, id, Text("one"), Link, Resource("three"));
        Assert.Equal("one\nref (file:///README.md)\nthree", Assert.IsType<TextContent>(Assert.Single(_model.Inputs.Last())).Text);
    }

    [Fact]
    public async Task InlineDataInAResourceLinkCannotBypassConsentOrReachHistory()
    {
        await using var pipe = AcpPipeFixture.Start(_root.FullName, new CodingLiteTurnEngine(_model), Providers);
        var id = await OpenAsync(pipe);
        var url = " \tDaTa:image/png;base64," + Convert.ToBase64String(Red);
        var link = new { type = "resource_link", name = "private", uri = url };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Prompt(pipe, id, Text("before"), link));
        Assert.Contains("-32602", error.Message);
        Assert.DoesNotContain("private", error.Message);
        Assert.Empty(pipe.Client.FindSession(id)!.Turns);
        Assert.Empty(_model.Inputs);
        AssertNoImages(File.ReadAllText(Path.Combine(_root.FullName,"rollout.jsonl")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OverlongFramesRetainTheRpcIdAndLeaveThePipeUsable(bool trailingId)
    {
        await using var pipe = AcpPipeFixture.Start(_root.FullName, new CodingLiteTurnEngine(_model), Providers);
        var id = await OpenAsync(pipe);
        const string idField = "\"id\":\"oversized\"";
        var prefix = trailingId ? "" : idField + ",";
        var suffix = trailingId ? "," + idField : "";
        await pipe.SendRawAsync("{\"jsonrpc\":\"2.0\"," + prefix + "\"method\":\"session/prompt\",\"params\":{\"id\":123,\"sessionId\":\""
            + id + "\",\"prompt\":[{\"type\":\"image\",\"mimeType\":\"image/png\",\"data\":\""
            + new string('A', 4 * 1024 * 1024 + 1) + "\"}]}" + suffix + "}");
        var message = await pipe.WaitForAsync(m => m["error"] != null);
        Assert.Equal(-32602, message["error"]!["code"]!.GetValue<int>());
        Assert.Equal("oversized", message["id"]?.GetValue<string>());
        Assert.Empty(pipe.Client.FindSession(id)!.Turns);
        Assert.Equal("end_turn", (await Prompt(pipe, id, Text("ok")))["stopReason"]!.GetValue<string>());
        Assert.Single(_model.Inputs);
    }

    [Theory]
    [InlineData("credentials")]
    [InlineData("missing-endpoint")]
    [InlineData("invalid-endpoint")]
    [InlineData("fixed")]
    [InlineData("wrapped")]
    public async Task ModelCatalogMetadataAloneDoesNotEnableImages(string mismatch)
    {
        using var client = ChatClientFactory.CreateChatClient(new ModelSettings("local", "text", "http://127.0.0.1:1/v1", "local"));
        ProviderResolution Routes()
        {
            if (mismatch is "fixed" or "wrapped") return Providers();
            var baseUrl = mismatch switch
            {
                "credentials" => "https://example.test/v1",
                "missing-endpoint" => null,
                _ => "file:///invalid"
            };
            var apiKey = mismatch == "credentials" ? null : "fixture";
            var cloud = new { baseUrl, apiKey, models = new { eyes = new { imageInput = true } } };
            return ProviderResolution.Isolated(new Dictionary<string, string?>(), ProviderCatalog.Parse(
                System.Text.Json.JsonSerializer.Serialize(new { model = "cloud/eyes", providers = new { cloud } })));
        }
        IChatClient transport = mismatch switch
        {
            "wrapped" => new ForwardingClient(client),
            "fixed" => client,
            _ => _model
        };
        await using var pipe = AcpPipeFixture.Start(_root.FullName, new CodingLiteTurnEngine(transport), Routes);
        var initialized = await pipe.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Null(initialized["agentCapabilities"]!["promptCapabilities"]!["image"]);
        var created = await pipe.RequestAsync("session/new", new { cwd = pipe.Workspace, mcpServers = Array.Empty<object>() });
        var id = created["sessionId"]!.GetValue<string>();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Prompt(pipe, id, Image(Red)));
        Assert.Contains("image", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(pipe.Client.FindSession(id)!.Turns);
        Assert.Equal(0, pipe.PermissionCount);
    }

    private sealed class ForwardingClient(IChatClient client) : DelegatingChatClient(client);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFixedClientCannotSendToAProjectThatHasSinceChangedInTheCatalog(bool initiallyEmpty)
    {
        var headers = new Dictionary<string, string>();
        if (!initiallyEmpty) headers["OpenAI-Project"] = "first";
        var local = new { baseUrl = "http://127.0.0.1:1/v1", headers, models = new { eyes = new { imageInput = true } } };
        ProviderResolution Routes() => ProviderResolution.Isolated(new Dictionary<string, string?>(),
            ProviderCatalog.Parse(System.Text.Json.JsonSerializer.Serialize(new { model = "local/eyes", providers = new { local } })));
        // A caller may supply its own header dictionary, even when it starts empty.
        var settings = ChatClientFactory.Resolve(Routes())! with { Headers = headers };
        using var client = ChatClientFactory.CreateChatClient(settings);
        await using var pipe = AcpPipeFixture.Start(_root.FullName, new CodingLiteTurnEngine(client), Routes);
        var id = await OpenAsync(pipe);
        headers["OpenAI-Project"] = "second";
        Assert.Equal("second", ChatClientFactory.Resolve(Routes())!.Headers!["OpenAI-Project"]);
        var pending = Prompt(pipe, id, Image(Red));
        await pipe.RequestAsync("session/list", new { });
        Assert.Empty(pipe.Client.FindSession(id)!.Turns);
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
        Assert.Contains("image input", rejected.Message);
        Assert.Equal(0, pipe.PermissionCount);
    }

    [Theory]
    [InlineData(false, "http://127.0.0.1:2/v1")]
    [InlineData(true, "http://127.0.0.1:2/v1")]
    [InlineData(false, "http://127.0.0.1:1/v1//")]
    public async Task ADefaultEndpointOverrideDoesNotInheritTheCatalogsImageConsent(bool fast, string endpoint)
    {
        var catalog = ProviderCatalog.Parse("""
            {"model":"local/eyes","providers":{"local":{"baseUrl":"http://127.0.0.1:1/v1",
              "models":{"eyes":{"imageInput":true,"fast":{"fastModel":"speed"}},"speed":{"imageInput":true}}}}}
            """);
        ProviderResolution Routes() => ProviderResolution.Isolated(new Dictionary<string, string?>
            { ["JANUS_BASE_URL"] = endpoint }, catalog);
        await using var pipe = AcpPipeFixture.Start(_root.FullName, new CodingLiteTurnEngine(_model), Routes);
        var id = await OpenAsync(pipe);
        Assert.Null(pipe.Client.FindSession(id)!.ModelOrNull);
        Assert.Equal(endpoint, ChatClientFactory.Resolve(Routes())!.BaseUrl);
        Assert.True(pipe.Client.SetSessionModelOptions(id, null, null, fast, out var error), error);
        var pending = Prompt(pipe, id, Image(Red));
        await pipe.RequestAsync("session/list", new { });
        Assert.Empty(pipe.Client.FindSession(id)!.Turns);
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
        Assert.Contains("image input", rejected.Message);
        Assert.Equal(0, pipe.PermissionCount);
        Assert.Empty(_model.Inputs);
        // An explicit selection binds the approved catalog endpoint.
        Assert.True(pipe.Client.SetSessionModel(id, "local/eyes", out error), error);
        Assert.True(pipe.Client.SetSessionModelOptions(id, null, null, false, out error), error);
        Assert.Equal(1, await AllowUntilDoneAsync(pipe, Prompt(pipe, id, Image(Blue))));
        AssertImage(Assert.Single(Assert.Single(_model.Inputs)), Blue);
    }

    [Fact]
    public async Task ATextOnlySelectionOrFastVariantCannotTakeAPicture()
    {
        await using var pipe = AcpPipeFixture.Start(_root.FullName, new CodingLiteTurnEngine(_model), Providers);
        var id = await OpenAsync(pipe);
        Assert.True(pipe.Client.SetSessionModel(id, "local/text", out var error), error);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Prompt(pipe, id, Text("private"), Image(Red)));
        Assert.Contains("image input", ex.Message);
        Assert.True(pipe.Client.SetSessionModel(id, "local/eyes", out error), error);
        Assert.True(pipe.Client.SetSessionModelOptions(id, null, null, true, out error), error);
        ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Prompt(pipe, id, Image(Blue)));
        Assert.Contains("image input", ex.Message);
        Assert.Empty(pipe.Client.FindSession(id)!.Turns);
        Assert.Empty(_model.Inputs);
    }

    [Theory]
    [InlineData("default", "reject_once")]
    [InlineData("bypass", "allow_always")]
    [InlineData("auto", "reject_once")]
    [InlineData("assist", "allow_turn")]
    public async Task NoPixelsOrTextSentUntilEveryImageGetsExplicitSingleUseConsent(string policy, string decision)
    {
        await using var pipe = AcpPipeFixture.Start(_root.FullName, new CodingLiteTurnEngine(_model), Providers);
        var id = await OpenAsync(pipe);
        Assert.True(pipe.Client.SetSessionApprovalPolicy(id, policy, out var error), error);
        var first = Prompt(pipe, id, Image(Red), Text("private"), Image(Blue));
        await AllowAsync(pipe, await pipe.WaitForAsync(IsPermission));
        var next = await pipe.WaitForAsync(IsPermission);
        Assert.Empty(_model.Inputs);
        await AllowAsync(pipe, next, decision);
        Assert.Equal("refusal", (await first)["stopReason"]!.GetValue<string>());
        Assert.Empty(_model.Inputs);
        Assert.Equal(1, await AllowUntilDoneAsync(pipe, Prompt(pipe, id, Image(Blue))));
        AssertImage(Assert.Single(Assert.Single(_model.Inputs)), Blue);
        Assert.DoesNotContain("private", File.ReadAllText(Path.Combine(_root.FullName, "rollout.jsonl")));
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("drop")]
    [InlineData("consume")]
    [InlineData("model-change")]
    public async Task AttachedQueueKeepsPayloadBoundToItsSlotAndRechecksTheRoute(string action)
    {
        var port = FreePort();
        var workspace = _root.CreateSubdirectory("ws").FullName;
        await using var owner = await LocalAhp.ListenAsync(_root.FullName, new CodingLiteTurnEngine(_model), port, providers: Providers);
        await using var pipe = await AcpPipeFixture.AttachAsync(_root.FullName, workspace, port);
        var id = await OpenAsync(pipe);
        var first = Prompt(pipe, id, Image(Blue));
        var gate = await pipe.WaitForAsync(IsPermission);
        var second = Prompt(pipe, id, Image(Red));
        var text = Prompt(pipe, id, Text("plain"));
        var last = Prompt(pipe, id, Image(Blue));
        await pipe.RequestAsync("session/list", new { }); // inbound barrier
        var queued = owner.Client.FindSession(id)!.QueuedText;
        Assert.Equal(3, queued.Length);
        Assert.Equal(queued[0], queued[2]);
        Assert.Empty(_model.Inputs);
        var log = File.ReadAllText(Path.Combine(_root.FullName, "rollout.jsonl"));
        AssertNoImages(log);
        if (action == "cancel")
        {
            await pipe.NotifyAsync("session/cancel", new { sessionId = id });
            foreach (var pending in new[] { first, second, text, last })
                Assert.Equal("cancelled", (await pending)["stopReason"]!.GetValue<string>());
            await AllowAsync(pipe, gate); // stale reply must not grant a later transfer
            Assert.Empty(_model.Inputs);
            Assert.Empty(owner.Client.FindSession(id)!.QueuedText);
            Assert.Equal(1, await AllowUntilDoneAsync(pipe, Prompt(pipe, id, Image(Red))));
            AssertImage(Assert.Single(Assert.Single(_model.Inputs)), Red);
            return;
        }
        if (action == "drop")
        {
            await pipe.RequestAsync("session/drop_queue", new { sessionId = id });
            Assert.Equal("cancelled", (await second)["stopReason"]!.GetValue<string>());
        }
        if (action == "model-change")
            Assert.True(owner.Client.SetSessionModel(id, "local/text", out var error), error);
        await AllowAsync(pipe, gate);
        Assert.Equal("end_turn", (await first)["stopReason"]!.GetValue<string>());
        if (action == "model-change")
        {
            foreach (var pending in new[] { second, last })
            {
                var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
                Assert.Contains("-32000", rejected.Message);
                Assert.Contains("image input", rejected.Message);
                Assert.Contains("model", rejected.Message);
            }
            Assert.Equal(1, pipe.PermissionCount);
        }
        else
        {
            if (action == "consume")
            {
                await AllowAsync(pipe, await pipe.WaitForAsync(IsPermission));
                Assert.Equal("end_turn", (await second)["stopReason"]!.GetValue<string>());
            }
            await AllowAsync(pipe, await pipe.WaitForAsync(IsPermission));
            Assert.Equal("end_turn", (await last)["stopReason"]!.GetValue<string>());
        }
        Assert.Equal("end_turn", (await text)["stopReason"]!.GetValue<string>());
        var calls = _model.Inputs.Select(parts => Assert.Single(parts)).ToArray();
        Assert.Equal(action == "consume" ? 4 : action == "drop" ? 3 : 2, calls.Length);
        AssertImage(calls[0], Blue);
        if (action == "consume") AssertImage(calls[1], Red);
        Assert.Equal("plain", Assert.IsType<TextContent>(calls[action == "consume" ? 2 : 1]).Text);
        if (action != "model-change") AssertImage(calls[^1], Blue);
        Assert.Empty(owner.Client.FindSession(id)!.QueuedText);
    }

    [Fact]
    public async Task EmptyQueueEntriesCannotStrandAnImageBehindThem()
    {
        var port = FreePort();
        var ws = _root.CreateSubdirectory("ws").FullName;
        await using var owner = await LocalAhp.ListenAsync(_root.FullName, new CodingLiteTurnEngine(_model), port, providers: Providers);
        await using var pipe = await AcpPipeFixture.AttachAsync(_root.FullName, ws, port);
        var id = await OpenAsync(pipe);
        var first = Prompt(pipe, id, Image(Blue));
        var permission = await pipe.WaitForAsync(IsPermission);
        Assert.False(pipe.Client.QueueTurn(id, "", out _));
        Assert.False(pipe.Client.QueueTurn(id, "   ", out _));
        var second = Prompt(pipe, id, Image(Red));
        await pipe.RequestAsync("session/list", new { });
        Assert.Single(owner.Client.FindSession(id)!.QueuedText);
        await AllowAsync(pipe, permission);
        Assert.Equal("end_turn", (await first)["stopReason"]!.GetValue<string>());
        Assert.Equal(1, await AllowUntilDoneAsync(pipe, second));
        AssertImage(Assert.Single(_model.Inputs[1]), Red);
        Assert.Empty(owner.Client.FindSession(id)!.QueuedText);
    }

    [Fact]
    public async Task RetryOfATextPromptCanStillRequestConsentForAWorkspaceImage()
    {
        var model = new Capture(viewImage: true);
        await using var pipe = AcpPipeFixture.Start(_root.FullName, new CodingLiteTurnEngine(model), Providers);
        var id = await OpenAsync(pipe);
        await File.WriteAllBytesAsync(Path.Combine(pipe.Workspace, "sample.png"), Blue);
        var first = Prompt(pipe, id, Text("show"));
        Assert.Equal(1, await AllowUntilDoneAsync(pipe, first));
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        pipe.Host.ActionApplied += (_, action) =>
        {
            if (action.IsTurnCompleted) finished.TrySetResult();
        };
        await pipe.RequestAsync("session/retry", new { sessionId = id });
        var permission = await pipe.WaitForAsync(IsPermission, TimeSpan.FromSeconds(4));
        Assert.Equal(3, model.Inputs.Count);
        await AllowAsync(pipe, permission);
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, pipe.PermissionCount);
        Assert.Equal(4, model.Inputs.Count);
        Assert.Single(model.Inputs[3].OfType<DataContent>());
    }

    [Fact]
    public async Task AnAmbiguousPermissionReplyCannotAuthorizeAnImage()
    {
        await using var pipe = AcpPipeFixture.Start(_root.FullName, new CodingLiteTurnEngine(_model), Providers);
        var id = await OpenAsync(pipe);
        var pending = Prompt(pipe, id, Image(Blue));
        var approval = await pipe.WaitForAsync(IsPermission);
        await pipe.SendRawAsync($$$$"""
            {"jsonrpc":"2.0","id":{{{{approval["id"]}}}},"error":{"code":-1,"message":"declined"},"result":{"outcome":{"outcome":"selected","optionId":"allow_once"}}}
            """);
        Assert.Equal("refusal", (await pending)["stopReason"]!.GetValue<string>());
        Assert.Empty(_model.Inputs);
        Assert.Equal(1, await AllowUntilDoneAsync(pipe, Prompt(pipe, id, Image(Red))));
        AssertImage(Assert.Single(Assert.Single(_model.Inputs)), Red);
    }

    [Fact]
    public async Task LosingTheHostCompletesBothActiveAndQueuedRequests()
    {
        var port = FreePort();
        var ws = _root.CreateSubdirectory("ws").FullName;
        await using var owner = await LocalAhp.ListenAsync(_root.FullName, new CodingLiteTurnEngine(_model), port, providers: Providers);
        await using var pipe = await AcpPipeFixture.AttachAsync(_root.FullName, ws, port);
        var id = await OpenAsync(pipe);
        var first = Prompt(pipe, id, Image(Red));
        await pipe.WaitForAsync(IsPermission);
        var second = Prompt(pipe, id, Image(Blue));
        await pipe.RequestAsync("session/list", new { });
        Assert.Single(owner.Client.FindSession(id)!.QueuedText);
        await owner.DisposeAsync();
        foreach (var pending in new[] { first, second })
            Assert.Equal("cancelled", (await pending.WaitAsync(TimeSpan.FromSeconds(4)))["stopReason"]!.GetValue<string>());
        Assert.Empty(_model.Inputs);
        Assert.Equal(1, pipe.PermissionCount);
    }

    [Theory]
    [InlineData("legacy")]
    [InlineData("dropped")]
    [InlineData("bound")]
    public async Task AttachedHostNegotiatesThePromptCommandAndRepliesOnlyOnceWhenItDisconnects(string scenario)
    {
        var workspace = _root.CreateSubdirectory("ws").FullName;
        var token = Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(_root.FullName, "ahp-token"), token);
        var created = Janus.Ahp.Action.NewSessionCreated("t", "test", workspace, "coding");
        var snapshot = Janus.Ahp.Codec.hostStateToDto(Janus.Ahp.Reducer.reduce(Janus.Ahp.HostStateModule.empty, created).ResultValue);
        var commands = new List<string>();
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
        builder.WebHost.UseKestrelCore().ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
        builder.Services.AddRouting();
        builder.Logging.ClearProviders();
        await using var server = builder.Build();
        server.UseWebSockets();
        server.Run(async context =>
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            Task Send(object value) => socket.SendAsync(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value,
                JsonRpcNdjson.Options), WebSocketMessageType.Text, true, context.RequestAborted);
            Task Action(int seq, Janus.Ahp.Action action) =>
                Send(new { jsonrpc = "2.0", method = "action", @params = new { seq, action = Janus.Ahp.Codec.toDto(action) } });
            var buffer = new byte[8192];
            while (socket.State == WebSocketState.Open)
            {
                var frame = await socket.ReceiveAsync(buffer, context.RequestAborted);
                if (frame.MessageType == WebSocketMessageType.Close) break;
                if (!frame.EndOfMessage) throw new InvalidDataException();
                var request = JsonNode.Parse(buffer.AsSpan(0, frame.Count))!;
                var method = request["method"]!.GetValue<string>();
                var args = request["params"]!;
                var id = request["id"]!.GetValue<long>();
                commands.Add(method);
                Task Reply(object result) => Send(new { jsonrpc = "2.0", id, result });
                if (method == "initialize" && args["token"]!.GetValue<string>() == token)
                    await Reply(scenario == "legacy" ? new { sessionId = "host" } : new
                    {
                        sessionId = "host", imagePrompts = true,
                        hostBuild = new { version = "0.8.1", configuration = "Release", commit = "abcdef123456", branch = "test" }
                    });
                else if (method == "session/subscribe") await Reply(new { seq = 0, snapshot });
                else if (method == "turn/start" && args["text"]?.GetValue<string>() == "plain")
                {
                    await Action(1, Janus.Ahp.Action.NewTurnStarted("t", "u", "plain"));
                    await Action(2, Janus.Ahp.Action.NewTurnCompleted("t", "u"));
                    await Reply(new { ok = true });
                }
                else if (method == "turn/prompt" && scenario != "legacy")
                {
                    // Lose the socket *after* the private receipt but *before*
                    // the synchronous command response. Both paths see the loss.
                    await Send(new
                    {
                        jsonrpc = "2.0", method = "turn/prompt-receipt",
                        @params = new { request = args["request"], turnId = scenario == "bound" ? "u" : null }
                    });
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", context.RequestAborted);
                    return;
                }
                else await Reply(new { ok = false });
            }
        });
        await server.StartAsync();
        await using var pipe = await AcpPipeFixture.AttachAsync(_root.FullName, workspace, new Uri(server.Urls.Single()).Port);
        if (scenario == "legacy") Assert.Null(pipe.Client.HostBuild);
        else Assert.Equal("abcdef123456", pipe.Client.HostBuild?.Commit);
        var info = await pipe.RequestAsync("initialize", new { protocolVersion = 1 });
        Assert.Equal(JanusProduct.Version, info["agentInfo"]!["version"]!.GetValue<string>());
        var capability = info["agentCapabilities"]!["promptCapabilities"]!["image"];
        if (scenario == "legacy")
        {
            Assert.Null(capability);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Prompt(pipe, "t", Text("private"), Image(Red)));
            Assert.Contains("-32602", error.Message);
            Assert.Equal("end_turn", (await Prompt(pipe, "t", Text("plain")))["stopReason"]!.GetValue<string>());
            Assert.Equal(["initialize", "session/subscribe", "turn/start"], commands);
            return;
        }
        Assert.True(capability!.GetValue<bool>());
        await pipe.SendRawAsync(System.Text.Json.JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0", id = 909, method = "session/prompt", @params = new { sessionId = "t", prompt = new[] { Image(Red) } }
        }));
        static bool IsPromptReply(JsonObject m) => m["id"]?.GetValue<int>() == 909;
        var reply = await pipe.WaitForAsync(IsPromptReply);
        Assert.Equal("cancelled", reply["result"]?["stopReason"]?.GetValue<string>());
        await pipe.RequestAsync("session/list", new { }); // read-loop barrier after the failed RPC
        Assert.Empty(pipe.TakeInbox(IsPromptReply));
        Assert.Equal(["initialize", "session/subscribe", "turn/prompt"], commands);
    }

    [Fact]
    public async Task LosingTheSenderAbortsItsTransferAndSkipsItsQueuedPayloadOnly()
    {
        var port = FreePort();
        var ws = _root.CreateSubdirectory("ws").FullName;
        await using var owner = await LocalAhp.ListenAsync(_root.FullName, new CodingLiteTurnEngine(_model), port, providers: Providers);
        await using var next = await AcpPipeFixture.AttachAsync(_root.FullName, ws, port);
        await next.RequestAsync("initialize", new { protocolVersion = 1 });
        string id;
        Task<JsonObject> survivor;
        await using (var pipe = await AcpPipeFixture.AttachAsync(_root.FullName, ws, port))
        {
            id = await OpenAsync(pipe);
            Task Submit(int request) => pipe.SendRawAsync(System.Text.Json.JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0", id = request, method = "session/prompt",
                @params = new { sessionId = id, prompt = new[] { Image(Red) } }
            }));
            await Submit(101);
            await pipe.WaitForAsync(IsPermission);
            await Submit(102);
            await pipe.RequestAsync("session/list", new { });
            survivor = Prompt(next, id, Image(Blue));
            await next.RequestAsync("session/list", new { });
            Assert.Equal(2, owner.Client.FindSession(id)!.QueuedText.Length);
        }
        var gate = await next.WaitForAsync(IsPermission);
        Assert.Empty(_model.Inputs);
        await AllowAsync(next, gate);
        Assert.Equal("end_turn", (await survivor)["stopReason"]!.GetValue<string>());
        AssertImage(Assert.Single(Assert.Single(_model.Inputs)), Blue);
        Assert.Equal(1, next.PermissionCount);
        var thread = owner.Client.FindSession(id)!;
        Assert.Empty(thread.QueuedText);
        Assert.Collection(thread.Turns, t => Assert.True(t.Status.IsAborted), t => Assert.True(t.Status.IsCompleted));
    }

    [Fact]
    public async Task ACompletedSubagentCannotAcceptAnImageUnderItsParentsApprovals()
    {
        await using var modelEngine = new CodingLiteTurnEngine(_model);
        var parent = new ParentEngine(modelEngine);
        await using var pipe = AcpPipeFixture.Start(_root.FullName, parent, Providers);
        var id = await OpenAsync(pipe);
        Assert.True(pipe.Host.TryStartTurn(id, "parent", out var error), error);
        var child = await parent.CompletedChild.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(pipe.Host.IsTurnActive(id));
        Assert.True(Assert.Single(pipe.Host.FindSession(child)!.Turns).Status.IsCompleted);
        var submission = Prompt(pipe, child, Image(Red));
        await pipe.RequestAsync("session/list", new { });
        Assert.False(pipe.Host.IsTurnActive(child));
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => submission);
        Assert.Contains("subagent", rejected.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, pipe.PermissionCount);
        Assert.DoesNotContain(_model.Inputs.SelectMany(x => x), p => p is DataContent);
        Assert.True(pipe.Host.Interrupt(id, out error), error);
    }

    private sealed class ParentEngine(ITurnEngine inner) : ITurnEngine
    {
        internal TaskCompletionSource<string> CompletedChild { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool SupportsImageInput(ModelSettings model, string wireModel) => inner.SupportsImageInput(model, wireModel);

        public async IAsyncEnumerable<RuntimeEvent> RunAsync(TurnRequest request, ApprovalGate approvals, SteerMailbox mailbox,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            if (request.UserText == "parent")
            {
                var child = await request.Subagents!.SpawnAsync(new("explore", "child"), cancellationToken);
                await request.Subagents.WaitAsync([child.SubagentId], null, cancellationToken);
                CompletedChild.TrySetResult(child.SubagentId);
                await Task.Delay(Timeout.Infinite, cancellationToken);
                yield break;
            }
            await foreach (var ev in inner.RunAsync(request, approvals, mailbox, cancellationToken)) yield return ev;
        }
    }

    [Fact]
    public async Task OnlyTheSubmittingClientCanConsentToAnImageTransfer()
    {
        var port = FreePort();
        var ws = _root.CreateSubdirectory("ws").FullName;
        await using var owner = await LocalAhp.ListenAsync(_root.FullName, new CodingLiteTurnEngine(_model), port, providers: Providers);
        await using var a = await AcpPipeFixture.AttachAsync(_root.FullName, ws, port);
        await using var b = await AcpPipeFixture.AttachAsync(_root.FullName, ws, port);
        var id = await OpenAsync(a);
        await b.RequestAsync("initialize", new { protocolVersion = 1 });
        var first = Prompt(a, id, Image(Red));
        var firstApproval = await a.WaitForAsync(IsPermission);
        var approvalId = firstApproval["params"]!["toolCall"]!["toolCallId"]!.GetValue<string>();
        Assert.False(b.Client.ResolveApproval(id, approvalId, true));
        Assert.False(owner.Client.ResolveApproval(id, approvalId, true));
        var second = Prompt(b, id, Image(Blue));
        await b.RequestAsync("session/list", new { });
        Assert.Single(owner.Client.FindSession(id)!.QueuedText);
        Assert.Equal(0, b.PermissionCount);
        Assert.Empty(_model.Inputs);
        await AllowAsync(a, firstApproval, "reject_once");
        Assert.Equal("refusal", (await first)["stopReason"]!.GetValue<string>());
        var next = await b.WaitForAsync(IsPermission);
        await AllowAsync(b, next);
        Assert.Equal("end_turn", (await second)["stopReason"]!.GetValue<string>());
        AssertImage(Assert.Single(Assert.Single(_model.Inputs)), Blue);
        await a.RequestAsync("session/list", new { });
        Assert.Equal(1, a.PermissionCount);
        Assert.Equal(1, b.PermissionCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DroppingAQueueHeadCompletesExactlyItsOwnWaiterEvenAcrossClients(bool dropForeign)
    {
        var port = FreePort();
        var ws = _root.CreateSubdirectory("ws").FullName;
        await using var owner = await LocalAhp.ListenAsync(_root.FullName, new CodingLiteTurnEngine(_model), port, providers: Providers);
        await using var pipe = await AcpPipeFixture.AttachAsync(_root.FullName, ws, port);
        var id = await OpenAsync(pipe);
        var first = Prompt(pipe, id, Image(Red));
        var gate = await pipe.WaitForAsync(IsPermission);
        if (dropForeign) Assert.True(owner.Client.QueueTurn(id, "unrelated", out _));
        var second = Prompt(pipe, id, Image(Blue));
        var third = Prompt(pipe, id, Text("survives"));
        await pipe.RequestAsync("session/list", new { });
        if (dropForeign)
        {
            await pipe.RequestAsync("session/drop_queue", new { sessionId = id });
            await pipe.RequestAsync("session/list", new { });
            Assert.False(second.IsCompleted);
        }
        else
        {
            Assert.True(owner.Client.DropQueue(id, out _));
            Assert.Equal("cancelled", (await second.WaitAsync(TimeSpan.FromSeconds(3)))["stopReason"]!.GetValue<string>());
        }
        Assert.False(third.IsCompleted);
        await AllowAsync(pipe, gate);
        Assert.Equal("end_turn", (await first)["stopReason"]!.GetValue<string>());
        if (dropForeign)
        {
            await AllowAsync(pipe, await pipe.WaitForAsync(IsPermission));
            Assert.Equal("end_turn", (await second)["stopReason"]!.GetValue<string>());
            AssertImage(Assert.Single(_model.Inputs[1]), Blue);
        }
        Assert.Equal("end_turn", (await third)["stopReason"]!.GetValue<string>());
        Assert.Equal(dropForeign ? 3 : 2, _model.Inputs.Count);
        Assert.Equal("survives", Assert.IsType<TextContent>(Assert.Single(_model.Inputs.Last())).Text);
    }

    [Fact]
    public async Task ActiveAndQueuedImagesShareTheHostBudgetAndCancellationReturnsCapacity()
    {
        await using var pipe = AcpPipeFixture.Start(_root.FullName, new CodingLiteTurnEngine(_model), Providers);
        var id = await OpenAsync(pipe);
        var nextId = await OpenAsync(pipe);
        var first = Prompt(pipe, id, Image(Red));
        await pipe.WaitForAsync(IsPermission);
        var second = Prompt(pipe, nextId, Image(Blue));
        await pipe.WaitForAsync(IsPermission);
        var queue = Enumerable.Range(0, 6).Select(_ => Prompt(pipe, id, Image(Blue))).ToArray();
        await pipe.RequestAsync("session/list", new { });
        Assert.Equal(6, pipe.Client.FindSession(id)!.QueuedText.Length);
        var full = Prompt(pipe, nextId, Image(Blue));
        await pipe.RequestAsync("session/list", new { });
        Assert.Empty(pipe.Client.FindSession(nextId)!.QueuedText);
        Assert.Contains("full", (await Assert.ThrowsAsync<InvalidOperationException>(() => full)).Message);
        await pipe.NotifyAsync("session/cancel", new { sessionId = id });
        await pipe.NotifyAsync("session/cancel", new { sessionId = nextId });
        foreach (var pending in queue.Append(first).Append(second))
            Assert.Equal("cancelled", (await pending)["stopReason"]!.GetValue<string>());
        Assert.Empty(_model.Inputs);
        Assert.Equal(1, await AllowUntilDoneAsync(pipe, Prompt(pipe, id, Image(Red))));
    }

    [Fact]
    public async Task RestartDropsQueuedImagesEvenInTheGapBeforeTheNextStart()
    {
        await using var pipe = AcpPipeFixture.Start(_root.FullName, new CodingLiteTurnEngine(_model), Providers);
        var id = await OpenAsync(pipe);
        var first = Prompt(pipe, id, Image(Red));
        var firstApproval = await pipe.WaitForAsync(IsPermission);
        var queued = Prompt(pipe, id, Image(Blue));
        await pipe.RequestAsync("session/list", new { });
        var live = pipe.Client.FindActiveTurn(id)!;
        var copy = _root.CreateSubdirectory("crash").FullName;
        var log = Path.Combine(copy, "rollout.jsonl");
        File.Copy(Path.Combine(_root.FullName, "rollout.jsonl"), log);
        await AllowAsync(pipe, firstApproval);
        await first;
        await pipe.WaitForAsync(IsPermission);
        var terminal = File.ReadAllLines(Path.Combine(_root.FullName, "rollout.jsonl"))
            .Single(l => l.Contains("TurnCompleted") && l.Contains(live.Id));
        await File.AppendAllTextAsync(log, terminal + "\n");
        await pipe.NotifyAsync("session/cancel", new { sessionId = id });
        Assert.Equal("cancelled", (await queued)["stopReason"]!.GetValue<string>());
        await using var restarted = new JanusHost(copy, new CodingLiteTurnEngine(_model), Providers);
        var thread = restarted.FindSession(id)!;
        Assert.Empty(thread.QueuedText);
        Assert.True(Assert.Single(thread.Turns).Status.IsCompleted);
        Assert.False(restarted.TryRecoverTurn(id, live.Id, true, out var error));
        Assert.Contains("图片", error);
        Assert.Single(_model.Inputs);
        AssertNoImages(File.ReadAllText(log));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    public async Task ProductionModelClientSendsOrderedInlineDataOnlyWithinConsentedTurn(bool attached, bool echoFailure, bool fixedClient)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
        builder.WebHost.UseKestrelCore().ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
        builder.Services.AddRouting();
        builder.Logging.ClearProviders();
        await using var server = builder.Build();
        var bodies = new List<JsonNode>();
        var projects = new List<string>();
        server.MapPost("/v1/chat/completions", async context =>
        {
            projects.Add(context.Request.Headers["OpenAI-Project"].ToString());
            bodies.Add((await JsonNode.ParseAsync(context.Request.Body))!);
            if (echoFailure)
            {
                context.Response.StatusCode = 400;
                await context.Response.WriteAsJsonAsync(new
                {
                    error = new { message = "private-reasoning between " + Convert.ToBase64String(Red) }
                });
                return;
            }
            context.Response.ContentType = "text/event-stream";
            await context.Response.WriteAsync("""
                data: {"id":"abc","object":"chat.completion.chunk","created":1,"model":"eyes","choices":[{"index":0,"delta":{"role":"assistant","content":"ok","reasoning_content":"private-reasoning"},"finish_reason":"stop"}]}

                data: [DONE]


                """);
        });
        await server.StartAsync();
        var catalog = ProviderCatalog.Parse($$$"""
            {"model":"local/eyes","providers":{"local":{"baseUrl":"{{{server.Urls.Single()}}}/v1",
                "headers":{"OpenAI-Project":"fixture"},
                "models":{"eyes":{"imageInput":true}} }} }
            """);
        var env = new Dictionary<string, string?>();
        if (fixedClient) env["JANUS_BASE_URL"] = server.Urls.Single() + "/v1/";
        ProviderResolution Routes() => ProviderResolution.Isolated(env, catalog);
        using var client = fixedClient ? ChatClientFactory.CreateChatClient(ChatClientFactory.Resolve(Routes())!) : null;
        ITurnEngine engine = client == null ? HostEngines.Create(false) : new CodingLiteTurnEngine(client);
        var port = FreePort();
        var ws = _root.CreateSubdirectory("ws").FullName;
        await using var owner = attached ? await LocalAhp.ListenAsync(_root.FullName, engine, port, providers: Routes) : null;
        await using var pipe = attached ? await AcpPipeFixture.AttachAsync(_root.FullName, ws, port)
            : AcpPipeFixture.Start(_root.FullName, engine, Routes);
        var id = await OpenAsync(pipe);
        var pending = Prompt(pipe, id, Image(Red), Text("between"), Image(Blue));
        await AllowAsync(pipe, await pipe.WaitForAsync(IsPermission));
        await AllowAsync(pipe, await pipe.WaitForAsync(IsPermission));
        if (echoFailure)
            Assert.Contains("turn failed", (await Assert.ThrowsAsync<InvalidOperationException>(() => pending)).Message);
        else Assert.Equal("end_turn", (await pending)["stopReason"]!.GetValue<string>());
        Assert.Equal(2, pipe.PermissionCount);
        var body = Assert.Single(bodies);
        Assert.Equal("fixture", Assert.Single(projects));
        Assert.Equal("eyes", body["model"]!.GetValue<string>());
        Assert.True(body["stream"]!.GetValue<bool>());
        var parts = body["messages"]!.AsArray().Last()!["content"]!.AsArray();
        Assert.Equal(["image_url", "text", "image_url"], parts.Select(p => p!["type"]!.GetValue<string>()));
        Assert.Equal("data:image/png;base64," + Convert.ToBase64String(Red), parts[0]!["image_url"]!["url"]!.GetValue<string>());
        Assert.Equal("between", parts[1]!["text"]!.GetValue<string>());
        Assert.Equal("data:image/png;base64," + Convert.ToBase64String(Blue), parts[2]!["image_url"]!["url"]!.GetValue<string>());
        if (!echoFailure)
        {
            await Prompt(pipe, id, Text("next"));
            Assert.Equal(2, bodies.Count);
            var history = bodies[1].ToJsonString();
            Assert.DoesNotContain("data:image", history);
            Assert.DoesNotContain("between", history);
        }
        else Assert.Contains("400", pipe.Client.FindSession(id)!.Turns.Last().ErrorOrNull);
        var log = File.ReadAllText(Path.Combine(_root.FullName, "rollout.jsonl"));
        AssertNoImages(log);
        Assert.DoesNotContain("private-reasoning", log);
        Assert.DoesNotContain("between", log);
    }

    [Fact]
    public async Task ARedirectCannotForwardAnApprovedImageToAnotherEndpoint()
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
        builder.WebHost.UseKestrelCore().ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
        builder.Services.AddRouting();
        builder.Logging.ClearProviders();
        await using var server = builder.Build();
        int originals = 0, redirected = 0;
        server.MapPost("/v1/chat/completions", async context =>
        {
            await context.Request.Body.CopyToAsync(Stream.Null);
            Interlocked.Increment(ref originals);
            context.Response.Redirect("/unapproved/chat/completions", permanent: false, preserveMethod: true);
        });
        server.MapPost("/unapproved/chat/completions", () =>
        {
            Interlocked.Increment(ref redirected);
            return Results.BadRequest();
        });
        await server.StartAsync();
        var catalog = ProviderCatalog.Parse($$$"""
            {"model":"local/eyes","providers":{"local":{"baseUrl":"{{{server.Urls.Single()}}}/v1",
                "models":{"eyes":{"imageInput":true}} }} }
            """);
        ProviderResolution Routes() => ProviderResolution.Isolated(new Dictionary<string, string?>(), catalog);
        await using var pipe = AcpPipeFixture.Start(_root.FullName, HostEngines.Create(false), Routes);
        var id = await OpenAsync(pipe);
        var pending = Prompt(pipe, id, Image(Red));
        await AllowAsync(pipe, await pipe.WaitForAsync(IsPermission));
        Assert.Contains("turn failed", (await Assert.ThrowsAsync<InvalidOperationException>(() => pending)).Message);
        Assert.Equal(1, originals);
        Assert.Equal(0, redirected);
        Assert.Equal(1, pipe.PermissionCount);
    }

    private sealed class Capture(bool viewImage = false) : IChatClient
    {
        public List<AIContent[]> Inputs { get; } = [];
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Inputs.Add(messages.Last().Contents.ToArray());
            if (viewImage && messages.Last().Text == "show")
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent("view", "ViewImage",
                    new Dictionary<string, object?> { ["path"] = "sample.png" })]) { FinishReason = ChatFinishReason.ToolCalls };
                yield break;
            }
            yield return new ChatResponseUpdate(ChatRole.Assistant, "ok") { FinishReason = ChatFinishReason.Stop };
            await Task.CompletedTask;
        }
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
