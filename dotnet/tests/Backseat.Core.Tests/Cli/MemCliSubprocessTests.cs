using System.Net.Http;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Tests.Infrastructure;
using Backseat.Core.Tests.Rpc;
using Xunit;

namespace Backseat.Core.Tests.Cli;

public sealed class MemCliSubprocessTests
{
    [Fact]
    public async Task SubprocessOnlineShowRawAndApplyRoundTrip()
    {
        await using RpcTestHost host = RpcTestHost.Start();
        host.RealService.BindSession("s-1234567890ab", "poe2");
        string gearPath = host.Cfg.Profiles["poe2"].GearFile;
        File.WriteAllText(gearPath, "# subprocess raw\n");
        using var temp = new TempDirectory();
        string inbox = temp.CreateDirectory("inbox");
        var env = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["BACKSEAT_MEM_URL"] = host.BaseUrl,
            ["BACKSEAT_MEM_TOKEN"] = host.Token,
            ["BACKSEAT_SESSION_ID"] = "s-1234567890ab",
            ["BACKSEAT_PROFILE"] = "poe2",
            ["BACKSEAT_INBOX"] = inbox,
        };

        SubprocessResult help = await CliTestSupport.RunSubprocessAsync(["--help"], env);
        CliTestSupport.AssertExitCode(0, help, "online help");
        Assert.Contains("usage: backseat-mem", help.Stdout, StringComparison.Ordinal);

        SubprocessResult show = await CliTestSupport.RunSubprocessAsync(
            ["show", "--section", "character"],
            env);
        CliTestSupport.AssertExitCode(0, show, "online show");
        CliTestSupport.AssertCleanStderr(show, "online show");
        JsonObject showJson = CliTestSupport.SingleLineJson(show.Stdout);
        Assert.True(showJson["ok"]!.GetValue<bool>());
        Assert.Equal("poe2", showJson["profile"]!.GetValue<string>());
        Assert.Equal("character", showJson["section"]!.GetValue<string>());
        JsonObject characterData = Assert.IsType<JsonObject>(showJson["data"]);
        Assert.True(characterData.ContainsKey("name"));
        Assert.True(characterData.ContainsKey("char_class"));

        SubprocessResult raw = await CliTestSupport.RunSubprocessAsync(
            ["show", "--raw", "--section", "gear"],
            env);
        CliTestSupport.AssertExitCode(0, raw, "online raw show");
        JsonObject rawJson = CliTestSupport.SingleLineJson(raw.Stdout);
        Assert.Equal("gear", rawJson["section"]!.GetValue<string>());
        Assert.Equal("# subprocess raw\n", rawJson["data"]!.GetValue<string>());

        string opFile = temp.WriteFile(
            "inbox/op-1.json",
            "{\"op\":\"notes.add\",\"text\":\"Subprocess note\"}");
        SubprocessResult apply = await CliTestSupport.RunSubprocessAsync(["apply", opFile], env);
        CliTestSupport.AssertExitCode(0, apply, "online apply");
        CliTestSupport.AssertCleanStderr(apply, "online apply");
        JsonObject applyJson = CliTestSupport.SingleLineJson(apply.Stdout);
        Assert.True(applyJson["ok"]!.GetValue<bool>());
        Assert.True(applyJson["rev"]!.GetValue<int>() > 0);
        Assert.False(File.Exists(opFile));

        (int status, JsonNode? body) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory?session_id=s-1234567890ab");
        Assert.Equal(200, status);
        JsonArray notes = Assert.IsType<JsonArray>(
            Assert.IsType<JsonObject>(body)["memory"]!["notes"]);
        Assert.Contains(notes, note => note!["text"]!.GetValue<string>() == "Subprocess note");
    }

    [Fact]
    public async Task SubprocessSessionCompactBusyExits4()
    {
        await using RpcTestHost host = RpcTestHost.Start(
            memory: new StubMemoryService(),
            onCompact: _ => Task.FromException<string>(
                new MemoryOpError(MemoryErrorCodes.Busy, "Compaction is already running")));
        var env = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["BACKSEAT_MEM_URL"] = host.BaseUrl,
            ["BACKSEAT_MEM_TOKEN"] = host.Token,
        };
        SubprocessResult result = await CliTestSupport.RunSubprocessAsync(
            ["session", "compact"],
            env);
        CliTestSupport.AssertExitCode(4, result, "online compact busy");
        JsonObject json = CliTestSupport.SingleLineJson(result.Stdout);
        Assert.False(json["ok"]!.GetValue<bool>());
        Assert.Equal("busy", json["code"]!.GetValue<string>());
        Assert.Equal(4, json["exit_code"]!.GetValue<int>());
    }

    [Fact]
    public async Task SubprocessOfflineShowApplyAndValidate()
    {
        using var temp = new TempDirectory();
        string configPath = CliTestSupport.WriteConfig(temp);
        string opsFile = temp.WriteFile(
            "ops.json",
            "{\"ops\":[{\"op\":\"notes.add\",\"text\":\"Subprocess offline note\"}]}");

        SubprocessResult validate = await CliTestSupport.RunSubprocessAsync(
            ["validate", opsFile, "--config", configPath]);
        CliTestSupport.AssertExitCode(0, validate, "offline validate");
        CliTestSupport.AssertCleanStderr(validate, "offline validate");
        JsonObject validateJson = CliTestSupport.SingleLineJson(validate.Stdout);
        Assert.True(validateJson["ok"]!.GetValue<bool>());
        Assert.True(validateJson["valid"]!.GetValue<bool>());
        Assert.Equal("poe2", validateJson["profile"]!.GetValue<string>());

        SubprocessResult apply = await CliTestSupport.RunSubprocessAsync(
            ["apply", opsFile, "--offline", "--config", configPath]);
        CliTestSupport.AssertExitCode(0, apply, "offline apply");
        JsonObject applyJson = CliTestSupport.SingleLineJson(apply.Stdout);
        Assert.True(applyJson["ok"]!.GetValue<bool>());
        Assert.Equal(1, applyJson["rev"]!.GetValue<int>());

        SubprocessResult show = await CliTestSupport.RunSubprocessAsync(
            ["show", "--offline", "--config", configPath]);
        CliTestSupport.AssertExitCode(0, show, "offline show");
        JsonObject showJson = CliTestSupport.SingleLineJson(show.Stdout);
        Assert.True(showJson["ok"]!.GetValue<bool>());
        Assert.Equal("poe2", showJson["profile"]!.GetValue<string>());
        JsonArray notes = Assert.IsType<JsonArray>(showJson["memory"]!["notes"]);
        Assert.Equal(
            "Subprocess offline note",
            Assert.Single(notes)!["text"]!.GetValue<string>());

        SubprocessResult bad = await CliTestSupport.RunSubprocessAsync([]);
        CliTestSupport.AssertExitCode(2, bad, "missing command");
        CliTestSupport.AssertEmptyStdout(bad, "missing command");
        Assert.Contains("usage: backseat-mem", bad.Stderr, StringComparison.Ordinal);
    }
}
