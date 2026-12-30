using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Cli;
using Backseat.Core.Config;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Rpc;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Cli;

public sealed class MemCliRunnerTests
{
    private static JsonObject RichApplyResponse()
    {
        return new JsonObject
        {
            ["ok"] = true,
            ["rev"] = 15,
            ["summary"] = "Updated Weapon -> Brimstone Weaver",
            ["changes"] = new JsonArray(
                new JsonObject
                {
                    ["kind"] = "gear",
                    ["label"] = "Updated Weapon -> Brimstone Weaver",
                    ["rev"] = 15,
                    ["origin"] = "agent",
                    ["undoable"] = true,
                    ["undone"] = false,
                    ["undoes"] = null,
                }),
            ["dry_run"] = false,
        };
    }

    [Fact]
    public void DefaultRpcTimeouts_leave_headroom_for_cold_start_on_loaded_runners()
    {
        Assert.True(
            MemCliRunner.StandardTimeout >= TimeSpan.FromSeconds(10),
            $"standard timeout too tight: {MemCliRunner.StandardTimeout}");
        Assert.True(
            MemCliRunner.CompactTimeout >= TimeSpan.FromSeconds(5),
            $"compact timeout too tight: {MemCliRunner.CompactTimeout}");
    }

    [Fact]
    public async Task MemoryRpcClient_slow_response_still_maps_to_timeout_exit5()
    {
        using var client = new MemoryRpcClient(
            "http://127.0.0.1:1",
            "mem-token-abc",
            new DelayedResponseHandler(TimeSpan.FromSeconds(5)));

        MemoryOpError error = await Assert.ThrowsAsync<MemoryOpError>(
            () => client.GetAsync("/api/memory", TimeSpan.FromMilliseconds(100)));

        Assert.Equal(MemoryErrorCodes.Timeout, error.Code);
        Assert.Equal(ExitCodes.Unreachable, error.ExitCode);
        Assert.Equal("Backseat did not answer in time", error.Message);
    }

    private sealed class DelayedResponseHandler : HttpMessageHandler
    {
        private readonly TimeSpan _delay;

        public DelayedResponseHandler(TimeSpan delay)
        {
            _delay = delay;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(_delay, cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("{\"ok\":true}", Encoding.UTF8, "application/json"),
            };
        }
    }

    [Fact]
    public async Task OnlineShowSendsFlagsAndFormatsSections()
    {
        using var temp = new TempDirectory();
        string inbox = temp.CreateDirectory("inbox");
        await using var server = new RecordingHttpServer();
        Dictionary<string, string?> env = CliTestSupport.OnlineEnv(server.Url, inbox);

        server.Responses.Enqueue((200, CliTestSupport.SampleShowResponse()));
        CliRunResult raw = await CliTestSupport.RunAsync(["show", "--raw", "--section", "character"], env);
        Assert.Equal(0, raw.ExitCode);
        JsonObject rawJson = CliTestSupport.SingleLineJson(raw.Stdout);
        Assert.Equal("character", rawJson["section"]!.GetValue<string>());
        Assert.Equal("poe2", rawJson["profile"]!.GetValue<string>());
        RecordedRpcRequest rawRequest = Assert.Single(server.Requests);
        Assert.Equal("GET", rawRequest.Method);
        Assert.Equal("/api/memory", rawRequest.Path);
        Assert.Equal("s-1234567890ab", rawRequest.Query["session_id"]);
        Assert.Equal("poe2", rawRequest.Query["profile"]);
        Assert.Equal("1", rawRequest.Query["raw"]);
        Assert.Equal("mem-token-abc", rawRequest.Headers["X-Backseat-Mem-Token"]);
        Assert.Equal("Bearer mem-token-abc", rawRequest.Headers["Authorization"]);

        server.Requests.Clear();
        server.Responses.Enqueue((200, CliTestSupport.SampleShowResponse()));
        CliRunResult plain = await CliTestSupport.RunAsync(["show", "--section", "skills"], env);
        Assert.Equal(0, plain.ExitCode);
        JsonObject plainJson = CliTestSupport.SingleLineJson(plain.Stdout);
        Assert.True(plainJson["ok"]!.GetValue<bool>());
        Assert.Equal("skills", plainJson["section"]!.GetValue<string>());
        JsonArray skills = Assert.IsType<JsonArray>(plainJson["data"]);
        Assert.Equal("Essence Drain", skills[0]!["name"]!.GetValue<string>());
        Assert.False(server.Requests[0].Query.ContainsKey("raw"));

        server.Requests.Clear();
        server.Responses.Enqueue((200, CliTestSupport.SampleShowResponse()));
        CliRunResult text = await CliTestSupport.RunAsync(["show", "--format", "text"], env);
        Assert.Equal(0, text.ExitCode);
        Assert.Contains("Profile: poe2", text.Stdout, StringComparison.Ordinal);
        Assert.Contains("Rev: 3", text.Stdout, StringComparison.Ordinal);
        Assert.Contains("Weapon: Brimstone Weaver", text.Stdout, StringComparison.Ordinal);
        Assert.Contains("Exile, Witch, Lich, level 42", text.Stdout, StringComparison.Ordinal);
        Assert.Contains("Essence Drain L14 (Swift Affliction II)", text.Stdout, StringComparison.Ordinal);
        Assert.Contains("keystones: Whispers of Doom", text.Stdout, StringComparison.Ordinal);
        Assert.Contains("[ ] Get Atziri's Disdain", text.Stdout, StringComparison.Ordinal);
        Assert.Contains("[handoff]\n(none)", text.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain('\u2014', text.Stdout);

        JsonObject withRaw = CliTestSupport.SampleShowResponse();
        withRaw["raw"] = new JsonObject
        {
            ["gear"] = "# raw gear\n",
            ["character"] = "{\"notes\": []}\n",
            ["handoff"] = "",
        };
        server.Requests.Clear();
        server.Responses.Enqueue((200, withRaw));
        CliRunResult rawSection = await CliTestSupport.RunAsync(["show", "--raw", "--section", "character"], env);
        Assert.Equal(0, rawSection.ExitCode);
        JsonObject rawSectionJson = CliTestSupport.SingleLineJson(rawSection.Stdout);
        Assert.Equal("{\"notes\": []}\n", rawSectionJson["data"]!.GetValue<string>());
        Assert.Equal("1", server.Requests[0].Query["raw"]);
    }

    [Fact]
    public async Task OnlineApplyDeletesInboxFileAndForwardsBody()
    {
        using var temp = new TempDirectory();
        string inbox = temp.CreateDirectory("inbox");
        string opFile = temp.WriteFile("inbox/op-1.json", "{\"op\":\"gear.set\",\"from_clipboard\":1}");
        await using var server = new RecordingHttpServer();
        Dictionary<string, string?> env = CliTestSupport.OnlineEnv(server.Url, inbox);

        server.Responses.Enqueue((200, RichApplyResponse()));
        CliRunResult result = await CliTestSupport.RunAsync(
            ["apply", opFile, "--confirm", "--dry-run"],
            env);
        Assert.Equal(0, result.ExitCode);
        JsonObject output = CliTestSupport.SingleLineJson(result.Stdout);
        Assert.True(output["ok"]!.GetValue<bool>());
        Assert.Equal(15, output["rev"]!.GetValue<int>());
        Assert.False(File.Exists(opFile));

        RecordedRpcRequest request = Assert.Single(server.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal("/api/memory/ops", request.Path);
        Assert.Equal("mem-token-abc", request.Headers["X-Backseat-Mem-Token"]);
        JsonObject body = Assert.IsType<JsonObject>(JsonNode.Parse(request.Body));
        Assert.Equal("", body["reason"]!.GetValue<string>());
        Assert.True(body["confirm"]!.GetValue<bool>());
        Assert.True(body["dry_run"]!.GetValue<bool>());
        Assert.Equal("s-1234567890ab", body["session_id"]!.GetValue<string>());
        Assert.Equal("poe2", body["profile"]!.GetValue<string>());
        JsonObject op = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(body["ops"])));
        Assert.Equal("gear.set", op["op"]!.GetValue<string>());
        Assert.Equal(1, op["from_clipboard"]!.GetValue<int>());

        string fileAlias = temp.WriteFile("inbox/op-2.json", "{\"op\":\"gear.remove\",\"slot\":\"Ring 1\"}");
        server.Responses.Enqueue((200, RichApplyResponse()));
        CliRunResult aliasResult = await CliTestSupport.RunAsync(["apply", "--file", fileAlias], env);
        Assert.Equal(0, aliasResult.ExitCode);
        Assert.False(File.Exists(fileAlias));
        Assert.Equal(2, server.Requests.Count);

        server.Responses.Enqueue((200, RichApplyResponse()));
        Dictionary<string, string?> noInboxEnv = new(env, StringComparer.Ordinal);
        noInboxEnv.Remove("BACKSEAT_INBOX");
        CliRunResult opsJsonResult = await CliTestSupport.RunAsync(
            ["apply", "--ops-json", "{\"ops\":[{\"op\":\"notes.add\",\"text\":\"Hi\"}]}", "--reason", "why"],
            noInboxEnv);
        Assert.Equal(0, opsJsonResult.ExitCode);
        JsonObject opsJsonBody = Assert.IsType<JsonObject>(
            JsonNode.Parse(server.Requests[2].Body));
        Assert.Equal("why", opsJsonBody["reason"]!.GetValue<string>());
        Assert.Equal(
            "notes.add",
            opsJsonBody["ops"]![0]!["op"]!.GetValue<string>());

        server.Responses.Enqueue((200, RichApplyResponse()));
        CliRunResult stdinResult = await CliTestSupport.RunAsync(
            ["apply"],
            noInboxEnv,
            stdin: "{\"ops\":[{\"op\":\"notes.add\",\"text\":\"Stdin\"}],\"reason\":\"from stdin\"}");
        Assert.Equal(0, stdinResult.ExitCode);
        JsonObject stdinBody = Assert.IsType<JsonObject>(JsonNode.Parse(server.Requests[3].Body));
        Assert.Equal("from stdin", stdinBody["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task OnlineApplyEnforcesInboxConfinement()
    {
        using var temp = new TempDirectory();
        string inbox = temp.CreateDirectory("inbox");
        await using var server = new RecordingHttpServer();
        Dictionary<string, string?> env = CliTestSupport.OnlineEnv(server.Url, inbox);

        foreach ((string relative, string name) in new[]
                 {
                     ("op-1.json", "bad name.json"),
                     ("op-1.json", "op-1.txt"),
                     ("op-1.json", new string('a', 70) + ".json"),
                 })
        {
            temp.WriteFile("inbox/" + relative, "{\"op\":\"gear.remove\",\"slot\":\"Ring 1\"}");
            string target = Path.Combine(inbox, name);
            CliRunResult result = await CliTestSupport.RunAsync(["apply", target], env);
            Assert.Equal(2, result.ExitCode);
            JsonObject json = Assert.IsType<JsonObject>(result.Json);
            Assert.Equal("bad_inbox_path", json["code"]!.GetValue<string>());
            Assert.Equal(2, json["exit_code"]!.GetValue<int>());
            Assert.Contains("Invalid ops file name:", json["message"]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.Equal(
                "Use a name like op-1.json (letters, digits, _ and -, up to 64 characters).",
                json["hint"]!.GetValue<string>());
        }
        Assert.Empty(server.Requests);

        string opFile = temp.WriteFile("inbox/op-1.json", "{\"op\":\"gear.remove\",\"slot\":\"Ring 1\"}");
        Dictionary<string, string?> noInboxEnv = new(env, StringComparer.Ordinal);
        noInboxEnv.Remove("BACKSEAT_INBOX");
        CliRunResult noInbox = await CliTestSupport.RunAsync(["apply", opFile], noInboxEnv);
        Assert.Equal(2, noInbox.ExitCode);
        JsonObject noInboxJson = Assert.IsType<JsonObject>(noInbox.Json);
        Assert.Equal("bad_inbox_path", noInboxJson["code"]!.GetValue<string>());
        Assert.Equal("BACKSEAT_INBOX is not set for this session", noInboxJson["message"]!.GetValue<string>());
        Assert.Equal("Run apply from the Backseat session shim.", noInboxJson["hint"]!.GetValue<string>());
        Assert.True(File.Exists(opFile));

        string outside = temp.WriteFile("elsewhere/op-1.json", "{\"op\":\"gear.remove\",\"slot\":\"Ring 1\"}");
        CliRunResult outsideResult = await CliTestSupport.RunAsync(["apply", outside], env);
        Assert.Equal(2, outsideResult.ExitCode);
        JsonObject outsideJson = Assert.IsType<JsonObject>(outsideResult.Json);
        Assert.Equal("bad_inbox_path", outsideJson["code"]!.GetValue<string>());
        Assert.Equal(
            $"Ops file must live inside the session inbox: {outside}",
            outsideJson["message"]!.GetValue<string>());
        Assert.Equal(
            "Write the ops file inside BACKSEAT_INBOX and pass its path.",
            outsideJson["hint"]!.GetValue<string>());
        Assert.True(File.Exists(outside));

        CliRunResult outsideFlagResult = await CliTestSupport.RunAsync(["apply", "--file", outside], env);
        Assert.Equal(2, outsideFlagResult.ExitCode);
        Assert.Equal("bad_inbox_path", outsideFlagResult.Json!["code"]!.GetValue<string>());

        string jsonInbox = temp.CreateDirectory("inbox.json");
        Dictionary<string, string?> jsonInboxEnv = new(env, StringComparer.Ordinal)
        {
            ["BACKSEAT_INBOX"] = jsonInbox,
        };
        CliRunResult equalResult = await CliTestSupport.RunAsync(["apply", jsonInbox], jsonInboxEnv);
        Assert.Equal(2, equalResult.ExitCode);
        JsonObject equalJson = Assert.IsType<JsonObject>(equalResult.Json);
        Assert.Equal("bad_inbox_path", equalJson["code"]!.GetValue<string>());
        Assert.Equal(
            "Ops path must name a file inside the session inbox",
            equalJson["message"]!.GetValue<string>());
        Assert.Equal("Use a file name like op-1.json.", equalJson["hint"]!.GetValue<string>());
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task OnlineApplyKeepsInboxFileOnNeedsConfirmation()
    {
        using var temp = new TempDirectory();
        string inbox = temp.CreateDirectory("inbox");
        string opFile = temp.WriteFile(
            "inbox/op-2.json",
            "{\"ops\":[{\"op\":\"skills.remove\",\"names\":[\"Volcano\",\"Unearth\",\"Entangle\"]}],"
            + "\"reason\":\"Player asked to forget three skills\"}");
        await using var server = new RecordingHttpServer();
        Dictionary<string, string?> env = CliTestSupport.OnlineEnv(server.Url, inbox);
        server.Responses.Enqueue((
            409,
            new JsonObject
            {
                ["ok"] = false,
                ["code"] = "needs_confirmation",
                ["exit_code"] = 3,
                ["message"] = "Would remove Volcano, Unearth and Entangle",
                ["hint"] = "Re-run with --confirm after the player agrees.",
            }));

        CliRunResult first = await CliTestSupport.RunAsync(["apply", opFile], env);
        Assert.Equal(3, first.ExitCode);
        JsonObject firstJson = Assert.IsType<JsonObject>(first.Json);
        Assert.Equal("needs_confirmation", firstJson["code"]!.GetValue<string>());
        Assert.Equal(3, firstJson["exit_code"]!.GetValue<int>());
        Assert.True(File.Exists(opFile));

        server.Responses.Enqueue((
            200,
            new JsonObject
            {
                ["ok"] = true,
                ["rev"] = 9,
                ["summary"] = "Removed 3 skills",
                ["changes"] = new JsonArray(),
                ["dry_run"] = false,
            }));
        CliRunResult second = await CliTestSupport.RunAsync(["apply", opFile, "--confirm"], env);
        Assert.Equal(0, second.ExitCode);
        Assert.True(File.Exists(opFile) == false);
        JsonObject secondBody = Assert.IsType<JsonObject>(JsonNode.Parse(server.Requests[1].Body));
        Assert.True(secondBody["confirm"]!.GetValue<bool>());
        Assert.Equal("Player asked to forget three skills", secondBody["reason"]!.GetValue<string>());
        Assert.Equal(
            "skills.remove",
            secondBody["ops"]![0]!["op"]!.GetValue<string>());
    }

    [Fact]
    public async Task OnlineProfileMismatchExits4BeforeRequest()
    {
        using var temp = new TempDirectory();
        string inbox = temp.CreateDirectory("inbox");
        string opFile = temp.WriteFile("inbox/op-1.json", "{\"op\":\"gear.set\",\"from_clipboard\":1}");
        await using var server = new RecordingHttpServer();
        Dictionary<string, string?> env = CliTestSupport.OnlineEnv(server.Url, inbox, profile: "poe2");

        CliRunResult result = await CliTestSupport.RunAsync(["apply", opFile, "--profile", "general"], env);
        Assert.Equal(4, result.ExitCode);
        JsonObject json = Assert.IsType<JsonObject>(result.Json);
        Assert.Equal("profile_mismatch", json["code"]!.GetValue<string>());
        Assert.Equal(4, json["exit_code"]!.GetValue<int>());
        Assert.Equal(
            "Profile 'general' does not match the session profile 'poe2'",
            json["message"]!.GetValue<string>());
        Assert.Equal(
            "Omit --profile or use the profile bound to this session.",
            json["hint"]!.GetValue<string>());
        Assert.True(File.Exists(opFile));

        CliRunResult showResult = await CliTestSupport.RunAsync(["show", "--profile", "general"], env);
        Assert.Equal(4, showResult.ExitCode);
        Assert.Equal("profile_mismatch", showResult.Json!["code"]!.GetValue<string>());

        CliRunResult soulShowResult = await CliTestSupport.RunAsync(
            ["soul", "show", "--profile", "general"],
            env);
        Assert.Equal(4, soulShowResult.ExitCode);
        Assert.Equal("profile_mismatch", soulShowResult.Json!["code"]!.GetValue<string>());

        CliRunResult soulUpdateResult = await CliTestSupport.RunAsync(
            ["soul", "update", "--profile", "general", "--tone", "dry_tactical"],
            env);
        Assert.Equal(4, soulUpdateResult.ExitCode);
        Assert.Equal("profile_mismatch", soulUpdateResult.Json!["code"]!.GetValue<string>());
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task OnlineSoulRequestsCarrySessionProfileIsolation()
    {
        using var temp = new TempDirectory();
        string inbox = temp.CreateDirectory("inbox");
        await using var server = new RecordingHttpServer();
        Dictionary<string, string?> env = CliTestSupport.OnlineEnv(
            server.Url,
            inbox,
            profile: "hades",
            sessionId: "s-hades-session");

        server.Responses.Enqueue((200, SoulShowResponse(2, "dry_tactical")));
        CliRunResult show = await CliTestSupport.RunAsync(["soul", "show"], env);
        Assert.Equal(0, show.ExitCode);
        RecordedRpcRequest showRequest = Assert.Single(server.Requests);
        Assert.Equal("/api/soul", showRequest.Path);
        Assert.Equal("hades", showRequest.Query["profile"]);
        Assert.Equal("s-hades-session", showRequest.Query["session_id"]);

        server.Requests.Clear();
        server.Responses.Enqueue((200, SoulUpdateResponse(3, false, "Player asked", "dry_tactical")));
        CliRunResult update = await CliTestSupport.RunAsync(
            [
                "soul",
                "update",
                "--spoiler-guard",
                "no_spoilers",
                "--add-instruction",
                "Hades rule",
            ],
            env);
        Assert.Equal(0, update.ExitCode);
        RecordedRpcRequest updateRequest = Assert.Single(server.Requests);
        Assert.Equal("/api/soul", updateRequest.Path);
        JsonObject updateBody = Assert.IsType<JsonObject>(JsonNode.Parse(updateRequest.Body));
        Assert.Equal("hades", updateBody["profile"]!.GetValue<string>());
        Assert.Equal("s-hades-session", updateBody["session_id"]!.GetValue<string>());
        Assert.Equal("no_spoilers", updateBody["spoiler_guard"]!.GetValue<string>());

        server.Requests.Clear();
        server.Responses.Enqueue((200, SoulUpdateResponse(4, false, "Undid: Player asked", "dry_tactical")));
        CliRunResult undo = await CliTestSupport.RunAsync(["soul", "undo", "--rev", "3"], env);
        Assert.Equal(0, undo.ExitCode);
        RecordedRpcRequest undoRequest = Assert.Single(server.Requests);
        Assert.Equal("/api/soul/undo", undoRequest.Path);
        JsonObject undoBody = Assert.IsType<JsonObject>(JsonNode.Parse(undoRequest.Body));
        Assert.Equal("hades", undoBody["profile"]!.GetValue<string>());
        Assert.Equal("s-hades-session", undoBody["session_id"]!.GetValue<string>());
        Assert.Equal(3, undoBody["soul_rev"]!.GetValue<int>());
    }

    [Fact]
    public async Task OnlineCompactAndBusyExit4()
    {
        using var temp = new TempDirectory();
        string inbox = temp.CreateDirectory("inbox");
        await using var server = new RecordingHttpServer();
        Dictionary<string, string?> env = CliTestSupport.OnlineEnv(server.Url, inbox);

        server.Responses.Enqueue((
            202,
            new JsonObject
            {
                ["ok"] = true,
                ["status"] = "scheduled",
            }));
        CliRunResult scheduled = await CliTestSupport.RunAsync(["session", "compact"], env);
        Assert.Equal(0, scheduled.ExitCode);
        JsonObject scheduledJson = Assert.IsType<JsonObject>(scheduled.Json);
        Assert.Equal("scheduled", scheduledJson["status"]!.GetValue<string>());
        RecordedRpcRequest request = Assert.Single(server.Requests);
        Assert.Equal("/api/session/compact", request.Path);
        Assert.Equal(
            "after_turn",
            Assert.IsType<JsonObject>(JsonNode.Parse(request.Body))["when"]!.GetValue<string>());

        server.Requests.Clear();
        server.Responses.Enqueue((
            409,
            new JsonObject
            {
                ["ok"] = false,
                ["code"] = "busy",
                ["message"] = "Compaction is already running",
            }));
        CliRunResult busy = await CliTestSupport.RunAsync(["session", "compact"], env);
        Assert.Equal(4, busy.ExitCode);
        JsonObject busyJson = Assert.IsType<JsonObject>(busy.Json);
        Assert.False(busyJson["ok"]!.GetValue<bool>());
        Assert.Equal("busy", busyJson["code"]!.GetValue<string>());
        Assert.Equal(4, busyJson["exit_code"]!.GetValue<int>());

        server.Responses.Enqueue((
            200,
            new JsonObject
            {
                ["ok"] = true,
                ["status"] = "skipped",
                ["reason"] = "nothing_to_compact",
            }));
        CliRunResult skipped = await CliTestSupport.RunAsync(["session", "compact"], env);
        Assert.Equal(0, skipped.ExitCode);
        Assert.Equal("skipped", skipped.Json!["status"]!.GetValue<string>());

        server.Responses.Enqueue((
            202,
            new JsonObject
            {
                ["ok"] = true,
                ["status"] = "started",
            }));
        CliRunResult whenNow = await CliTestSupport.RunAsync(["session", "compact", "--when", "now"], env);
        Assert.Equal(0, whenNow.ExitCode);
        Assert.Equal(
            "now",
            Assert.IsType<JsonObject>(JsonNode.Parse(server.Requests[^1].Body))["when"]!.GetValue<string>());
    }

    [Fact]
    public async Task OnlineRemoteErrorsNormalizeAndMapExitCodes()
    {
        using var temp = new TempDirectory();
        string inbox = temp.CreateDirectory("inbox");
        await using var server = new RecordingHttpServer();
        Dictionary<string, string?> env = CliTestSupport.OnlineEnv(server.Url, inbox);

        server.Responses.Enqueue((401, null));
        CliRunResult unauthorized = await CliTestSupport.RunAsync(["show"], env);
        Assert.Equal(5, unauthorized.ExitCode);
        JsonObject unauthorizedJson = Assert.IsType<JsonObject>(unauthorized.Json);
        Assert.Equal("unauthorized", unauthorizedJson["code"]!.GetValue<string>());
        Assert.Equal(5, unauthorizedJson["exit_code"]!.GetValue<int>());
        Assert.Equal(
            "Backseat rejected the memory capability token",
            unauthorizedJson["message"]!.GetValue<string>());

        server.Responses.Enqueue((503, null));
        CliRunResult unreachable = await CliTestSupport.RunAsync(["show"], env);
        Assert.Equal(5, unreachable.ExitCode);
        Assert.Equal("unreachable", unreachable.Json!["code"]!.GetValue<string>());
        Assert.Equal(
            "Backseat request failed (HTTP 503)",
            unreachable.Json!["message"]!.GetValue<string>());

        server.Responses.Enqueue((400, null));
        CliRunResult invalidJson = await CliTestSupport.RunAsync(["show"], env);
        Assert.Equal(2, invalidJson.ExitCode);
        Assert.Equal("invalid_json", invalidJson.Json!["code"]!.GetValue<string>());

        server.Responses.Enqueue((504, null));
        CliRunResult timeout = await CliTestSupport.RunAsync(["show"], env);
        Assert.Equal(5, timeout.ExitCode);
        Assert.Equal("timeout", timeout.Json!["code"]!.GetValue<string>());

        server.Responses.Enqueue((
            422,
            new JsonObject
            {
                ["ok"] = false,
                ["code"] = "validation_error",
                ["message"] = "bad ops",
                ["hint"] = "fix it",
                ["details"] = new JsonObject { ["field"] = "ops[0]" },
            }));
        CliRunResult validation = await CliTestSupport.RunAsync(["show"], env);
        Assert.Equal(2, validation.ExitCode);
        JsonObject validationJson = Assert.IsType<JsonObject>(validation.Json);
        Assert.Equal("validation_error", validationJson["code"]!.GetValue<string>());
        Assert.Equal("bad ops", validationJson["message"]!.GetValue<string>());
        Assert.Equal("fix it", validationJson["hint"]!.GetValue<string>());
        Assert.Equal("ops[0]", validationJson["details"]!["field"]!.GetValue<string>());

        server.Responses.Enqueue((200, JsonValue.Create("<html>")));
        CliRunResult invalidResponse = await CliTestSupport.RunAsync(["show"], env);
        Assert.Equal(1, invalidResponse.ExitCode);
        JsonObject invalidResponseJson = Assert.IsType<JsonObject>(invalidResponse.Json);
        Assert.Equal("internal_error", invalidResponseJson["code"]!.GetValue<string>());
        Assert.Equal(
            "Backseat returned an invalid response (HTTP 200)",
            invalidResponseJson["message"]!.GetValue<string>());

        server.Responses.Enqueue((
            200,
            new JsonObject
            {
                ["ok"] = false,
                ["code"] = "needs_confirmation",
                ["exit_code"] = 3,
                ["message"] = "Would remove skills",
                ["hint"] = "Re-run with --confirm",
            }));
        CliRunResult confirmation = await CliTestSupport.RunAsync(["show"], env);
        Assert.Equal(3, confirmation.ExitCode);
        Assert.Equal("needs_confirmation", confirmation.Json!["code"]!.GetValue<string>());
        Assert.Equal(3, confirmation.Json!["exit_code"]!.GetValue<int>());
    }

    [Fact]
    public async Task OnlineApplyIgnoresProxyEnvironment()
    {
        using var temp = new TempDirectory();
        string inbox = temp.CreateDirectory("inbox");
        string opFile = temp.WriteFile("inbox/op-1.json", "{\"op\":\"gear.set\",\"from_clipboard\":1}");
        await using var server = new RecordingHttpServer();
        Dictionary<string, string?> env = CliTestSupport.OnlineEnv(server.Url, inbox);
        env["HTTP_PROXY"] = "http://127.0.0.1:1";
        env["HTTPS_PROXY"] = "http://127.0.0.1:1";
        env["ALL_PROXY"] = "http://127.0.0.1:1";
        server.Responses.Enqueue((200, RichApplyResponse()));

        CliRunResult result = await CliTestSupport.RunAsync(["apply", opFile], env);
        Assert.Equal(0, result.ExitCode);
        JsonObject output = Assert.IsType<JsonObject>(result.Json);
        Assert.True(output["ok"]!.GetValue<bool>());
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task OfflineShowApplyUndoAndHistoryRoundTrip()
    {
        using var temp = new TempDirectory();
        string configPath = CliTestSupport.WriteConfig(temp);
        string opsFile = temp.WriteFile(
            "ops.json",
            "{\"ops\":[{\"op\":\"notes.add\",\"text\":\"Offline note\"}]}");
        var env = new Dictionary<string, string?>(StringComparer.Ordinal);

        CliRunResult initial = await CliTestSupport.RunAsync(
            ["show", "--offline", "--config", configPath],
            env);
        Assert.Equal(0, initial.ExitCode);
        JsonObject initialJson = Assert.IsType<JsonObject>(initial.Json);
        Assert.True(initialJson["ok"]!.GetValue<bool>());
        Assert.Equal("poe2", initialJson["profile"]!.GetValue<string>());
        Assert.Equal(0, initialJson["rev"]!.GetValue<int>());
        Assert.Equal("poe2", initialJson["memory"]!["profile"]!.GetValue<string>());
        Assert.Empty(Assert.IsType<JsonArray>(initialJson["memory"]!["notes"]));
        Assert.NotNull(initialJson["gear"]);
        Assert.True(initialJson.ContainsKey("handoff"));
        Assert.Null(initialJson["handoff"]);

        CliRunResult textResult = await CliTestSupport.RunAsync(
            ["show", "--format", "text", "--offline", "--config", configPath],
            env);
        Assert.Equal(0, textResult.ExitCode);
        Assert.Contains("Profile: poe2", textResult.Stdout, StringComparison.Ordinal);
        Assert.Contains("Rev: 0", textResult.Stdout, StringComparison.Ordinal);
        Assert.Contains("[character]\n(empty)", textResult.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("[handoff]\n(none)", textResult.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.DoesNotContain('\u2014', textResult.Stdout);

        CliRunResult applied = await CliTestSupport.RunAsync(
            ["apply", opsFile, "--offline", "--config", configPath],
            env);
        Assert.Equal(0, applied.ExitCode);
        JsonObject appliedJson = Assert.IsType<JsonObject>(applied.Json);
        Assert.True(appliedJson["ok"]!.GetValue<bool>());
        Assert.Equal(1, appliedJson["rev"]!.GetValue<int>());
        Assert.False(appliedJson["dry_run"]!.GetValue<bool>());
        Assert.True(appliedJson["summary"]!.GetValue<string>().Length > 0);
        JsonObject change = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(appliedJson["changes"])));
        Assert.Equal("notes", change["kind"]!.GetValue<string>());
        Assert.True(change["label"]!.GetValue<string>().Length > 0);
        Assert.Equal(1, change["rev"]!.GetValue<int>());
        Assert.False(change.ContainsKey("origin"));
        Assert.True(File.Exists(opsFile));

        CliRunResult afterApply = await CliTestSupport.RunAsync(
            ["show", "--offline", "--config", configPath],
            env);
        JsonArray notes = Assert.IsType<JsonArray>(Assert.IsType<JsonObject>(afterApply.Json)["memory"]!["notes"]);
        Assert.Equal("Offline note", Assert.Single(notes)!["text"]!.GetValue<string>());

        CliRunResult history = await CliTestSupport.RunAsync(
            ["history", "--limit", "5", "--offline", "--config", configPath],
            env);
        Assert.Equal(0, history.ExitCode);
        JsonArray entries = Assert.IsType<JsonArray>(Assert.IsType<JsonObject>(history.Json)["entries"]);
        JsonObject latest = Assert.IsType<JsonObject>(entries[0]);
        Assert.Equal(1, latest["rev"]!.GetValue<int>());
        Assert.Equal("cli", latest["origin"]!.GetValue<string>());
        Assert.True(latest["summary"]!.GetValue<string>().Length > 0);
        Assert.NotEmpty(Assert.IsType<JsonArray>(latest["files"]));

        CliRunResult undone = await CliTestSupport.RunAsync(
            ["undo", "--offline", "--config", configPath],
            env);
        Assert.Equal(0, undone.ExitCode);
        JsonObject undoneJson = Assert.IsType<JsonObject>(undone.Json);
        Assert.True(undoneJson["ok"]!.GetValue<bool>());
        Assert.Equal(2, undoneJson["rev"]!.GetValue<int>());
        JsonObject undoChange = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(undoneJson["changes"])));
        Assert.Equal("notes", undoChange["kind"]!.GetValue<string>());
        Assert.False(undoChange.ContainsKey("origin"));

        CliRunResult afterUndo = await CliTestSupport.RunAsync(
            ["show", "--offline", "--config", configPath],
            env);
        Assert.Empty(Assert.IsType<JsonArray>(Assert.IsType<JsonObject>(afterUndo.Json)["memory"]!["notes"]));

        CliRunResult stdinApply = await CliTestSupport.RunAsync(
            ["apply", "--offline", "--config", configPath],
            env,
            stdin: "{\"op\":\"notes.add\",\"text\":\"Stdin note\"}");
        Assert.Equal(0, stdinApply.ExitCode);
        Assert.Equal(3, stdinApply.Json!["rev"]!.GetValue<int>());

        CliRunResult opsJsonApply = await CliTestSupport.RunAsync(
            ["apply", "--offline", "--config", configPath, "--ops-json", "{\"op\":\"notes.add\",\"text\":\"Json note\"}", "--reason", "why"],
            env);
        Assert.Equal(0, opsJsonApply.ExitCode);
        Assert.Equal(4, opsJsonApply.Json!["rev"]!.GetValue<int>());

        CliRunResult rawCharacter = await CliTestSupport.RunAsync(
            ["show", "--raw", "--section", "character", "--offline", "--config", configPath],
            env);
        Assert.Equal(0, rawCharacter.ExitCode);
        string characterRaw = Assert.IsType<JsonObject>(rawCharacter.Json)["data"]!.GetValue<string>();
        Assert.Equal(
            File.ReadAllText(Path.Combine(temp.Root, "profiles", "poe2_character.json")),
            characterRaw);

        string gearPath = Path.Combine(temp.Root, "profiles", "poe2_gear.md");
        File.WriteAllText(gearPath, "# gear raw\n");
        string handoffPath = Path.Combine(temp.Root, "profiles", "poe2_handoff.md");
        File.WriteAllText(handoffPath, "<!-- handoff -->\n");
        CliRunResult rawAll = await CliTestSupport.RunAsync(
            ["show", "--raw", "--offline", "--config", configPath],
            env);
        JsonObject rawObject = Assert.IsType<JsonObject>(rawAll.Json!["raw"]);
        Assert.Equal("# gear raw\n", rawObject["gear"]!.GetValue<string>());
        Assert.Equal("<!-- handoff -->\n", rawObject["handoff"]!.GetValue<string>());
        Assert.Equal(characterRaw, rawObject["character"]!.GetValue<string>());

        CliRunResult rawGear = await CliTestSupport.RunAsync(
            ["show", "--raw", "--section", "gear", "--offline", "--config", configPath],
            env);
        Assert.Equal("# gear raw\n", rawGear.Json!["data"]!.GetValue<string>());

        CliRunResult rawSkills = await CliTestSupport.RunAsync(
            ["show", "--raw", "--section", "skills", "--offline", "--config", configPath],
            env);
        Assert.IsType<JsonArray>(rawSkills.Json!["data"]);
    }

    [Fact]
    public async Task OfflineLocksAndErrorsFollowContract()
    {
        using var temp = new TempDirectory();
        string configPath = CliTestSupport.WriteConfig(temp);
        string opsFile = temp.WriteFile(
            "ops.json",
            "{\"ops\":[{\"op\":\"notes.add\",\"text\":\"Locked\"}]}");
        var env = new Dictionary<string, string?>(StringComparer.Ordinal);

        AppConfig cfg = new ConfigLoader().Load(configPath, createIfMissing: false);
        using (var holder = new MemoryService(cfg, acquireLock: true, strictLock: true))
        {
            CliRunResult applyLocked = await CliTestSupport.RunAsync(
                ["apply", opsFile, "--offline", "--config", configPath],
                env);
            Assert.Equal(6, applyLocked.ExitCode);
            JsonObject lockedJson = Assert.IsType<JsonObject>(applyLocked.Json);
            Assert.Equal("owner_locked", lockedJson["code"]!.GetValue<string>());
            Assert.Equal(6, lockedJson["exit_code"]!.GetValue<int>());
            Assert.True(lockedJson.ContainsKey("hint"));

            CliRunResult undoLocked = await CliTestSupport.RunAsync(
                ["undo", "--rev", "4", "--offline", "--config", configPath],
                env);
            Assert.Equal(6, undoLocked.ExitCode);
            Assert.Equal("owner_locked", undoLocked.Json!["code"]!.GetValue<string>());

            CliRunResult showWhileLocked = await CliTestSupport.RunAsync(
                ["show", "--offline", "--config", configPath],
                env);
            Assert.Equal(0, showWhileLocked.ExitCode);
        }

        CliRunResult compact = await CliTestSupport.RunAsync(
            ["session", "compact", "--offline", "--config", configPath],
            env);
        Assert.Equal(4, compact.ExitCode);
        JsonObject compactJson = Assert.IsType<JsonObject>(compact.Json);
        Assert.Equal("not_applicable", compactJson["code"]!.GetValue<string>());
        Assert.Equal(
            "Session compaction requires a running Backseat instance",
            compactJson["message"]!.GetValue<string>());

        CliRunResult unknownProfile = await CliTestSupport.RunAsync(
            ["show", "--profile", "ghost", "--offline", "--config", configPath],
            env);
        Assert.Equal(4, unknownProfile.ExitCode);
        Assert.Equal("not_applicable", unknownProfile.Json!["code"]!.GetValue<string>());
        Assert.Equal(
            "Unknown profile: ghost",
            unknownProfile.Json!["message"]!.GetValue<string>());

        CliRunResult badLimit = await CliTestSupport.RunAsync(
            ["history", "--limit", "0", "--offline", "--config", configPath],
            env);
        Assert.Equal(2, badLimit.ExitCode);
        JsonObject badLimitJson = Assert.IsType<JsonObject>(badLimit.Json);
        Assert.Equal("validation_error", badLimitJson["code"]!.GetValue<string>());
        Assert.Equal("history limit must be at least 1", badLimitJson["message"]!.GetValue<string>());

        CliRunResult generalShow = await CliTestSupport.RunAsync(
            ["show", "--profile", "general", "--offline", "--config", configPath],
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["BACKSEAT_PROFILE"] = "poe2",
            });
        Assert.Equal(0, generalShow.ExitCode);
        Assert.Equal("general", generalShow.Json!["profile"]!.GetValue<string>());
    }

    [Fact]
    public async Task ValidateWorksOfflineAndNeverContactsServer()
    {
        using var temp = new TempDirectory();
        string configPath = CliTestSupport.WriteConfig(temp);
        await using var server = new RecordingHttpServer();
        string inbox = temp.CreateDirectory("inbox");
        Dictionary<string, string?> env = CliTestSupport.OnlineEnv(server.Url, inbox);

        string valid = temp.WriteFile(
            "valid.json",
            "{\"reason\":\"test\",\"ops\":[{\"op\":\"notes.add\",\"text\":\"Prefers Chiming Staff\"}]}");
        CliRunResult validResult = await CliTestSupport.RunAsync(
            ["validate", valid, "--config", configPath],
            env);
        Assert.Equal(0, validResult.ExitCode);
        JsonObject validJson = Assert.IsType<JsonObject>(validResult.Json);
        Assert.True(validJson["ok"]!.GetValue<bool>());
        Assert.True(validJson["valid"]!.GetValue<bool>());
        Assert.Equal("poe2", validJson["profile"]!.GetValue<string>());
        Assert.Equal(1, validJson["ops"]!.GetValue<int>());
        Assert.Empty(server.Requests);

        string unknown = temp.WriteFile("unknown.json", "{\"ops\":[{\"op\":\"bogus.op\"}]}");
        CliRunResult unknownResult = await CliTestSupport.RunAsync(["validate", unknown], env);
        Assert.Equal(2, unknownResult.ExitCode);
        JsonObject unknownJson = Assert.IsType<JsonObject>(unknownResult.Json);
        Assert.Equal("validation_error", unknownJson["code"]!.GetValue<string>());
        Assert.Equal("Fix the ops JSON once and retry.", unknownJson["hint"]!.GetValue<string>());

        string badJson = temp.WriteFile("bad.json", "{not json");
        CliRunResult badJsonResult = await CliTestSupport.RunAsync(["validate", badJson], env);
        Assert.Equal(2, badJsonResult.ExitCode);
        JsonObject badJsonObj = Assert.IsType<JsonObject>(badJsonResult.Json);
        Assert.Equal("invalid_json", badJsonObj["code"]!.GetValue<string>());
        Assert.Equal(2, badJsonObj["exit_code"]!.GetValue<int>());

        string tooBig = temp.WriteFile(
            "big.json",
            "{\"ops\":[{\"op\":\"notes.add\",\"text\":\"" + new string('x', 64 * 1024) + "\"}]}");
        CliRunResult tooBigResult = await CliTestSupport.RunAsync(["validate", tooBig], env);
        Assert.Equal(2, tooBigResult.ExitCode);
        JsonObject tooBigJson = Assert.IsType<JsonObject>(tooBigResult.Json);
        Assert.Equal("validation_error", tooBigJson["code"]!.GetValue<string>());
        Assert.Contains("exceeds the 64 KB limit", tooBigJson["message"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(
            "Split the batch into smaller op files of at most 64 KB.",
            tooBigJson["hint"]!.GetValue<string>());

        string badUtf8 = temp.Combine("badutf8.json");
        File.WriteAllBytes(badUtf8, [0xff, 0xfe, 0x00]);
        CliRunResult badUtf8Result = await CliTestSupport.RunAsync(["validate", badUtf8], env);
        Assert.Equal(2, badUtf8Result.ExitCode);
        JsonObject badUtf8Json = Assert.IsType<JsonObject>(badUtf8Result.Json);
        Assert.Equal("invalid_json", badUtf8Json["code"]!.GetValue<string>());
        Assert.Contains("not valid UTF-8", badUtf8Json["message"]!.GetValue<string>(), StringComparison.Ordinal);

        CliRunResult missing = await CliTestSupport.RunAsync(["validate", "missing.json"], env);
        Assert.Equal(7, missing.ExitCode);
        JsonObject missingJson = Assert.IsType<JsonObject>(missing.Json);
        Assert.Equal("io_error", missingJson["code"]!.GetValue<string>());
        Assert.Equal("Ops file not found: missing.json", missingJson["message"]!.GetValue<string>());

        string singleOp = temp.WriteFile("single.json", "{\"op\":\"notes.add\",\"text\":\"Single\"}");
        CliRunResult singleResult = await CliTestSupport.RunAsync(["validate", singleOp], env);
        Assert.Equal(0, singleResult.ExitCode);
        Assert.Equal(1, singleResult.Json!["ops"]!.GetValue<int>());

        CliRunResult ghost = await CliTestSupport.RunAsync(
            ["validate", valid, "--profile", "ghost", "--config", configPath],
            env);
        Assert.Equal(4, ghost.ExitCode);
        JsonObject ghostJson = Assert.IsType<JsonObject>(ghost.Json);
        Assert.Equal("not_applicable", ghostJson["code"]!.GetValue<string>());
        Assert.Equal("Unknown profile: ghost", ghostJson["message"]!.GetValue<string>());

        CliRunResult general = await CliTestSupport.RunAsync(
            ["validate", valid, "--profile", "general", "--config", configPath],
            env);
        Assert.Equal(0, general.ExitCode);
        Assert.Equal("general", general.Json!["profile"]!.GetValue<string>());

        string genericGear = temp.WriteFile("generic_gear.json", "{\"op\":\"gear.remove\",\"slot\":\"Ring 1\"}");
        CliRunResult genericGearResult = await CliTestSupport.RunAsync(
            ["validate", genericGear, "--profile", "general", "--config", configPath],
            env);
        Assert.Equal(4, genericGearResult.ExitCode);
        Assert.Equal("not_applicable", genericGearResult.Json!["code"]!.GetValue<string>());
        Assert.Empty(server.Requests);

        CliRunResult missingArg = await CliTestSupport.RunAsync(["validate"], env);
        Assert.Equal(2, missingArg.ExitCode);
        Assert.Equal("", missingArg.Stdout);
        Assert.Contains("required: file", missingArg.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ParserHandlesHelpVersionAndUsageErrors()
    {
        CliRunResult help = await CliTestSupport.RunAsync(["--help"]);
        Assert.Equal(0, help.ExitCode);
        Assert.Contains("usage: backseat-mem", help.Stdout, StringComparison.Ordinal);
        Assert.Equal("", help.Stderr);

        CliRunResult version = await CliTestSupport.RunAsync(["--version"]);
        Assert.Equal(0, version.ExitCode);
        Assert.Contains("backseat-mem", version.Stdout, StringComparison.Ordinal);

        CliRunResult noArgs = await CliTestSupport.RunAsync([]);
        Assert.Equal(2, noArgs.ExitCode);
        Assert.Equal("", noArgs.Stdout);
        Assert.Contains("required: command", noArgs.Stderr, StringComparison.Ordinal);
        Assert.Contains("usage: backseat-mem", noArgs.Stderr, StringComparison.Ordinal);

        foreach (string[] badArgs in new[]
                 {
                     new[] { "show", "--section", "bogus" },
                     new[] { "show", "--format", "xml" },
                     new[] { "undo", "--rev", "abc" },
                     new[] { "history", "--limit", "abc" },
                     new[] { "apply", "--bogus" },
                     new[] { "show", "--rev", "3" },
                     new[] { "session" },
                     new[] { "session", "bogus" },
                     new[] { "unknown-cmd" },
                     new[] { "apply", "--file", "a.json", "--ops-json", "{}" },
                 })
        {
            CliRunResult bad = await CliTestSupport.RunAsync(badArgs);
            Assert.Equal(2, bad.ExitCode);
            Assert.Equal("", bad.Stdout);
            Assert.True(bad.Stderr.Length > 0, $"expected stderr for {string.Join(' ', badArgs)}");
        }

        using var temp = new TempDirectory();
        string configPath = CliTestSupport.WriteConfig(temp);
        CliRunResult globalsFirst = await CliTestSupport.RunAsync(
            ["--offline", "--config", configPath, "show"]);
        Assert.Equal(0, globalsFirst.ExitCode);
        Assert.Equal("poe2", globalsFirst.Json!["profile"]!.GetValue<string>());
    }

    [Fact]
    public async Task OnlineHistoryValidatesLimitBeforeRequest()
    {
        using var temp = new TempDirectory();
        string inbox = temp.CreateDirectory("inbox");
        await using var server = new RecordingHttpServer();
        Dictionary<string, string?> env = CliTestSupport.OnlineEnv(server.Url, inbox);

        CliRunResult badLimit = await CliTestSupport.RunAsync(["history", "--limit", "0"], env);
        Assert.Equal(2, badLimit.ExitCode);
        JsonObject badLimitJson = Assert.IsType<JsonObject>(badLimit.Json);
        Assert.Equal("validation_error", badLimitJson["code"]!.GetValue<string>());
        Assert.Empty(server.Requests);

        server.Responses.Enqueue((
            200,
            new JsonObject
            {
                ["entries"] = new JsonArray(
                    new JsonObject
                    {
                        ["rev"] = 10,
                        ["ts"] = "2026-12-16T00:00:00Z",
                        ["origin"] = "agent",
                        ["summary"] = "Updated Weapon",
                        ["kinds"] = new JsonArray("gear"),
                        ["files"] = new JsonArray(),
                        ["reason"] = "",
                        ["undoes"] = null,
                        ["undone"] = false,
                        ["undoable"] = true,
                    }),
            }));
        CliRunResult ok = await CliTestSupport.RunAsync(["history", "--limit", "999"], env);
        Assert.Equal(0, ok.ExitCode);
        JsonObject okJson = Assert.IsType<JsonObject>(ok.Json);
        Assert.True(okJson["ok"]!.GetValue<bool>());
        Assert.Equal("poe2", okJson["profile"]!.GetValue<string>());
        Assert.Equal(10, Assert.IsType<JsonArray>(okJson["entries"])[0]!["rev"]!.GetValue<int>());
        Assert.Equal("100", server.Requests[0].Query["limit"]);
        Assert.Equal("poe2", server.Requests[0].Query["profile"]);
        Assert.Equal("s-1234567890ab", server.Requests[0].Query["session_id"]);
    }

    [Fact]
    public async Task DoubleDash_command_is_validated_against_choices()
    {
        foreach (string[] args in new[]
                 {
                     new[] { "--", "bogus" },
                     new[] { "--", "--offline" },
                 })
        {
            CliRunResult result = await CliTestSupport.RunAsync(args);
            Assert.Equal(2, result.ExitCode);
            Assert.Equal("", result.Stdout);
            Assert.Contains("argument command: invalid choice:", result.Stderr, StringComparison.Ordinal);
            Assert.Contains($"'{args[1]}'", result.Stderr, StringComparison.Ordinal);
            Assert.Contains("usage: backseat-mem", result.Stderr, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Cancelled_token_emits_interrupted_envelope()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var options = new MemCliRunnerOptions
        {
            Stdout = stdout,
            Stderr = stderr,
            Stdin = new StringReader(""),
            GetEnvironmentVariable = _ => null,
        };
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        int exitCode = await new MemCliRunner(options).ExecuteAsync(["show", "--offline"], cts.Token);

        Assert.Equal(1, exitCode);
        Assert.Equal("", stderr.ToString());
        JsonObject json = Assert.IsType<JsonObject>(JsonNode.Parse(stdout.ToString()));
        Assert.False(json["ok"]!.GetValue<bool>());
        Assert.Equal("internal_error", json["code"]!.GetValue<string>());
        Assert.Equal("Interrupted", json["message"]!.GetValue<string>());
        Assert.Equal(1, json["exit_code"]!.GetValue<int>());
    }

    [Fact]
    public async Task Player_profile_show_apply_validate_online_and_offline()
    {
        using var temp = new TempDirectory();
        string configPath = CliTestSupport.WriteConfig(temp);
        string promptPath = Path.Combine(temp.Root, "profiles", "poe2.md");
        const string originalPrompt = "# Build Guide\nTarget build: Chaos Dot Witch\n";
        var env = new Dictionary<string, string?>(StringComparer.Ordinal);

        string setFile = temp.WriteFile(
            "set-profile.json",
            "{\"op\":\"player_profile.set\",\"bullets\":[\"New to PoE2\",\"No spoilers\"]}");
        CliRunResult setResult = await CliTestSupport.RunAsync(
            ["apply", setFile, "--offline", "--config", configPath],
            env);
        Assert.Equal(0, setResult.ExitCode);
        JsonObject setJson = Assert.IsType<JsonObject>(setResult.Json);
        Assert.Equal(1, setJson["rev"]!.GetValue<int>());
        Assert.Equal("Saved player profile", setJson["summary"]!.GetValue<string>());
        JsonObject setChange = Assert.IsType<JsonObject>(
            Assert.Single(Assert.IsType<JsonArray>(setJson["changes"])));
        Assert.Equal("player_profile", setChange["kind"]!.GetValue<string>());
        Assert.Equal("Saved player profile", setChange["label"]!.GetValue<string>());
        string afterSet = File.ReadAllText(promptPath);
        Assert.StartsWith(originalPrompt, afterSet, StringComparison.Ordinal);
        Assert.Contains("- New to PoE2", afterSet, StringComparison.Ordinal);
        Assert.Contains("- No spoilers", afterSet, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(
            temp.Root,
            "profiles",
            ".backseat-history",
            "poe2",
            "revs",
            "000001",
            "player-profile.md")));

        CliRunResult section = await CliTestSupport.RunAsync(
            ["show", "--section", "player_profile", "--offline", "--config", configPath],
            env);
        Assert.Equal(0, section.ExitCode);
        JsonObject sectionJson = Assert.IsType<JsonObject>(section.Json);
        Assert.Equal("player_profile", sectionJson["section"]!.GetValue<string>());
        Assert.Equal(
            ["New to PoE2", "No spoilers"],
            Assert.IsType<JsonArray>(sectionJson["data"])
                .Select(node => node!.GetValue<string>())
                .ToArray());

        CliRunResult allJson = await CliTestSupport.RunAsync(
            ["show", "--offline", "--config", configPath],
            env);
        Assert.Equal(
            ["New to PoE2", "No spoilers"],
            Assert.IsType<JsonArray>(
                    Assert.IsType<JsonObject>(allJson.Json)["memory"]!["player_profile"])
                .Select(node => node!.GetValue<string>())
                .ToArray());

        CliRunResult text = await CliTestSupport.RunAsync(
            ["show", "--format", "text", "--offline", "--config", configPath],
            env);
        Assert.Equal(0, text.ExitCode);
        string normalizedText = text.Stdout.Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains("[player_profile]", normalizedText, StringComparison.Ordinal);
        Assert.Contains("Player Profile:\n- New to PoE2\n- No spoilers", normalizedText, StringComparison.Ordinal);

        string clearFile = temp.WriteFile(
            "clear-profile.json",
            "{\"op\":\"player_profile.clear\"}");
        CliRunResult clearResult = await CliTestSupport.RunAsync(
            ["apply", clearFile, "--offline", "--config", configPath],
            env);
        Assert.Equal(0, clearResult.ExitCode);
        Assert.Equal("Cleared player profile", clearResult.Json!["summary"]!.GetValue<string>());
        Assert.Equal(originalPrompt, File.ReadAllText(promptPath));

        foreach (string file in new[] { setFile, clearFile })
        {
            CliRunResult validate = await CliTestSupport.RunAsync(
                ["validate", file, "--config", configPath],
                env);
            Assert.Equal(0, validate.ExitCode);
            Assert.True(validate.Json!["valid"]!.GetValue<bool>());
        }

        string inbox = temp.CreateDirectory("inbox");
        await using var server = new RecordingHttpServer();
        Dictionary<string, string?> onlineEnv = CliTestSupport.OnlineEnv(server.Url, inbox);

        JsonObject showResponse = CliTestSupport.SampleShowResponse();
        showResponse["memory"]!["player_profile"] = new JsonArray("New to PoE2", "No spoilers");
        server.Responses.Enqueue((200, showResponse));
        CliRunResult onlineShow = await CliTestSupport.RunAsync(
            ["show", "--section", "player_profile"],
            onlineEnv);
        Assert.Equal(0, onlineShow.ExitCode);
        Assert.Equal(
            ["New to PoE2", "No spoilers"],
            Assert.IsType<JsonArray>(onlineShow.Json!["data"])
                .Select(node => node!.GetValue<string>())
                .ToArray());

        server.Responses.Enqueue((
            200,
            new JsonObject
            {
                ["ok"] = true,
                ["rev"] = 7,
                ["summary"] = "Saved player profile",
                ["changes"] = new JsonArray(
                    new JsonObject
                    {
                        ["kind"] = "player_profile",
                        ["label"] = "Saved player profile",
                        ["rev"] = 7,
                        ["origin"] = "agent",
                        ["undoable"] = true,
                        ["undone"] = false,
                        ["undoes"] = null,
                    }),
                ["dry_run"] = false,
            }));
        string inboxFile = temp.WriteFile(
            "inbox/op-profile.json",
            "{\"op\":\"player_profile.set\",\"bullets\":[\"Voice pref\"]}");
        CliRunResult onlineApply = await CliTestSupport.RunAsync(
            ["apply", inboxFile],
            onlineEnv);
        Assert.Equal(0, onlineApply.ExitCode);
        Assert.False(File.Exists(inboxFile));
        RecordedRpcRequest applyRequest = Assert.Single(server.Requests, request => request.Method == "POST");
        Assert.Equal("/api/memory/ops", applyRequest.Path);
        JsonObject body = Assert.IsType<JsonObject>(JsonNode.Parse(applyRequest.Body));
        Assert.Equal(
            "player_profile.set",
            body["ops"]![0]!["op"]!.GetValue<string>());

        server.Requests.Clear();
        CliRunResult onlineValidate = await CliTestSupport.RunAsync(
            ["validate", setFile, "--config", configPath],
            onlineEnv);
        Assert.Equal(0, onlineValidate.ExitCode);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task OnlineMemoryListReadAndSearchForwardSessionAndParameters()
    {
        using var temp = new TempDirectory();
        string inbox = temp.CreateDirectory("inbox");
        await using var server = new RecordingHttpServer();
        Dictionary<string, string?> env = CliTestSupport.OnlineEnv(server.Url, inbox);

        JsonObject filesResponse = new()
        {
            ["ok"] = true,
            ["profile"] = "poe2",
            ["files"] = new JsonArray(
                new JsonObject
                {
                    ["relative_path"] = "MEMORY.md",
                    ["kind"] = "index",
                    ["display_name"] = "MEMORY.md",
                    ["size_bytes"] = 42,
                    ["line_count"] = 2,
                    ["updated_at"] = "2026-12-19T10:00:00.000Z",
                }),
        };
        server.Responses.Enqueue((200, filesResponse));
        CliRunResult list = await CliTestSupport.RunAsync(["memory", "list"], env);
        Assert.Equal(0, list.ExitCode);
        JsonObject listJson = CliTestSupport.SingleLineJson(list.Stdout);
        Assert.True(listJson["ok"]!.GetValue<bool>());
        Assert.Equal("poe2", listJson["profile"]!.GetValue<string>());
        Assert.Equal("MEMORY.md", listJson["files"]![0]!["relative_path"]!.GetValue<string>());
        RecordedRpcRequest listRequest = Assert.Single(server.Requests);
        Assert.Equal("GET", listRequest.Method);
        Assert.Equal("/api/memory/files", listRequest.Path);
        Assert.Equal("poe2", listRequest.Query["profile"]);
        Assert.Equal("s-1234567890ab", listRequest.Query["session_id"]);
        Assert.Equal("mem-token-abc", listRequest.Headers["X-Backseat-Mem-Token"]);

        server.Requests.Clear();
        server.Responses.Enqueue((
            200,
            new JsonObject
            {
                ["ok"] = true,
                ["profile"] = "poe2",
                ["target"] = "boss-notes",
                ["content"] = "# Boss notes\nDodge the slam.\n",
            }));
        CliRunResult read = await CliTestSupport.RunAsync(["memory", "read", "boss-notes"], env);
        Assert.Equal(0, read.ExitCode);
        JsonObject readJson = CliTestSupport.SingleLineJson(read.Stdout);
        Assert.Equal("boss-notes", readJson["target"]!.GetValue<string>());
        Assert.Equal("# Boss notes\nDodge the slam.\n", readJson["content"]!.GetValue<string>());
        RecordedRpcRequest readRequest = Assert.Single(server.Requests);
        Assert.Equal("/api/memory/file", readRequest.Path);
        Assert.Equal("boss-notes", readRequest.Query["target"]);
        Assert.Equal("s-1234567890ab", readRequest.Query["session_id"]);

        server.Requests.Clear();
        server.Responses.Enqueue((
            200,
            new JsonObject
            {
                ["ok"] = true,
                ["profile"] = "poe2",
                ["query"] = "Dodge the slam",
                ["hits"] = new JsonArray(
                    new JsonObject
                    {
                        ["relative_path"] = "boss-notes.md",
                        ["line_number"] = 2,
                        ["snippet"] = "Dodge the slam.",
                    }),
            }));
        CliRunResult search = await CliTestSupport.RunAsync(
            ["memory", "search", "Dodge the slam", "--limit", "999"],
            env);
        Assert.Equal(0, search.ExitCode);
        JsonObject searchJson = CliTestSupport.SingleLineJson(search.Stdout);
        Assert.Equal("boss-notes.md", searchJson["hits"]![0]!["relative_path"]!.GetValue<string>());
        RecordedRpcRequest searchRequest = Assert.Single(server.Requests);
        Assert.Equal("/api/memory/search", searchRequest.Path);
        Assert.Equal("Dodge the slam", searchRequest.Query["q"]);
        Assert.Equal("50", searchRequest.Query["limit"]);
        Assert.Equal("poe2", searchRequest.Query["profile"]);

        server.Requests.Clear();
        CliRunResult badLimit = await CliTestSupport.RunAsync(
            ["memory", "search", "hints", "--limit", "0"],
            env);
        Assert.Equal(2, badLimit.ExitCode);
        JsonObject badLimitJson = Assert.IsType<JsonObject>(badLimit.Json);
        Assert.Equal("validation_error", badLimitJson["code"]!.GetValue<string>());
        Assert.Contains("limit", badLimitJson["message"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
        Assert.Empty(server.Requests);

        server.Responses.Enqueue((
            422,
            new JsonObject
            {
                ["ok"] = false,
                ["code"] = "validation_error",
                ["exit_code"] = 2,
                ["message"] = "target: path escapes memory directory: ../escape",
                ["hint"] = "",
            }));
        CliRunResult remoteError = await CliTestSupport.RunAsync(["memory", "read", "../escape"], env);
        Assert.Equal(2, remoteError.ExitCode);
        Assert.Equal(
            "validation_error",
            Assert.IsType<JsonObject>(remoteError.Json)["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task OfflineMemoryCommandsListReadSearchAndRejectTraversal()
    {
        using var temp = new TempDirectory();
        string configPath = CliTestSupport.WriteConfig(temp);
        temp.WriteFile(
            "profiles/memory/poe2/MEMORY.md",
            "- 2026-12-19 Prefers light hints\n");
        temp.WriteFile(
            "profiles/memory/poe2/boss-notes.md",
            "# Boss notes\nDodge the slam.\n");
        temp.WriteFile(
            "profiles/memory/poe2/journal/2026-12.md",
            "- 2026-12-18 Beat Count Geonor\n");

        CliRunResult list = await CliTestSupport.RunAsync(
            ["memory", "list", "--offline", "--config", configPath]);
        Assert.Equal(0, list.ExitCode);
        JsonObject listJson = CliTestSupport.SingleLineJson(list.Stdout);
        Assert.True(listJson["ok"]!.GetValue<bool>());
        Assert.Equal("poe2", listJson["profile"]!.GetValue<string>());
        JsonArray files = Assert.IsType<JsonArray>(listJson["files"]);
        Assert.Equal(3, files.Count);
        Assert.Equal("MEMORY.md", files[0]!["relative_path"]!.GetValue<string>());
        Assert.Equal("index", files[0]!["kind"]!.GetValue<string>());
        Assert.Equal("boss-notes.md", files[1]!["relative_path"]!.GetValue<string>());
        Assert.Equal("journal/2026-12.md", files[2]!["relative_path"]!.GetValue<string>());

        CliRunResult read = await CliTestSupport.RunAsync(
            ["memory", "read", "boss-notes", "--offline", "--config", configPath]);
        Assert.Equal(0, read.ExitCode);
        JsonObject readJson = CliTestSupport.SingleLineJson(read.Stdout);
        Assert.Equal("boss-notes", readJson["target"]!.GetValue<string>());
        Assert.Equal("# Boss notes\nDodge the slam.\n", readJson["content"]!.GetValue<string>());

        CliRunResult readJournal = await CliTestSupport.RunAsync(
            ["memory", "read", "journal/2026-12", "--offline", "--config", configPath]);
        Assert.Equal(0, readJournal.ExitCode);
        Assert.Equal(
            "- 2026-12-18 Beat Count Geonor\n",
            CliTestSupport.SingleLineJson(readJournal.Stdout)["content"]!.GetValue<string>());

        CliRunResult search = await CliTestSupport.RunAsync(
            ["memory", "search", "SLAM", "--limit", "1", "--offline", "--config", configPath]);
        Assert.Equal(0, search.ExitCode);
        JsonObject searchJson = CliTestSupport.SingleLineJson(search.Stdout);
        Assert.Equal("SLAM", searchJson["query"]!.GetValue<string>());
        JsonObject hit = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(searchJson["hits"])));
        Assert.Equal("boss-notes.md", hit["relative_path"]!.GetValue<string>());
        Assert.Equal(2, hit["line_number"]!.GetValue<int>());
        Assert.Equal("Dodge the slam.", hit["snippet"]!.GetValue<string>());

        CliRunResult badLimit = await CliTestSupport.RunAsync(
            ["memory", "search", "SLAM", "--limit", "0", "--offline", "--config", configPath]);
        Assert.Equal(2, badLimit.ExitCode);
        Assert.Equal(
            "validation_error",
            Assert.IsType<JsonObject>(badLimit.Json)["code"]!.GetValue<string>());

        CliRunResult traversal = await CliTestSupport.RunAsync(
            ["memory", "read", "../escape", "--offline", "--config", configPath]);
        Assert.Equal(2, traversal.ExitCode);
        JsonObject traversalJson = Assert.IsType<JsonObject>(traversal.Json);
        Assert.Equal("validation_error", traversalJson["code"]!.GetValue<string>());
        Assert.Equal(2, traversalJson["exit_code"]!.GetValue<int>());
        Assert.True(traversalJson.ContainsKey("message"));

        CliRunResult missing = await CliTestSupport.RunAsync(
            ["memory", "read", "no-such-topic", "--offline", "--config", configPath]);
        Assert.Equal(2, missing.ExitCode);
        Assert.Equal(
            "validation_error",
            Assert.IsType<JsonObject>(missing.Json)["code"]!.GetValue<string>());

        CliRunResult missingTarget = await CliTestSupport.RunAsync(
            ["memory", "read", "--offline", "--config", configPath]);
        Assert.Equal(2, missingTarget.ExitCode);
        Assert.Contains("required: target", missingTarget.Stderr, StringComparison.Ordinal);

        CliRunResult disallowed = await CliTestSupport.RunAsync(
            ["memory", "list", "--limit", "5", "--offline", "--config", configPath]);
        Assert.Equal(2, disallowed.ExitCode);
        Assert.Contains("unrecognized arguments: --limit", disallowed.Stderr, StringComparison.Ordinal);

        string soulOps = temp.WriteFile("soul-op.json", "{\"op\":\"soul.save\",\"content\":\"hijack\"}");
        CliRunResult validateSoul = await CliTestSupport.RunAsync(
            ["validate", soulOps, "--config", configPath]);
        Assert.Equal(2, validateSoul.ExitCode);
        JsonObject soulJson = Assert.IsType<JsonObject>(validateSoul.Json);
        Assert.Equal("validation_error", soulJson["code"]!.GetValue<string>());
        Assert.Equal(
            "Soul is owner-controlled and cannot be modified by Backseat.",
            soulJson["message"]!.GetValue<string>());
    }

    private static JsonObject SoulShowResponse(int rev, string tone)
    {
        return new JsonObject
        {
            ["ok"] = true,
            ["soul_rev"] = rev,
            ["summary"] = "Dry & tactical \u00B7 Light hints \u00B7 Boss Mechanics",
            ["soul"] = new JsonObject
            {
                ["tone"] = tone,
                ["reply_length"] = "short_voice",
                ["spoiler_guard"] = "light_hints",
                ["focus_areas"] = new JsonArray("Boss Mechanics"),
                ["custom_instructions"] = "",
            },
        };
    }

    private static JsonObject SoulUpdateResponse(int rev, bool noOp, string summary, string tone)
    {
        return new JsonObject
        {
            ["ok"] = true,
            ["soul_rev"] = rev,
            ["no_op"] = noOp,
            ["summary"] = summary,
            ["soul"] = new JsonObject
            {
                ["tone"] = tone,
                ["reply_length"] = "detailed",
                ["spoiler_guard"] = "no_spoilers",
                ["focus_areas"] = new JsonArray("Boss Mechanics", "Builds & Gear"),
                ["custom_instructions"] = "- Keep callouts short",
            },
        };
    }

    [Fact]
    public async Task OnlineSoulShowUpdateAndUndoForwardRequests()
    {
        using var temp = new TempDirectory();
        string inbox = temp.CreateDirectory("inbox");
        await using var server = new RecordingHttpServer();
        Dictionary<string, string?> env = CliTestSupport.OnlineEnv(server.Url, inbox);

        server.Responses.Enqueue((200, SoulShowResponse(2, "dry_tactical")));
        CliRunResult show = await CliTestSupport.RunAsync(["soul", "show"], env);
        Assert.Equal(0, show.ExitCode);
        JsonObject showJson = CliTestSupport.SingleLineJson(show.Stdout);
        Assert.True(showJson["ok"]!.GetValue<bool>());
        Assert.Equal(2, showJson["soul_rev"]!.GetValue<int>());
        Assert.Equal("dry_tactical", showJson["soul"]!["tone"]!.GetValue<string>());
        RecordedRpcRequest showRequest = Assert.Single(server.Requests);
        Assert.Equal("GET", showRequest.Method);
        Assert.Equal("/api/soul", showRequest.Path);
        Assert.Equal("mem-token-abc", showRequest.Headers["X-Backseat-Mem-Token"]);
        Assert.Equal("poe2", showRequest.Query["profile"]);
        Assert.Equal("s-1234567890ab", showRequest.Query["session_id"]);

        server.Requests.Clear();
        server.Responses.Enqueue((200, SoulUpdateResponse(3, false, "Player asked", "dry_tactical")));
        CliRunResult update = await CliTestSupport.RunAsync(
            [
                "soul",
                "update",
                "--tone",
                "dry_tactical",
                "--reply-length",
                "detailed",
                "--spoiler-guard",
                "no_spoilers",
                "--add-focus",
                "Boss Mechanics",
                "--add-focus",
                "builds_and_gear",
                "--remove-focus",
                "Story & Quests",
                "--add-instruction",
                "Keep callouts short",
                "--remove-instruction",
                "Old rule",
                "--reason",
                "Player asked",
            ],
            env);
        Assert.Equal(0, update.ExitCode);
        JsonObject updateJson = CliTestSupport.SingleLineJson(update.Stdout);
        Assert.Equal(3, updateJson["soul_rev"]!.GetValue<int>());
        RecordedRpcRequest updateRequest = Assert.Single(server.Requests);
        Assert.Equal("POST", updateRequest.Method);
        Assert.Equal("/api/soul", updateRequest.Path);
        JsonObject updateBody = Assert.IsType<JsonObject>(JsonNode.Parse(updateRequest.Body));
        Assert.Equal("dry_tactical", updateBody["tone"]!.GetValue<string>());
        Assert.Equal("detailed", updateBody["reply_length"]!.GetValue<string>());
        Assert.Equal("no_spoilers", updateBody["spoiler_guard"]!.GetValue<string>());
        Assert.Equal(
            ["Boss Mechanics", "builds_and_gear"],
            ((JsonArray)updateBody["add_focus_areas"]!).Select(node => node!.GetValue<string>()).ToArray());
        Assert.Equal(
            ["Story & Quests"],
            ((JsonArray)updateBody["remove_focus_areas"]!).Select(node => node!.GetValue<string>()).ToArray());
        Assert.Equal("Keep callouts short", updateBody["add_custom_instruction"]!.GetValue<string>());
        Assert.Equal("Old rule", updateBody["remove_custom_instruction"]!.GetValue<string>());
        Assert.Equal("Player asked", updateBody["reason"]!.GetValue<string>());
        Assert.False(updateBody.ContainsKey("set_custom_instructions"));
        Assert.Equal("s-1234567890ab", updateBody["session_id"]!.GetValue<string>());
        Assert.Equal("poe2", updateBody["profile"]!.GetValue<string>());

        server.Requests.Clear();
        server.Responses.Enqueue((200, SoulUpdateResponse(4, false, "Cleared", "hype_friendly")));
        CliRunResult setEmpty = await CliTestSupport.RunAsync(
            ["soul", "update", "--set-instructions", ""],
            env);
        Assert.Equal(0, setEmpty.ExitCode);
        JsonObject setBody = Assert.IsType<JsonObject>(
            JsonNode.Parse(Assert.Single(server.Requests).Body));
        Assert.True(setBody.ContainsKey("set_custom_instructions"));
        Assert.Equal("", setBody["set_custom_instructions"]!.GetValue<string>());
        Assert.False(setBody.ContainsKey("add_custom_instruction"));
        Assert.False(setBody.ContainsKey("remove_custom_instruction"));

        server.Requests.Clear();
        server.Responses.Enqueue((200, SoulUpdateResponse(5, false, "Undid: Player asked", "hype_friendly")));
        CliRunResult undoWithRev = await CliTestSupport.RunAsync(
            ["soul", "undo", "--rev", "3"],
            env);
        Assert.Equal(0, undoWithRev.ExitCode);
        RecordedRpcRequest undoRequest = Assert.Single(server.Requests);
        Assert.Equal("POST", undoRequest.Method);
        Assert.Equal("/api/soul/undo", undoRequest.Path);
        JsonObject undoBody = Assert.IsType<JsonObject>(JsonNode.Parse(undoRequest.Body));
        Assert.Equal(3, undoBody["soul_rev"]!.GetValue<int>());
        Assert.Equal("s-1234567890ab", undoBody["session_id"]!.GetValue<string>());
        Assert.Equal("poe2", undoBody["profile"]!.GetValue<string>());

        server.Requests.Clear();
        server.Responses.Enqueue((200, SoulUpdateResponse(6, false, "Undid: Player asked", "hype_friendly")));
        CliRunResult undoLatest = await CliTestSupport.RunAsync(["soul", "undo"], env);
        Assert.Equal(0, undoLatest.ExitCode);
        JsonObject undoLatestBody = Assert.IsType<JsonObject>(
            JsonNode.Parse(Assert.Single(server.Requests).Body));
        Assert.False(undoLatestBody.ContainsKey("soul_rev"));
        Assert.Equal("s-1234567890ab", undoLatestBody["session_id"]!.GetValue<string>());
        Assert.Equal("poe2", undoLatestBody["profile"]!.GetValue<string>());

        server.Requests.Clear();
        server.Responses.Enqueue((
            422,
            new JsonObject
            {
                ["ok"] = false,
                ["code"] = "validation_error",
                ["exit_code"] = 2,
                ["message"] = "tone must be one of: calm_direct, hype_friendly, dry_tactical",
                ["hint"] = "",
            }));
        CliRunResult invalidTone = await CliTestSupport.RunAsync(
            ["soul", "update", "--tone", "chatty"],
            env);
        Assert.Equal(2, invalidTone.ExitCode);
        JsonObject invalidJson = Assert.IsType<JsonObject>(invalidTone.Json);
        Assert.Equal("validation_error", invalidJson["code"]!.GetValue<string>());
        Assert.Contains(
            "calm_direct, hype_friendly, dry_tactical",
            invalidJson["message"]!.GetValue<string>(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task OfflineSoulCommandsShowUpdateNoOpAndUndoError()
    {
        using var temp = new TempDirectory();
        string configPath = CliTestSupport.WriteConfig(temp);
        string soulPath = Path.Combine(temp.Root, "SOUL.md");

        CliRunResult showDefault = await CliTestSupport.RunAsync(
            ["soul", "show", "--offline", "--config", configPath]);
        Assert.Equal(0, showDefault.ExitCode);
        JsonObject showDefaultJson = CliTestSupport.SingleLineJson(showDefault.Stdout);
        Assert.True(showDefaultJson["ok"]!.GetValue<bool>());
        Assert.Equal(0, showDefaultJson["soul_rev"]!.GetValue<int>());
        Assert.Equal("Calm & direct \u00B7 Light hints \u00B7 Global", showDefaultJson["summary"]!.GetValue<string>());
        Assert.Equal("calm_direct", showDefaultJson["soul"]!["tone"]!.GetValue<string>());
        Assert.Equal("short_voice", showDefaultJson["soul"]!["reply_length"]!.GetValue<string>());
        Assert.Equal("light_hints", showDefaultJson["soul"]!["spoiler_guard"]!.GetValue<string>());
        Assert.Empty(Assert.IsType<JsonArray>(showDefaultJson["soul"]!["focus_areas"]));
        Assert.Equal("", showDefaultJson["soul"]!["custom_instructions"]!.GetValue<string>());
        Assert.False(File.Exists(soulPath));
        Assert.DoesNotContain("\u2014", showDefault.Stdout);

        string[] updateArgs =
        [
            "soul",
            "update",
            "--tone",
            "hype_friendly",
            "--reply-length",
            "balanced",
            "--spoiler-guard",
            "no_spoilers",
            "--add-focus",
            "builds_and_gear",
            "--add-instruction",
            "Celebrate boss kills",
            "--reason",
            "Player asked",
            "--offline",
            "--config",
            configPath,
        ];
        CliRunResult update = await CliTestSupport.RunAsync(updateArgs);
        Assert.Equal(0, update.ExitCode);
        JsonObject updateJson = CliTestSupport.SingleLineJson(update.Stdout);
        Assert.Equal(1, updateJson["soul_rev"]!.GetValue<int>());
        Assert.False(updateJson["no_op"]!.GetValue<bool>());
        Assert.Equal("Player asked", updateJson["summary"]!.GetValue<string>());
        Assert.Equal("hype_friendly", updateJson["soul"]!["tone"]!.GetValue<string>());
        Assert.Equal("balanced", updateJson["soul"]!["reply_length"]!.GetValue<string>());
        Assert.Equal("no_spoilers", updateJson["soul"]!["spoiler_guard"]!.GetValue<string>());
        Assert.Equal(
            ["Builds & Gear"],
            ((JsonArray)updateJson["soul"]!["focus_areas"]!).Select(node => node!.GetValue<string>()).ToArray());
        Assert.Equal("- Celebrate boss kills", updateJson["soul"]!["custom_instructions"]!.GetValue<string>());
        Assert.DoesNotContain("\u2014", update.Stdout);
        Assert.True(File.Exists(soulPath));
        string written = File.ReadAllText(soulPath);
        Assert.Contains("- Tone: Hype & friendly", written, StringComparison.Ordinal);
        Assert.DoesNotContain("## Custom Instructions", written, StringComparison.Ordinal);
        Assert.DoesNotContain("- Spoiler guard:", written, StringComparison.Ordinal);
        string coachingPath = Path.Combine(
            temp.Root,
            "profiles",
            "memory",
            "poe2",
            GameCoachingStore.FileName);
        Assert.True(File.Exists(coachingPath));
        string writtenCoaching = File.ReadAllText(coachingPath);
        Assert.Contains("- Spoiler guard: No spoilers", writtenCoaching, StringComparison.Ordinal);
        Assert.Contains("- Coaching focus: Builds & Gear", writtenCoaching, StringComparison.Ordinal);
        Assert.Contains("## Custom Instructions\n- Celebrate boss kills", writtenCoaching, StringComparison.Ordinal);

        CliRunResult showAfter = await CliTestSupport.RunAsync(
            ["soul", "show", "--offline", "--config", configPath]);
        Assert.Equal(0, showAfter.ExitCode);
        JsonObject showAfterJson = CliTestSupport.SingleLineJson(showAfter.Stdout);
        Assert.Equal("hype_friendly", showAfterJson["soul"]!["tone"]!.GetValue<string>());
        Assert.Equal("balanced", showAfterJson["soul"]!["reply_length"]!.GetValue<string>());

        CliRunResult noOp = await CliTestSupport.RunAsync(updateArgs);
        Assert.Equal(0, noOp.ExitCode);
        JsonObject noOpJson = CliTestSupport.SingleLineJson(noOp.Stdout);
        Assert.True(noOpJson["no_op"]!.GetValue<bool>());
        Assert.Equal(0, noOpJson["soul_rev"]!.GetValue<int>());
        Assert.Equal("No changes", noOpJson["summary"]!.GetValue<string>());

        CliRunResult emptyUpdate = await CliTestSupport.RunAsync(
            ["soul", "update", "--offline", "--config", configPath]);
        Assert.Equal(2, emptyUpdate.ExitCode);
        Assert.Equal(
            "Provide at least one Soul field to update.",
            Assert.IsType<JsonObject>(emptyUpdate.Json)["message"]!.GetValue<string>());

        CliRunResult invalidTone = await CliTestSupport.RunAsync(
            ["soul", "update", "--tone", "chatty", "--offline", "--config", configPath]);
        Assert.Equal(2, invalidTone.ExitCode);
        JsonObject invalidJson = Assert.IsType<JsonObject>(invalidTone.Json);
        Assert.Equal("validation_error", invalidJson["code"]!.GetValue<string>());
        Assert.Contains(
            "calm_direct, hype_friendly, dry_tactical",
            invalidJson["message"]!.GetValue<string>(),
            StringComparison.Ordinal);

        string contentBeforeUndo = File.ReadAllText(soulPath);
        CliRunResult undoLatest = await CliTestSupport.RunAsync(
            ["soul", "undo", "--offline", "--config", configPath]);
        Assert.Equal(4, undoLatest.ExitCode);
        JsonObject undoJson = Assert.IsType<JsonObject>(undoLatest.Json);
        Assert.Equal("history_conflict", undoJson["code"]!.GetValue<string>());
        Assert.Equal("No Soul changes to undo.", undoJson["message"]!.GetValue<string>());
        Assert.Equal(contentBeforeUndo, File.ReadAllText(soulPath));

        CliRunResult undoRev = await CliTestSupport.RunAsync(
            ["soul", "undo", "--rev", "1", "--offline", "--config", configPath]);
        Assert.Equal(4, undoRev.ExitCode);
        JsonObject undoRevJson = Assert.IsType<JsonObject>(undoRev.Json);
        Assert.Equal("history_conflict", undoRevJson["code"]!.GetValue<string>());
        Assert.Equal("Soul revision not found.", undoRevJson["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task CliParser_soul_commands_validate_shapes_and_help_lists_soul()
    {
        CliRunResult help = await CliTestSupport.RunAsync(["--help"]);
        Assert.Equal(0, help.ExitCode);
        Assert.Contains("soul show", help.Stdout, StringComparison.Ordinal);
        Assert.Contains("soul update", help.Stdout, StringComparison.Ordinal);
        Assert.Contains("soul undo", help.Stdout, StringComparison.Ordinal);
        Assert.Contains("{show,apply,validate,undo,history,session,memory,soul}", help.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2014", help.Stdout);

        foreach ((string[] args, string expected) in new[]
                 {
                     (new[] { "soul" }, "required: soul_command"),
                     (
                         new[] { "soul", "dance" },
                         "invalid choice: 'dance' (choose from 'show', 'update', 'undo')"),
                     (new[] { "soul", "show", "--tone", "dry_tactical" }, "unrecognized arguments: --tone"),
                     (new[] { "soul", "update", "--rev", "2" }, "unrecognized arguments: --rev"),
                     (new[] { "soul", "undo", "--add-focus", "Boss Mechanics" }, "unrecognized arguments: --add-focus"),
                 })
        {
            CliRunResult result = await CliTestSupport.RunAsync(args);
            Assert.Equal(2, result.ExitCode);
            Assert.Contains(expected, result.Stderr, StringComparison.Ordinal);
        }

        CliParseResult parsed = CliParser.Parse(
        [
            "soul",
            "update",
            "--add-focus",
            "Boss Mechanics",
            "--add-focus",
            "builds_and_gear",
            "--remove-focus",
            "Story & Quests",
            "--tone",
            "dry_tactical",
        ]);
        Assert.Null(parsed.Error);
        Assert.NotNull(parsed.Options);
        Assert.Equal("soul", parsed.Options!.Command);
        Assert.Equal("update", parsed.Options.SoulCommand);
        Assert.Equal("dry_tactical", parsed.Options.Tone);
        Assert.Equal(["Boss Mechanics", "builds_and_gear"], parsed.Options.AddFocusAreas);
        Assert.Equal(["Story & Quests"], parsed.Options.RemoveFocusAreas);
    }
}
