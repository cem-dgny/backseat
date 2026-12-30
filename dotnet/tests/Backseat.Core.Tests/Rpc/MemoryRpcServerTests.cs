using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using Backseat.Core.Contracts;
using Backseat.Core.Memory;
using Backseat.Core.Rpc;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Rpc;

public sealed class MemoryRpcServerTests
{
    private static async Task AssertErrorAsync(
        (int Status, JsonNode? Body) response,
        int expectedStatus,
        string expectedCode,
        int expectedExitCode)
    {
        Assert.Equal(expectedStatus, response.Status);
        JsonObject body = Assert.IsType<JsonObject>(response.Body);
        Assert.False(body["ok"]!.GetValue<bool>());
        Assert.Equal(expectedCode, body["code"]!.GetValue<string>());
        Assert.Equal(expectedExitCode, body["exit_code"]!.GetValue<int>());
        Assert.True(body.ContainsKey("details"));
    }

    [Fact]
    public async Task RequiresTokenOnAllRoutes()
    {
        var memory = new StubMemoryService();
        memory.Sessions["s1"] = "poe2";
        await using RpcTestHost host = RpcTestHost.Start(memory: memory);
        var routes = new (HttpMethod Method, string Path, JsonNode? Body)[]
        {
            (HttpMethod.Get, "/api/memory", null),
            (HttpMethod.Post, "/api/memory/ops", new JsonObject
            {
                ["session_id"] = "s1",
                ["ops"] = new JsonArray(),
            }),
            (HttpMethod.Post, "/api/memory/undo", new JsonObject { ["session_id"] = "s1" }),
            (HttpMethod.Get, "/api/memory/history", null),
            (HttpMethod.Post, "/api/session/compact", new JsonObject { ["when"] = "now" }),
            (HttpMethod.Get, "/api/session/handoff", null),
            (HttpMethod.Delete, "/api/session/handoff", null),
            (HttpMethod.Get, "/rpc/memory/show", null),
            (HttpMethod.Get, "/api/memory/files", null),
            (HttpMethod.Get, "/api/memory/file?target=MEMORY.md", null),
            (HttpMethod.Get, "/api/memory/search?q=x", null),
            (HttpMethod.Post, "/rpc/memory/apply", new JsonObject
            {
                ["session_id"] = "s1",
                ["ops"] = new JsonArray(),
            }),
        };

        foreach ((HttpMethod method, string path, JsonNode? body) in routes)
        {
            (int Status, JsonNode? MissingBody) = await host.SendAsync(method, path, body, token: "");
            await AssertErrorAsync((Status, MissingBody), 401, MemoryErrorCodes.Unauthorized, ExitCodes.Unreachable);

            (int WrongStatus, JsonNode? WrongBody) = await host.SendAsync(method, path, body, token: "wrong");
            await AssertErrorAsync((WrongStatus, WrongBody), 401, MemoryErrorCodes.Unauthorized, ExitCodes.Unreachable);

            (int UiStatus, JsonNode? UiBody) = await host.SendAsync(
                method,
                path,
                body,
                configure: request => request.Headers.TryAddWithoutValidation("X-Backseat-Token", host.Token),
                token: "");
            await AssertErrorAsync((UiStatus, UiBody), 401, MemoryErrorCodes.Unauthorized, ExitCodes.Unreachable);
        }

        Assert.Empty(memory.ApplyCalls);
        Assert.Empty(memory.UndoCalls);

        (int BearerStatus, _) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory",
            configure: request => request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {host.Token}"),
            token: "");
        Assert.Equal(200, BearerStatus);

        (int BadBearerStatus, _) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory",
            configure: request => request.Headers.TryAddWithoutValidation("Authorization", "Bearer nope"),
            token: "");
        Assert.Equal(401, BadBearerStatus);
    }

    [Fact]
    public async Task ValidatesHostAndOriginHeaders()
    {
        await using RpcTestHost host = RpcTestHost.Start(memory: new StubMemoryService());
        string[] acceptedHosts =
        [
            "127.0.0.1",
            "127.0.0.1:5173",
            "localhost",
            "localhost:8000",
            "[::1]",
            "[::1]:8000",
            "testserver",
        ];
        foreach (string value in acceptedHosts)
        {
            (int Status, _) = await host.SendAsync(
                HttpMethod.Get,
                "/api/memory",
                configure: request => request.Headers.Host = value);
            Assert.True(Status == 200, $"Host {value} returned {Status}");
        }

        string[] rejectedHosts =
        [
            "evil.example",
            "127.0.0.1.evil.example",
            "192.168.1.5",
            "localhost.evil:80",
        ];
        foreach (string value in rejectedHosts)
        {
            (int Status, JsonNode? Body) = await host.SendAsync(
                HttpMethod.Get,
                "/api/memory",
                configure: request => request.Headers.Host = value);
            await AssertErrorAsync((Status, Body), 403, MemoryErrorCodes.Forbidden, ExitCodes.NotApplicable);
            JsonObject body = Assert.IsType<JsonObject>(Body);
            Assert.Equal("Host header must be a loopback address", body["message"]!.GetValue<string>());
        }

        string[] acceptedOrigins =
        [
            "http://127.0.0.1",
            "http://127.0.0.1:5173",
            "http://localhost",
            "http://localhost:3000",
        ];
        foreach (string origin in acceptedOrigins)
        {
            (int Status, _) = await host.SendAsync(
                HttpMethod.Get,
                "/api/memory",
                configure: request => request.Headers.TryAddWithoutValidation("Origin", origin));
            Assert.True(Status == 200, $"Origin {origin} returned {Status}");
        }

        string[] rejectedOrigins =
        [
            "http://evil.example",
            "https://127.0.0.1:5173",
            "null",
            "http://127.0.0.1.evil.example",
            "http://localhost:80/path",
        ];
        foreach (string origin in rejectedOrigins)
        {
            (int Status, JsonNode? Body) = await host.SendAsync(
                HttpMethod.Get,
                "/api/memory",
                configure: request => request.Headers.TryAddWithoutValidation("Origin", origin));
            await AssertErrorAsync((Status, Body), 403, MemoryErrorCodes.Forbidden, ExitCodes.NotApplicable);
            JsonObject body = Assert.IsType<JsonObject>(Body);
            Assert.Equal("Origin header must be a loopback http origin", body["message"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task EnforcesCrossProfileSessionIsolation()
    {
        var memory = new StubMemoryService();
        memory.Sessions["s1"] = "poe2";
        memory.Sessions["s2"] = "general";
        memory.Sessions["s3"] = "ghost";
        await using RpcTestHost host = RpcTestHost.Start(memory: memory);

        (int Status, JsonNode? Body) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory?session_id=s2");
        Assert.Equal(200, Status);
        JsonObject view = Assert.IsType<JsonObject>(Body);
        Assert.Equal("general", view["memory"]!["profile"]!.GetValue<string>());

        (int MismatchStatus, JsonNode? MismatchBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory?session_id=s2&profile=poe2");
        await AssertErrorAsync((MismatchStatus, MismatchBody), 412, MemoryErrorCodes.ProfileMismatch, ExitCodes.NotApplicable);

        (int MissingStatus, JsonNode? MissingBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory?profile=poe2");
        await AssertErrorAsync((MissingStatus, MissingBody), 412, MemoryErrorCodes.UnknownSession, ExitCodes.NotApplicable);

        (int UnknownStatus, JsonNode? UnknownBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory?session_id=s-missing");
        await AssertErrorAsync((UnknownStatus, UnknownBody), 412, MemoryErrorCodes.UnknownSession, ExitCodes.NotApplicable);

        (int GhostStatus, JsonNode? GhostBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory?session_id=s3");
        await AssertErrorAsync((GhostStatus, GhostBody), 412, MemoryErrorCodes.UnknownSession, ExitCodes.NotApplicable);
        JsonObject ghost = Assert.IsType<JsonObject>(GhostBody);
        Assert.Contains("ghost", ghost["message"]!.GetValue<string>(), StringComparison.Ordinal);

        (int HeaderMismatchStatus, JsonNode? HeaderMismatchBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory?profile=poe2",
            configure: request => request.Headers.TryAddWithoutValidation(
                MemoryRpcApp.SessionHeader,
                "s2"));
        await AssertErrorAsync(
            (HeaderMismatchStatus, HeaderMismatchBody),
            412,
            MemoryErrorCodes.ProfileMismatch,
            ExitCodes.NotApplicable);

        (int HeaderStatus, JsonNode? HeaderBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory",
            configure: request => request.Headers.TryAddWithoutValidation(
                MemoryRpcApp.SessionHeader,
                "s2"));
        Assert.Equal(200, HeaderStatus);
        Assert.Equal(
            "general",
            Assert.IsType<JsonObject>(HeaderBody)["memory"]!["profile"]!.GetValue<string>());

        (int HistoryStatus, _) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory/history?session_id=s2&profile=general");
        Assert.Equal(200, HistoryStatus);

        (int HistoryMismatchStatus, JsonNode? HistoryMismatchBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory/history?session_id=s2&profile=poe2");
        await AssertErrorAsync(
            (HistoryMismatchStatus, HistoryMismatchBody),
            412,
            MemoryErrorCodes.ProfileMismatch,
            ExitCodes.NotApplicable);

        (int WriteStatus, _) = await host.SendAsync(
            HttpMethod.Post,
            "/api/memory/ops",
            new JsonObject
            {
                ["session_id"] = "s1",
                ["profile"] = "general",
                ["ops"] = new JsonArray(),
            });
        Assert.Equal(200, WriteStatus);
        Assert.Single(memory.ApplyCalls);
        Assert.Equal("poe2", memory.ApplyCalls[0].Profile);
        Assert.Equal("s1", memory.ApplyCalls[0].SessionId);
        Assert.Equal(MemoryOrigin.Agent, memory.ApplyCalls[0].Origin);

        (int HeaderWriteStatus, _) = await host.SendAsync(
            HttpMethod.Post,
            "/api/memory/ops",
            new JsonObject
            {
                ["profile"] = "general",
                ["ops"] = new JsonArray(),
            },
            configure: request => request.Headers.TryAddWithoutValidation(
                MemoryRpcApp.SessionHeader,
                "s1"));
        Assert.Equal(200, HeaderWriteStatus);
        Assert.Equal(2, memory.ApplyCalls.Count);
        Assert.Equal("poe2", memory.ApplyCalls[1].Profile);

        (int UndoStatus, _) = await host.SendAsync(
            HttpMethod.Post,
            "/api/memory/undo",
            new JsonObject
            {
                ["session_id"] = "s1",
                ["profile"] = "general",
                ["rev"] = 4,
            });
        Assert.Equal(200, UndoStatus);
        Assert.Single(memory.UndoCalls);
        Assert.Equal(("poe2", (int?)4, MemoryOrigin.Agent), memory.UndoCalls[0]);

        (int HandoffHeaderStatus, JsonNode? HandoffHeaderBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/session/handoff?profile=poe2",
            configure: request => request.Headers.TryAddWithoutValidation(
                MemoryRpcApp.SessionHeader,
                "s2"));
        Assert.Equal(200, HandoffHeaderStatus);
        Assert.Null(HandoffHeaderBody);

        (int HandoffStatus, JsonNode? HandoffBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/session/handoff?profile=poe2");
        Assert.Equal(200, HandoffStatus);
        Assert.Null(HandoffBody);
    }

    [Fact]
    public async Task HandoffRoutesIgnoreSessionHeader()
    {
        var memory = new StubMemoryService();
        memory.Sessions["s2"] = "general";
        memory.HandoffValue = new HandoffInfo
        {
            Profile = "poe2",
            CreatedAt = "2026-12-16T12:00:00Z",
            TurnsSummarized = 3,
            Reason = CompactionReason.Manual,
            CurrentGoal = ["Finish Act 3"],
        };
        await using RpcTestHost host = RpcTestHost.Start(memory: memory);

        (int GetStatus, JsonNode? GetBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/session/handoff?profile=poe2",
            configure: request => request.Headers.TryAddWithoutValidation(
                MemoryRpcApp.SessionHeader,
                "s2"));
        Assert.Equal(200, GetStatus);
        Assert.Equal("poe2", Assert.IsType<JsonObject>(GetBody)!["profile"]!.GetValue<string>());

        (int UnknownGetStatus, _) = await host.SendAsync(
            HttpMethod.Get,
            "/api/session/handoff?profile=general",
            configure: request => request.Headers.TryAddWithoutValidation(
                MemoryRpcApp.SessionHeader,
                "s-stale"));
        Assert.Equal(200, UnknownGetStatus);

        (int DeleteStatus, JsonNode? DeleteBody) = await host.SendAsync(
            HttpMethod.Delete,
            "/api/session/handoff?profile=poe2",
            configure: request => request.Headers.TryAddWithoutValidation(
                MemoryRpcApp.SessionHeader,
                "s2"));
        Assert.Equal(200, DeleteStatus);
        JsonObject deleted = Assert.IsType<JsonObject>(DeleteBody);
        Assert.True(deleted["ok"]!.GetValue<bool>());
        Assert.Single(memory.ClearHandoffCalls);
        Assert.Equal("poe2", memory.ClearHandoffCalls[0].Profile);
    }

    [Fact]
    public async Task ShowRawReturnsFileTextsAndSupportsRpcAlias()
    {
        await using RpcTestHost host = RpcTestHost.Start();
        host.RealService.BindSession("s1", "poe2");
        GameProfile profile = host.Cfg.Profiles["poe2"];
        File.WriteAllText(profile.GearFile, "# gear raw\n");
        File.WriteAllText(profile.CharacterFile, "{\"notes\": []}\n");
        File.WriteAllText(profile.HandoffFile, "<!-- handoff -->\n");

        (int PlainStatus, JsonNode? PlainBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory?session_id=s1");
        Assert.Equal(200, PlainStatus);
        JsonObject plain = Assert.IsType<JsonObject>(PlainBody);
        Assert.False(plain.ContainsKey("raw"));
        Assert.Equal("poe2", plain["memory"]!["profile"]!.GetValue<string>());
        JsonObject passives = Assert.IsType<JsonObject>(plain["memory"]!["passives"]);
        Assert.NotNull(passives["keystones"]);
        Assert.NotNull(passives["notables"]);
        Assert.NotNull(passives["ascendancy"]);
        Assert.True(plain.ContainsKey("handoff"));
        Assert.Null(plain["handoff"]);

        (int RawStatus, JsonNode? RawBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory?session_id=s1&raw=1");
        Assert.Equal(200, RawStatus);
        JsonObject raw = Assert.IsType<JsonObject>(RawBody);
        Assert.Equal("# gear raw\n", raw["raw"]!["gear"]!.GetValue<string>());
        Assert.Equal("{\"notes\": []}\n", raw["raw"]!["character"]!.GetValue<string>());
        Assert.Equal("<!-- handoff -->\n", raw["raw"]!["handoff"]!.GetValue<string>());

        (int AliasStatus, JsonNode? AliasBody) = await host.SendAsync(
            HttpMethod.Get,
            "/rpc/memory/show?session_id=s1&raw=1");
        Assert.Equal(200, AliasStatus);
        JsonObject alias = Assert.IsType<JsonObject>(AliasBody);
        Assert.Equal("# gear raw\n", alias["raw"]!["gear"]!.GetValue<string>());

        (int FalsyStatus, JsonNode? FalsyBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory?session_id=s1&raw=no");
        Assert.Equal(200, FalsyStatus);
        Assert.False(Assert.IsType<JsonObject>(FalsyBody).ContainsKey("raw"));
    }

    [Fact]
    public async Task ApplyValidatesOpsAndReturnsRichChanges()
    {
        await using RpcTestHost host = RpcTestHost.Start();
        host.RealService.BindSession("s1", "poe2");

        (int Status, JsonNode? Body) = await host.SendAsync(
            HttpMethod.Post,
            "/api/memory/ops",
            new JsonObject
            {
                ["session_id"] = "s1",
                ["ops"] = new JsonArray(
                    new JsonObject
                    {
                        ["op"] = "notes.add",
                        ["text"] = "Prefers Chiming Staff",
                    }),
                ["reason"] = "Player note",
            });
        Assert.Equal(200, Status);
        JsonObject result = Assert.IsType<JsonObject>(Body);
        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.True(result["rev"]!.GetValue<int>() > 0);
        Assert.False(result["dry_run"]!.GetValue<bool>());
        JsonArray changes = Assert.IsType<JsonArray>(result["changes"]);
        JsonObject change = Assert.IsType<JsonObject>(Assert.Single(changes));
        Assert.Equal("notes", change["kind"]!.GetValue<string>());
        Assert.Equal("agent", change["origin"]!.GetValue<string>());
        Assert.True(change["undoable"]!.GetValue<bool>());
        Assert.False(change["undone"]!.GetValue<bool>());
        Assert.True(change.ContainsKey("undoes"));
        Assert.Null(change["undoes"]);

        (int DryStatus, JsonNode? DryBody) = await host.SendAsync(
            HttpMethod.Post,
            "/api/memory/ops",
            new JsonObject
            {
                ["session_id"] = "s1",
                ["ops"] = new JsonArray(
                    new JsonObject
                    {
                        ["op"] = "notes.add",
                        ["text"] = "Dry run note",
                    }),
                ["dry_run"] = true,
            });
        Assert.Equal(200, DryStatus);
        Assert.True(Assert.IsType<JsonObject>(DryBody)["dry_run"]!.GetValue<bool>());

        (int MemoryStatus, JsonNode? MemoryBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory?session_id=s1");
        Assert.Equal(200, MemoryStatus);
        JsonArray notes = Assert.IsType<JsonArray>(
            Assert.IsType<JsonObject>(MemoryBody)["memory"]!["notes"]);
        Assert.Single(notes);
        Assert.Equal("Prefers Chiming Staff", notes[0]!["text"]!.GetValue<string>());

        (int MissingOpsStatus, JsonNode? MissingOpsBody) = await host.SendAsync(
            HttpMethod.Post,
            "/api/memory/ops",
            new JsonObject { ["session_id"] = "s1" });
        await AssertErrorAsync((MissingOpsStatus, MissingOpsBody), 422, MemoryErrorCodes.ValidationError, ExitCodes.Invalid);

        (int BadOpStatus, JsonNode? BadOpBody) = await host.SendAsync(
            HttpMethod.Post,
            "/api/memory/ops",
            new JsonObject
            {
                ["session_id"] = "s1",
                ["ops"] = new JsonArray("not-an-object"),
            });
        await AssertErrorAsync((BadOpStatus, BadOpBody), 422, MemoryErrorCodes.ValidationError, ExitCodes.Invalid);

        (int BadReasonStatus, JsonNode? BadReasonBody) = await host.SendAsync(
            HttpMethod.Post,
            "/api/memory/ops",
            new JsonObject
            {
                ["session_id"] = "s1",
                ["ops"] = new JsonArray(),
                ["reason"] = 5,
            });
        await AssertErrorAsync((BadReasonStatus, BadReasonBody), 422, MemoryErrorCodes.ValidationError, ExitCodes.Invalid);

        (int BadConfirmStatus, JsonNode? BadConfirmBody) = await host.SendAsync(
            HttpMethod.Post,
            "/api/memory/ops",
            new JsonObject
            {
                ["session_id"] = "s1",
                ["ops"] = new JsonArray(),
                ["confirm"] = "yes",
            });
        await AssertErrorAsync((BadConfirmStatus, BadConfirmBody), 422, MemoryErrorCodes.ValidationError, ExitCodes.Invalid);
    }

    [Fact]
    public async Task MapsMemoryOpErrorsToExactHttpStatuses()
    {
        var cases = new (string Code, int Status, int ExitCode)[]
        {
            ("validation_error", 422, 2),
            ("needs_confirmation", 409, 3),
            ("not_applicable", 412, 4),
            ("history_conflict", 409, 4),
            ("owner_locked", 423, 6),
            ("io_error", 500, 7),
            ("unknown_code", 500, 1),
            ("busy", 409, 4),
            ("forbidden", 403, 4),
            ("unauthorized", 401, 5),
        };
        foreach ((string code, int status, int exitCode) in cases)
        {
            var memory = new StubMemoryService();
            memory.Sessions["s1"] = "poe2";
            memory.ApplyError = new MemoryOpError(
                code,
                $"failed with {code}",
                "try again",
                new Dictionary<string, object?>(StringComparer.Ordinal) { ["field"] = "ops[0]" });
            await using RpcTestHost host = RpcTestHost.Start(memory: memory);
            (int ActualStatus, JsonNode? Body) = await host.SendAsync(
                HttpMethod.Post,
                "/api/memory/ops",
                new JsonObject
                {
                    ["session_id"] = "s1",
                    ["ops"] = new JsonArray(new JsonObject { ["op"] = "notes.add", ["text"] = "x" }),
                });
            await AssertErrorAsync((ActualStatus, Body), status, code, exitCode);
            JsonObject body = Assert.IsType<JsonObject>(Body);
            Assert.Equal($"failed with {code}", body["message"]!.GetValue<string>());
            Assert.Equal("try again", body["hint"]!.GetValue<string>());
            Assert.Equal("ops[0]", body["details"]!["field"]!.GetValue<string>());
        }

        var noDetails = new StubMemoryService();
        noDetails.Sessions["s1"] = "poe2";
        noDetails.ApplyError = new MemoryOpError("validation_error", "bad op");
        await using RpcTestHost noDetailsHost = RpcTestHost.Start(memory: noDetails);
        (int NoDetailsStatus, JsonNode? NoDetailsBody) = await noDetailsHost.SendAsync(
            HttpMethod.Post,
            "/api/memory/ops",
            new JsonObject
            {
                ["session_id"] = "s1",
                ["ops"] = new JsonArray(),
            });
        Assert.Equal(422, NoDetailsStatus);
        JsonObject noDetailsObj = Assert.IsType<JsonObject>(NoDetailsBody);
        Assert.True(noDetailsObj.ContainsKey("details"));
        Assert.Null(noDetailsObj["details"]);
    }

    [Fact]
    public async Task RejectsOversizedBodyWith413()
    {
        var memory = new StubMemoryService();
        memory.Sessions["s1"] = "poe2";
        await using RpcTestHost host = RpcTestHost.Start(memory: memory);
        var big = new JsonObject
        {
            ["session_id"] = "s1",
            ["ops"] = new JsonArray(
                new JsonObject
                {
                    ["op"] = "notes.add",
                    ["text"] = new string('x', 64 * 1024),
                }),
        };
        (int Status, JsonNode? Body) = await host.SendAsync(HttpMethod.Post, "/api/memory/ops", big);
        Assert.Equal(413, Status);
        JsonObject body = Assert.IsType<JsonObject>(Body);
        Assert.False(body["ok"]!.GetValue<bool>());
        Assert.Equal("payload_too_large", body["code"]!.GetValue<string>());
        Assert.Equal("Request body exceeds the 64 KB limit", body["message"]!.GetValue<string>());
        Assert.Equal("Send a smaller ops payload.", body["hint"]!.GetValue<string>());

        var undoBig = new JsonObject
        {
            ["session_id"] = "s1",
            ["profile"] = new string('p', 64 * 1024),
        };
        (int UndoStatus, JsonNode? UndoBody) = await host.SendAsync(HttpMethod.Post, "/api/memory/undo", undoBig);
        Assert.Equal(413, UndoStatus);
        Assert.Equal("payload_too_large", Assert.IsType<JsonObject>(UndoBody)["code"]!.GetValue<string>());
        Assert.Empty(memory.ApplyCalls);
        Assert.Empty(memory.UndoCalls);
    }

    [Fact]
    public async Task RejectsChunkedTransferEncodingWith400()
    {
        await using RpcTestHost host = RpcTestHost.Start(memory: new StubMemoryService());
        string raw =
            "POST /api/memory/ops HTTP/1.1\r\n"
            + $"Host: 127.0.0.1:{host.Server.Port}\r\n"
            + $"X-Backseat-Mem-Token: {host.Token}\r\n"
            + "Transfer-Encoding: chunked\r\n"
            + "\r\n";
        (int Status, string Body) = await RpcTestSupport.SendRawRequestAsync(host.BaseUrl, raw);
        Assert.Equal(400, Status);
        JsonObject body = Assert.IsType<JsonObject>(JsonNode.Parse(Body));
        Assert.Equal("invalid_json", body["code"]!.GetValue<string>());
    }

    [Fact]
    public async Task EmitsToolStepAroundAgentApplyAndOnFailure()
    {
        var memory = new StubMemoryService();
        memory.Sessions["s1"] = "poe2";
        var bus = new RecordingRpcBus { TurnId = "t1" };
        await using RpcTestHost host = RpcTestHost.Start(memory: memory, bus: bus);
        var payload = new JsonObject
        {
            ["session_id"] = "s1",
            ["ops"] = new JsonArray(new JsonObject { ["op"] = "notes.add", ["text"] = "hi" }),
        };

        (int Status, _) = await host.SendAsync(HttpMethod.Post, "/api/memory/ops", payload);
        Assert.Equal(200, Status);
        Assert.Equal(
            new[] { ("t1", MemoryRpcApp.ToolStepLabel, false), ("t1", MemoryRpcApp.ToolStepLabel, true) },
            bus.Steps);

        bus.Steps.Clear();
        memory.ApplyError = new MemoryOpError("validation_error", "bad op", "fix it");
        (int FailStatus, _) = await host.SendAsync(HttpMethod.Post, "/api/memory/ops", payload);
        Assert.Equal(422, FailStatus);
        Assert.Equal(
            new[] { ("t1", MemoryRpcApp.ToolStepLabel, false), ("t1", MemoryRpcApp.ToolStepLabel, true) },
            bus.Steps);

        bus.Steps.Clear();
        bus.TurnId = null;
        memory.ApplyError = null;
        (int NoTurnStatus, _) = await host.SendAsync(HttpMethod.Post, "/api/memory/ops", payload);
        Assert.Equal(200, NoTurnStatus);
        Assert.Empty(bus.Steps);
    }

    [Fact]
    public async Task UndoEndpointResolvesSessionAndValidatesRev()
    {
        var memory = new StubMemoryService();
        memory.Sessions["s1"] = "poe2";
        await using RpcTestHost host = RpcTestHost.Start(memory: memory);

        (int Status, JsonNode? Body) = await host.SendAsync(
            HttpMethod.Post,
            "/api/memory/undo",
            new JsonObject
            {
                ["session_id"] = "s1",
                ["profile"] = "general",
                ["rev"] = 10,
            });
        Assert.Equal(200, Status);
        JsonObject result = Assert.IsType<JsonObject>(Body);
        Assert.True(result["ok"]!.GetValue<bool>());
        Assert.Equal(11, result["rev"]!.GetValue<int>());
        Assert.False(result["dry_run"]!.GetValue<bool>());
        JsonObject change = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(result["changes"])));
        Assert.Equal(10, change["undoes"]!.GetValue<int>());
        Assert.Equal("agent", change["origin"]!.GetValue<string>());
        Assert.Equal(("poe2", (int?)10, MemoryOrigin.Agent), memory.UndoCalls[0]);

        (int MissingStatus, JsonNode? MissingBody) = await host.SendAsync(
            HttpMethod.Post,
            "/api/memory/undo",
            new JsonObject { ["profile"] = "poe2" });
        await AssertErrorAsync((MissingStatus, MissingBody), 412, MemoryErrorCodes.UnknownSession, ExitCodes.NotApplicable);

        foreach (JsonNode badRev in new JsonNode[]
                 {
                     JsonValue.Create("10")!,
                     JsonValue.Create(true)!,
                     JsonValue.Create(10.5)!,
                 })
        {
            var payload = new JsonObject
            {
                ["session_id"] = "s1",
                ["rev"] = badRev,
            };
            (int BadStatus, JsonNode? BadBody) = await host.SendAsync(HttpMethod.Post, "/api/memory/undo", payload);
            await AssertErrorAsync((BadStatus, BadBody), 422, MemoryErrorCodes.ValidationError, ExitCodes.Invalid);
            Assert.Equal(
                "rev must be an integer",
                Assert.IsType<JsonObject>(BadBody)["message"]!.GetValue<string>());
        }

        (int EmptyStatus, JsonNode? EmptyBody) = await host.SendAsync(HttpMethod.Post, "/api/memory/undo");
        await AssertErrorAsync((EmptyStatus, EmptyBody), 412, MemoryErrorCodes.UnknownSession, ExitCodes.NotApplicable);
        Assert.Single(memory.UndoCalls);
    }

    [Fact]
    public async Task HistoryEndpointAppliesLimitRules()
    {
        var memory = new StubMemoryService();
        memory.Sessions["s1"] = "poe2";
        await using RpcTestHost host = RpcTestHost.Start(memory: memory);

        (int Status, JsonNode? Body) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory/history?session_id=s1&limit=5");
        Assert.Equal(200, Status);
        JsonObject result = Assert.IsType<JsonObject>(Body);
        JsonObject entry = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(result["entries"])));
        Assert.Equal(10, entry["rev"]!.GetValue<int>());
        Assert.Equal("agent", entry["origin"]!.GetValue<string>());
        Assert.Equal("gear", Assert.IsType<JsonArray>(entry["kinds"])[0]!.GetValue<string>());

        (int CappedStatus, _) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory/history?session_id=s1&limit=999");
        Assert.Equal(200, CappedStatus);

        (int DefaultStatus, _) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory/history?session_id=s1");
        Assert.Equal(200, DefaultStatus);

        (int AliasStatus, _) = await host.SendAsync(
            HttpMethod.Get,
            "/rpc/memory/history?session_id=s1&limit=3");
        Assert.Equal(200, AliasStatus);

        Assert.Equal(
            new[] { ("poe2", 5), ("poe2", 100), ("poe2", 20), ("poe2", 3) },
            memory.HistoryCalls);

        (int BadStatus, JsonNode? BadBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory/history?session_id=s1&limit=zero");
        await AssertErrorAsync((BadStatus, BadBody), 422, MemoryErrorCodes.ValidationError, ExitCodes.Invalid);
        Assert.Equal(
            "limit must be an integer",
            Assert.IsType<JsonObject>(BadBody)["message"]!.GetValue<string>());

        (int ZeroStatus, JsonNode? ZeroBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory/history?session_id=s1&limit=0");
        await AssertErrorAsync((ZeroStatus, ZeroBody), 422, MemoryErrorCodes.ValidationError, ExitCodes.Invalid);
        Assert.Equal(
            "limit must be at least 1",
            Assert.IsType<JsonObject>(ZeroBody)["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task CompactMapsCallbackStatusesAndBusy()
    {
        var cases = new (string? Result, string When, int ExpectedStatus, string ExpectedJson)[]
        {
            ("started", "now", 202, "{\"ok\":true,\"status\":\"started\"}"),
            ("scheduled", "after_turn", 202, "{\"ok\":true,\"status\":\"scheduled\"}"),
            ("skipped", "now", 200, "{\"ok\":true,\"status\":\"skipped\",\"reason\":\"nothing_to_compact\"}"),
            ("busy", "now", 409, "{\"ok\":false,\"code\":\"busy\",\"message\":\"Compaction is already running\"}"),
            (null, "now", 202, "{\"ok\":true,\"status\":\"started\"}"),
            (null, "after_turn", 202, "{\"ok\":true,\"status\":\"scheduled\"}"),
        };

        foreach ((string? result, string when, int expectedStatus, string expectedJson) in cases)
        {
            var seen = new List<string>();
            await using RpcTestHost host = RpcTestHost.Start(
                memory: new StubMemoryService(),
                onCompact: value =>
                {
                    seen.Add(value);
                    return Task.FromResult(result!);
                });
            (int Status, JsonNode? Body) = await host.SendAsync(
                HttpMethod.Post,
                "/api/session/compact",
                new JsonObject { ["when"] = when });
            Assert.Equal(expectedStatus, Status);
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expectedJson), Body), Body?.ToJsonString());
            Assert.Equal(new[] { when }, seen);
        }

        var busySeen = new List<string>();
        await using (RpcTestHost busyHost = RpcTestHost.Start(
                         memory: new StubMemoryService(),
                         onCompact: value =>
                         {
                             busySeen.Add(value);
                             return Task.FromException<string>(new MemoryOpError("busy", "busy now"));
                         }))
        {
            (int Status, JsonNode? Body) = await busyHost.SendAsync(
                HttpMethod.Post,
                "/api/session/compact",
                new JsonObject { ["when"] = "now" });
            Assert.Equal(409, Status);
            JsonObject obj = Assert.IsType<JsonObject>(Body);
            Assert.Equal("busy", obj["code"]!.GetValue<string>());
            Assert.Equal("busy now", obj["message"]!.GetValue<string>());
            Assert.Equal(new[] { "now" }, busySeen);
        }

        await using (RpcTestHost aliasHost = RpcTestHost.Start(
                         memory: new StubMemoryService(),
                         onCompact: _ => Task.FromResult("scheduled")))
        {
            (int AliasStatus, JsonNode? AliasBody) = await aliasHost.SendAsync(
                HttpMethod.Post,
                "/rpc/memory/compact",
                new JsonObject { ["when"] = "after_turn" });
            Assert.Equal(202, AliasStatus);
            Assert.Equal("scheduled", Assert.IsType<JsonObject>(AliasBody)["status"]!.GetValue<string>());
        }

        await using (RpcTestHost noCallbackHost = RpcTestHost.Start(memory: new StubMemoryService()))
        {
            (int SkippedStatus, JsonNode? SkippedBody) = await noCallbackHost.SendAsync(
                HttpMethod.Post,
                "/api/session/compact",
                new JsonObject { ["when"] = "after_turn" });
            Assert.Equal(200, SkippedStatus);
            Assert.True(JsonNode.DeepEquals(
                JsonNode.Parse("{\"ok\":true,\"status\":\"skipped\",\"reason\":\"disabled\"}"),
                SkippedBody));

            (int InvalidStatus, JsonNode? InvalidBody) = await noCallbackHost.SendAsync(
                HttpMethod.Post,
                "/api/session/compact",
                new JsonObject { ["when"] = "later" });
            await AssertErrorAsync((InvalidStatus, InvalidBody), 422, MemoryErrorCodes.ValidationError, ExitCodes.Invalid);
            Assert.Equal(
                "when must be 'now' or 'after_turn'",
                Assert.IsType<JsonObject>(InvalidBody)["message"]!.GetValue<string>());

            (int EmptyStatus, JsonNode? EmptyBody) = await noCallbackHost.SendAsync(
                HttpMethod.Post,
                "/api/session/compact");
            Assert.Equal(200, EmptyStatus);
            Assert.Equal("disabled", Assert.IsType<JsonObject>(EmptyBody)["reason"]!.GetValue<string>());
        }

        var defaultSeen = new List<string>();
        await using (RpcTestHost defaultHost = RpcTestHost.Start(
                         memory: new StubMemoryService(),
                         onCompact: value =>
                         {
                             defaultSeen.Add(value);
                             return Task.FromResult<string>(null!);
                         }))
        {
            (int Status, JsonNode? Body) = await defaultHost.SendAsync(
                HttpMethod.Post,
                "/api/session/compact");
            Assert.Equal(202, Status);
            Assert.Equal("started", Assert.IsType<JsonObject>(Body)["status"]!.GetValue<string>());
            Assert.Equal(new[] { "now" }, defaultSeen);
        }
    }

    [Fact]
    public async Task CompactSkipsWhenMemoryDisabled()
    {
        bool called = false;
        await using RpcTestHost host = RpcTestHost.Start(
            memory: new StubMemoryService(),
            onCompact: _ =>
            {
                called = true;
                return Task.FromResult("started");
            });
        host.Cfg.Memory.Enabled = false;
        (int Status, JsonNode? Body) = await host.SendAsync(
            HttpMethod.Post,
            "/api/session/compact",
            new JsonObject { ["when"] = "now" });
        Assert.Equal(200, Status);
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("{\"ok\":true,\"status\":\"skipped\",\"reason\":\"disabled\"}"),
            Body));
        Assert.False(called);
    }

    [Fact]
    public async Task DisabledMemoryGatesRoutesLive()
    {
        await using RpcTestHost host = RpcTestHost.Start();
        host.RealService.BindSession("s1", "poe2");
        Assert.Equal(200, (await host.SendAsync(HttpMethod.Get, "/api/memory?session_id=s1")).Status);

        host.Cfg.Memory.Enabled = false;
        var requests = new (HttpMethod Method, string Path, JsonNode? Body)[]
        {
            (HttpMethod.Get, "/api/memory?session_id=s1", null),
            (HttpMethod.Get, "/api/memory/history?session_id=s1", null),
            (HttpMethod.Post, "/api/memory/ops", new JsonObject
            {
                ["session_id"] = "s1",
                ["ops"] = new JsonArray(),
            }),
            (HttpMethod.Post, "/api/memory/undo", new JsonObject { ["session_id"] = "s1" }),
            (HttpMethod.Get, "/api/session/handoff?profile=poe2", null),
            (HttpMethod.Delete, "/api/session/handoff?profile=poe2", null),
        };
        foreach ((HttpMethod method, string path, JsonNode? body) in requests)
        {
            (int Status, JsonNode? ResponseBody) = await host.SendAsync(method, path, body);
            await AssertErrorAsync((Status, ResponseBody), 412, MemoryErrorCodes.NotApplicable, ExitCodes.NotApplicable);
            JsonObject obj = Assert.IsType<JsonObject>(ResponseBody);
            Assert.True(obj["hint"]!.GetValue<string>().Length > 0);
        }

        host.Cfg.Memory.Enabled = true;
        Assert.Equal(200, (await host.SendAsync(HttpMethod.Get, "/api/memory?session_id=s1")).Status);
    }

    [Fact]
    public async Task InvalidJsonAndMissingBodyProduceExactErrors()
    {
        await using RpcTestHost host = RpcTestHost.Start(memory: new StubMemoryService());

        (int BadJsonStatus, JsonNode? BadJsonBody) = await host.SendRawBodyAsync(
            HttpMethod.Post,
            "/api/memory/ops",
            "{not json");
        await AssertErrorAsync((BadJsonStatus, BadJsonBody), 400, MemoryErrorCodes.InvalidJson, ExitCodes.Invalid);

        (int EmptyStatus, JsonNode? EmptyBody) = await host.SendAsync(HttpMethod.Post, "/api/memory/ops");
        await AssertErrorAsync((EmptyStatus, EmptyBody), 400, MemoryErrorCodes.InvalidJson, ExitCodes.Invalid);
        Assert.Equal(
            "Request body is required",
            Assert.IsType<JsonObject>(EmptyBody)["message"]!.GetValue<string>());

        (int ArrayStatus, JsonNode? ArrayBody) = await host.SendRawBodyAsync(
            HttpMethod.Post,
            "/api/memory/ops",
            "[1, 2, 3]");
        await AssertErrorAsync((ArrayStatus, ArrayBody), 422, MemoryErrorCodes.ValidationError, ExitCodes.Invalid);
        Assert.Equal(
            "Request body must be a JSON object",
            Assert.IsType<JsonObject>(ArrayBody)["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task ValidateRouteUsesSchemaAndAttachesHint()
    {
        var memory = new StubMemoryService();
        memory.Sessions["s1"] = "poe2";
        await using RpcTestHost host = RpcTestHost.Start(memory: memory);

        (int ValidStatus, JsonNode? ValidBody) = await host.SendAsync(
            HttpMethod.Post,
            "/rpc/memory/validate",
            new JsonObject
            {
                ["ops"] = new JsonArray(
                    new JsonObject
                    {
                        ["op"] = "notes.add",
                        ["text"] = "Prefers Chiming Staff",
                    }),
            });
        Assert.Equal(200, ValidStatus);
        JsonObject valid = Assert.IsType<JsonObject>(ValidBody);
        Assert.True(valid["ok"]!.GetValue<bool>());
        Assert.True(valid["valid"]!.GetValue<bool>());
        Assert.Equal("poe2", valid["profile"]!.GetValue<string>());
        Assert.Equal(1, valid["ops"]!.GetValue<int>());

        (int InvalidStatus, JsonNode? InvalidBody) = await host.SendAsync(
            HttpMethod.Post,
            "/rpc/memory/validate",
            new JsonObject
            {
                ["ops"] = new JsonArray(new JsonObject { ["op"] = "bogus.op" }),
            });
        await AssertErrorAsync((InvalidStatus, InvalidBody), 422, MemoryErrorCodes.ValidationError, ExitCodes.Invalid);
        Assert.Equal(
            "Fix the ops JSON once and retry.",
            Assert.IsType<JsonObject>(InvalidBody)["hint"]!.GetValue<string>());

        (int GhostStatus, JsonNode? GhostBody) = await host.SendAsync(
            HttpMethod.Post,
            "/rpc/memory/validate",
            new JsonObject
            {
                ["profile"] = "ghost",
                ["ops"] = new JsonArray(),
            });
        await AssertErrorAsync((GhostStatus, GhostBody), 412, MemoryErrorCodes.NotApplicable, ExitCodes.NotApplicable);

        (int MismatchStatus, JsonNode? MismatchBody) = await host.SendAsync(
            HttpMethod.Post,
            "/rpc/memory/validate",
            new JsonObject
            {
                ["session_id"] = "s1",
                ["profile"] = "general",
                ["ops"] = new JsonArray(),
            });
        await AssertErrorAsync((MismatchStatus, MismatchBody), 412, MemoryErrorCodes.ProfileMismatch, ExitCodes.NotApplicable);
    }

    [Fact]
    public async Task HandoffRoutesReturnPayloadAndClear()
    {
        var memory = new StubMemoryService
        {
            HandoffValue = new HandoffInfo
            {
                Profile = "poe2",
                CreatedAt = "2026-12-16T00:00:00Z",
                TurnsSummarized = 4,
                Reason = CompactionReason.Manual,
                CurrentGoal = ["Finish Act 3"],
                RecentDecisions = ["Dropped Volcano"],
                OpenQuestions = ["Buy Chiming Staff now?"],
                ActiveWarnings = ["Chaos resistance is negative"],
                Stale = false,
            },
        };
        await using RpcTestHost host = RpcTestHost.Start(memory: memory);

        (int GetStatus, JsonNode? GetBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/session/handoff?profile=poe2");
        Assert.Equal(200, GetStatus);
        JsonObject handoff = Assert.IsType<JsonObject>(GetBody);
        Assert.Equal("poe2", handoff["profile"]!.GetValue<string>());
        Assert.Equal(4, handoff["turns_summarized"]!.GetValue<int>());
        Assert.Equal("Finish Act 3", Assert.IsType<JsonArray>(handoff["current_goal"])[0]!.GetValue<string>());
        Assert.Equal("manual", handoff["reason"]!.GetValue<string>());
        Assert.False(handoff["stale"]!.GetValue<bool>());
        Assert.False(handoff.ContainsKey("character"));

        (int DeleteStatus, JsonNode? DeleteBody) = await host.SendAsync(
            HttpMethod.Delete,
            "/api/session/handoff?profile=poe2");
        Assert.Equal(200, DeleteStatus);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("{\"ok\":true,\"rev\":11}"), DeleteBody));
        Assert.Equal(("poe2", MemoryOrigin.Agent), memory.ClearHandoffCalls[0]);

        (int EmptyStatus, JsonNode? EmptyBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/session/handoff?profile=poe2");
        Assert.Equal(200, EmptyStatus);
        Assert.Null(EmptyBody);

        (int AliasStatus, JsonNode? _) = await host.SendAsync(
            HttpMethod.Get,
            "/rpc/memory/handoff?profile=poe2");
        Assert.Equal(200, AliasStatus);

        (int DeleteAgainStatus, JsonNode? DeleteAgainBody) = await host.SendAsync(
            HttpMethod.Delete,
            "/api/session/handoff?profile=poe2");
        Assert.Equal(200, DeleteAgainStatus);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("{\"ok\":true,\"rev\":0}"), DeleteAgainBody));

        (int GhostStatus, JsonNode? GhostBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/session/handoff?profile=ghost");
        await AssertErrorAsync((GhostStatus, GhostBody), 412, MemoryErrorCodes.NotApplicable, ExitCodes.NotApplicable);
    }

    [Fact]
    public async Task UnknownRoutesAndMethodsAreRejected()
    {
        await using RpcTestHost host = RpcTestHost.Start(memory: new StubMemoryService());
        (int MissingStatus, _) = await host.SendAsync(HttpMethod.Get, "/api/unknown");
        Assert.Equal(404, MissingStatus);

        (int MethodStatus, _) = await host.SendAsync(HttpMethod.Delete, "/api/memory");
        Assert.Equal(405, MethodStatus);

        (int NoTokenStatus, _) = await host.SendAsync(HttpMethod.Get, "/api/unknown", token: "");
        Assert.Equal(401, NoTokenStatus);
    }

    [Fact]
    public async Task PlayerProfileOpsCommitAndAppearInMemoryJson()
    {
        await using RpcTestHost host = RpcTestHost.Start();
        host.RealService.BindSession("s1", "poe2");

        (int SetStatus, JsonNode? SetBody) = await host.SendAsync(
            HttpMethod.Post,
            "/api/memory/ops",
            new JsonObject
            {
                ["session_id"] = "s1",
                ["ops"] = new JsonArray(
                    new JsonObject
                    {
                        ["op"] = "player_profile.set",
                        ["bullets"] = new JsonArray("New to PoE2", "No spoilers"),
                    }),
            });
        Assert.Equal(200, SetStatus);
        JsonObject setResult = Assert.IsType<JsonObject>(SetBody);
        Assert.True(setResult["ok"]!.GetValue<bool>());
        JsonObject setChange = Assert.IsType<JsonObject>(
            Assert.Single(Assert.IsType<JsonArray>(setResult["changes"])));
        Assert.Equal("player_profile", setChange["kind"]!.GetValue<string>());
        Assert.Equal("Saved player profile", setChange["label"]!.GetValue<string>());

        (int GetStatus, JsonNode? GetBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory?session_id=s1");
        Assert.Equal(200, GetStatus);
        JsonObject memory = Assert.IsType<JsonObject>(Assert.IsType<JsonObject>(GetBody)["memory"]);
        Assert.Equal(
            ["New to PoE2", "No spoilers"],
            Assert.IsType<JsonArray>(memory["player_profile"])
                .Select(node => node!.GetValue<string>())
                .ToArray());
        Assert.Contains(
            "player_profile",
            Assert.IsType<JsonArray>(memory["sections"]).Select(node => node!.GetValue<string>()));
        Assert.Contains(
            "- New to PoE2",
            File.ReadAllText(host.Cfg.Profiles["poe2"].PromptFile),
            StringComparison.Ordinal);

        (int ClearStatus, JsonNode? ClearBody) = await host.SendAsync(
            HttpMethod.Post,
            "/api/memory/ops",
            new JsonObject
            {
                ["session_id"] = "s1",
                ["ops"] = new JsonArray(new JsonObject { ["op"] = "player_profile.clear" }),
            });
        Assert.Equal(200, ClearStatus);
        JsonObject clearResult = Assert.IsType<JsonObject>(ClearBody);
        JsonObject clearChange = Assert.IsType<JsonObject>(
            Assert.Single(Assert.IsType<JsonArray>(clearResult["changes"])));
        Assert.Equal("player_profile", clearChange["kind"]!.GetValue<string>());
        Assert.Equal("Cleared player profile", clearChange["label"]!.GetValue<string>());

        (int AfterClearStatus, JsonNode? AfterClearBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory?session_id=s1");
        Assert.Equal(200, AfterClearStatus);
        JsonArray cleared = Assert.IsType<JsonArray>(
            Assert.IsType<JsonObject>(
                Assert.IsType<JsonObject>(AfterClearBody)["memory"])["player_profile"]);
        Assert.Empty(cleared);
        Assert.DoesNotContain(
            "## Player Profile",
            File.ReadAllText(host.Cfg.Profiles["poe2"].PromptFile),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Memory_read_routes_return_files_content_and_literal_search()
    {
        await using RpcTestHost host = RpcTestHost.Start();
        host.RealService.BindSession("s1", "poe2");
        host.RealService.AddMemoryFact("poe2", "Prefers light hints", "2026-12-19");
        host.RealService.WriteMemoryTopic("poe2", "boss-notes", "# Boss notes\nDodge the slam.\n");
        host.RealService.AppendJournalEntry("poe2", "Beat Count Geonor", "2026-12-18");

        (int FilesStatus, JsonNode? FilesBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory/files?session_id=s1");
        Assert.Equal(200, FilesStatus);
        JsonObject filesObj = Assert.IsType<JsonObject>(FilesBody);
        Assert.True(filesObj["ok"]!.GetValue<bool>());
        Assert.Equal("poe2", filesObj["profile"]!.GetValue<string>());
        JsonArray files = Assert.IsType<JsonArray>(filesObj["files"]);
        Assert.Equal(3, files.Count);
        JsonObject index = Assert.IsType<JsonObject>(files[0]);
        Assert.Equal("MEMORY.md", index["relative_path"]!.GetValue<string>());
        Assert.Equal("index", index["kind"]!.GetValue<string>());
        Assert.Equal("MEMORY.md", index["display_name"]!.GetValue<string>());
        Assert.True(index["size_bytes"]!.GetValue<long>() > 0);
        Assert.Equal(1, index["line_count"]!.GetValue<int>());
        Assert.False(string.IsNullOrEmpty(index["updated_at"]!.GetValue<string>()));
        Assert.Equal("boss-notes.md", files[1]!["relative_path"]!.GetValue<string>());
        Assert.Equal("topic", files[1]!["kind"]!.GetValue<string>());
        Assert.Equal("boss-notes", files[1]!["display_name"]!.GetValue<string>());
        Assert.Equal("journal/2026-12.md", files[2]!["relative_path"]!.GetValue<string>());
        Assert.Equal("journal", files[2]!["kind"]!.GetValue<string>());
        Assert.Equal("2026-12", files[2]!["display_name"]!.GetValue<string>());

        (int FileStatus, JsonNode? FileBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory/file?session_id=s1&target=" + Uri.EscapeDataString("boss-notes"));
        Assert.Equal(200, FileStatus);
        JsonObject fileObj = Assert.IsType<JsonObject>(FileBody);
        Assert.True(fileObj["ok"]!.GetValue<bool>());
        Assert.Equal("poe2", fileObj["profile"]!.GetValue<string>());
        Assert.Equal("boss-notes", fileObj["target"]!.GetValue<string>());
        Assert.Equal("# Boss notes\nDodge the slam.\n", fileObj["content"]!.GetValue<string>());

        (int JournalStatus, JsonNode? JournalBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory/file?session_id=s1&target=" + Uri.EscapeDataString("journal/2026-12"));
        Assert.Equal(200, JournalStatus);
        Assert.Equal(
            "- 2026-12-18 Beat Count Geonor\n",
            Assert.IsType<JsonObject>(JournalBody)["content"]!.GetValue<string>());

        (int SearchStatus, JsonNode? SearchBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory/search?session_id=s1&q=SLAM");
        Assert.Equal(200, SearchStatus);
        JsonObject searchObj = Assert.IsType<JsonObject>(SearchBody);
        Assert.True(searchObj["ok"]!.GetValue<bool>());
        Assert.Equal("poe2", searchObj["profile"]!.GetValue<string>());
        Assert.Equal("SLAM", searchObj["query"]!.GetValue<string>());
        JsonArray hits = Assert.IsType<JsonArray>(searchObj["hits"]);
        JsonObject hit = Assert.IsType<JsonObject>(Assert.Single(hits));
        Assert.Equal("boss-notes.md", hit["relative_path"]!.GetValue<string>());
        Assert.Equal(2, hit["line_number"]!.GetValue<int>());
        Assert.Equal("Dodge the slam.", hit["snippet"]!.GetValue<string>());

        (int RegexStatus, JsonNode? RegexBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory/search?session_id=s1&q=" + Uri.EscapeDataString(".*"));
        Assert.Equal(200, RegexStatus);
        Assert.Empty(Assert.IsType<JsonArray>(Assert.IsType<JsonObject>(RegexBody)["hits"]));

        (int ClampStatus, JsonNode? ClampBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory/search?session_id=s1&q=hints&limit=999");
        Assert.Equal(200, ClampStatus);
        Assert.Single(Assert.IsType<JsonArray>(Assert.IsType<JsonObject>(ClampBody)["hits"]));

        (int MismatchStatus, JsonNode? MismatchBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory/files?session_id=s1&profile=general");
        await AssertErrorAsync(
            (MismatchStatus, MismatchBody),
            412,
            MemoryErrorCodes.ProfileMismatch,
            ExitCodes.NotApplicable);

        (int MissingSessionStatus, JsonNode? MissingSessionBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory/files?profile=poe2");
        await AssertErrorAsync(
            (MissingSessionStatus, MissingSessionBody),
            412,
            MemoryErrorCodes.UnknownSession,
            ExitCodes.NotApplicable);
    }

    [Fact]
    public async Task Memory_read_routes_reject_traversal_missing_targets_and_bad_parameters()
    {
        await using RpcTestHost host = RpcTestHost.Start();
        host.RealService.BindSession("s1", "poe2");
        host.RealService.AddMemoryFact("poe2", "Prefers light hints", "2026-12-19");

        foreach (string target in new[] { "../escape", "a/b", "journal/../2026-12", "BOSS" })
        {
            (int Status, JsonNode? Body) = await host.SendAsync(
                HttpMethod.Get,
                "/api/memory/file?session_id=s1&target=" + Uri.EscapeDataString(target));
            await AssertErrorAsync((Status, Body), 422, MemoryErrorCodes.ValidationError, ExitCodes.Invalid);
            Assert.DoesNotContain("Unhandled", Assert.IsType<JsonObject>(Body)["message"]!.GetValue<string>(), StringComparison.Ordinal);
        }

        (int MissingStatus, JsonNode? MissingBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory/file?session_id=s1");
        await AssertErrorAsync((MissingStatus, MissingBody), 422, MemoryErrorCodes.ValidationError, ExitCodes.Invalid);
        Assert.Equal("target is required", Assert.IsType<JsonObject>(MissingBody)["message"]!.GetValue<string>());

        (int MissingFileStatus, JsonNode? MissingFileBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/memory/file?session_id=s1&target=no-such-topic");
        await AssertErrorAsync((MissingFileStatus, MissingFileBody), 422, MemoryErrorCodes.ValidationError, ExitCodes.Invalid);

        foreach ((string Query, string Message) in new[]
                 {
                     ("/api/memory/search?session_id=s1", "q is required"),
                     ("/api/memory/search?session_id=s1&q=", "q is required"),
                     ("/api/memory/search?session_id=s1&q=x&limit=abc", "limit must be an integer"),
                     ("/api/memory/search?session_id=s1&q=x&limit=0", "limit must be at least 1"),
                 })
        {
            (int Status, JsonNode? Body) = await host.SendAsync(HttpMethod.Get, Query);
            await AssertErrorAsync((Status, Body), 422, MemoryErrorCodes.ValidationError, ExitCodes.Invalid);
            Assert.Equal(Message, Assert.IsType<JsonObject>(Body)["message"]!.GetValue<string>());
        }

        (int MethodStatus, _) = await host.SendAsync(
            HttpMethod.Post,
            "/api/memory/files",
            new JsonObject());
        Assert.Equal(405, MethodStatus);
    }

    [Fact]
    public async Task Soul_routes_cover_get_update_noop_undo_and_validation()
    {
        await using SoulRpcHost host = SoulRpcHost.Start();
        host.Bus.TurnId = "turn-3";

        (int getStatus, JsonNode? getBody) = await host.SendAsync(HttpMethod.Get, "/api/soul");
        Assert.Equal(200, getStatus);
        JsonObject get = Assert.IsType<JsonObject>(getBody);
        Assert.True(get["ok"]!.GetValue<bool>());
        Assert.Equal(0, get["soul_rev"]!.GetValue<int>());
        Assert.Equal("Calm & direct \u00B7 Light hints \u00B7 Global", get["summary"]!.GetValue<string>());
        JsonObject initialSoul = Assert.IsType<JsonObject>(get["soul"]);
        Assert.Equal("calm_direct", initialSoul["tone"]!.GetValue<string>());
        Assert.Equal("short_voice", initialSoul["reply_length"]!.GetValue<string>());
        Assert.Equal("light_hints", initialSoul["spoiler_guard"]!.GetValue<string>());
        Assert.Empty(Assert.IsType<JsonArray>(initialSoul["focus_areas"]));
        Assert.Equal("", initialSoul["custom_instructions"]!.GetValue<string>());

        var updateBody = new JsonObject
        {
            ["tone"] = "dry_tactical",
            ["reply_length"] = "balanced",
            ["spoiler_guard"] = "no_spoilers",
            ["add_focus_areas"] = new JsonArray("Boss Mechanics"),
            ["add_custom_instruction"] = "Keep callouts short",
            ["reason"] = "Player asked",
        };
        (int updateStatus, JsonNode? updatePayload) =
            await host.SendAsync(HttpMethod.Post, "/api/soul", updateBody);
        Assert.Equal(200, updateStatus);
        JsonObject update = Assert.IsType<JsonObject>(updatePayload);
        Assert.True(update["ok"]!.GetValue<bool>());
        Assert.Equal(1, update["soul_rev"]!.GetValue<int>());
        Assert.False(update["no_op"]!.GetValue<bool>());
        Assert.Equal("Player asked", update["summary"]!.GetValue<string>());
        JsonObject updatedSoul = Assert.IsType<JsonObject>(update["soul"]);
        Assert.Equal("dry_tactical", updatedSoul["tone"]!.GetValue<string>());
        Assert.Equal(["Boss Mechanics"], ((JsonArray)updatedSoul["focus_areas"]!).Select(n => n!.GetValue<string>()).ToArray());
        Assert.Equal("- Keep callouts short", updatedSoul["custom_instructions"]!.GetValue<string>());
        Assert.Contains(
            ("turn-3", MemoryRpcApp.SoulToolStepLabel, false),
            host.Bus.Steps);
        Assert.Contains(
            ("turn-3", MemoryRpcApp.SoulToolStepLabel, true),
            host.Bus.Steps);

        (int afterGetStatus, JsonNode? afterGetBody) =
            await host.SendAsync(HttpMethod.Get, "/api/soul");
        Assert.Equal(200, afterGetStatus);
        JsonObject afterGet = Assert.IsType<JsonObject>(afterGetBody);
        Assert.Equal(1, afterGet["soul_rev"]!.GetValue<int>());
        Assert.Equal(
            "dry_tactical",
            afterGet["soul"]!["tone"]!.GetValue<string>());

        (int noOpStatus, JsonNode? noOpBody) =
            await host.SendAsync(HttpMethod.Post, "/api/soul", updateBody);
        Assert.Equal(200, noOpStatus);
        JsonObject noOp = Assert.IsType<JsonObject>(noOpBody);
        Assert.True(noOp["no_op"]!.GetValue<bool>());
        Assert.Equal(0, noOp["soul_rev"]!.GetValue<int>());
        Assert.Equal("No changes", noOp["summary"]!.GetValue<string>());

        (int undoStatus, JsonNode? undoBody) =
            await host.SendAsync(HttpMethod.Post, "/api/soul/undo", new JsonObject());
        Assert.Equal(200, undoStatus);
        JsonObject undo = Assert.IsType<JsonObject>(undoBody);
        Assert.Equal(2, undo["soul_rev"]!.GetValue<int>());
        Assert.Equal("Undid: Player asked", undo["summary"]!.GetValue<string>());
        JsonObject restored = Assert.IsType<JsonObject>(undo["soul"]);
        Assert.Equal("calm_direct", restored["tone"]!.GetValue<string>());
        Assert.Empty(Assert.IsType<JsonArray>(restored["focus_areas"]));
        Assert.Equal("", restored["custom_instructions"]!.GetValue<string>());

        (int repeatUndoStatus, JsonNode? repeatUndoBody) = await host.SendAsync(
            HttpMethod.Post,
            "/api/soul/undo",
            new JsonObject { ["soul_rev"] = 1 });
        await AssertErrorAsync(
            (repeatUndoStatus, repeatUndoBody),
            409,
            MemoryErrorCodes.HistoryConflict,
            ExitCodes.NotApplicable);
        Assert.Equal(
            "That Soul change was already undone.",
            Assert.IsType<JsonObject>(repeatUndoBody)["message"]!.GetValue<string>());

        foreach (JsonNode? badRev in new JsonNode?[] { "bad", 0, -1 })
        {
            (int badUndoStatus, JsonNode? badUndoBody) = await host.SendAsync(
                HttpMethod.Post,
                "/api/soul/undo",
                new JsonObject { ["soul_rev"] = badRev });
            await AssertErrorAsync(
                (badUndoStatus, badUndoBody),
                422,
                MemoryErrorCodes.ValidationError,
                ExitCodes.Invalid);
        }

        (int emptyStatus, JsonNode? emptyBody) =
            await host.SendAsync(HttpMethod.Post, "/api/soul", new JsonObject());
        await AssertErrorAsync((emptyStatus, emptyBody), 422, MemoryErrorCodes.ValidationError, ExitCodes.Invalid);
        Assert.Equal(
            "Provide at least one Soul field to update.",
            Assert.IsType<JsonObject>(emptyBody)["message"]!.GetValue<string>());

        (int badTypeStatus, JsonNode? badTypeBody) = await host.SendAsync(
            HttpMethod.Post,
            "/api/soul",
            new JsonObject { ["tone"] = 5 });
        await AssertErrorAsync(
            (badTypeStatus, badTypeBody),
            422,
            MemoryErrorCodes.ValidationError,
            ExitCodes.Invalid);
        Assert.Equal(
            "tone must be a string",
            Assert.IsType<JsonObject>(badTypeBody)["message"]!.GetValue<string>());

        (int invalidStatus, JsonNode? invalidBody) = await host.SendAsync(
            HttpMethod.Post,
            "/api/soul",
            new JsonObject { ["spoiler_guard"] = "secretive" });
        await AssertErrorAsync(
            (invalidStatus, invalidBody),
            422,
            MemoryErrorCodes.ValidationError,
            ExitCodes.Invalid);
        Assert.Contains(
            "no_spoilers, light_hints, full_info",
            Assert.IsType<JsonObject>(invalidBody)["message"]!.GetValue<string>(),
            StringComparison.Ordinal);

        foreach ((HttpMethod method, string path) in new[]
                 {
                     (HttpMethod.Get, "/api/soul/undo"),
                     (HttpMethod.Delete, "/api/soul"),
                     (HttpMethod.Put, "/api/soul"),
                 })
        {
            (int methodStatus, _) = await host.SendAsync(method, path);
            Assert.Equal(405, methodStatus);
        }

        foreach ((HttpMethod method, string path, JsonNode? body) in new (HttpMethod, string, JsonNode?)[]
                 {
                     (HttpMethod.Get, "/api/soul", null),
                     (HttpMethod.Post, "/api/soul", updateBody),
                     (HttpMethod.Post, "/api/soul/undo", new JsonObject()),
                 })
        {
            (int unauthorizedStatus, JsonNode? unauthorizedBody) = await host.SendAsync(
                method,
                path,
                body,
                includeToken: false);
            await AssertErrorAsync(
                (unauthorizedStatus, unauthorizedBody),
                401,
                MemoryErrorCodes.Unauthorized,
                ExitCodes.Unreachable);
        }
    }

    [Fact]
    public async Task Soul_routes_work_when_memory_disabled_and_validate_optional_session_when_enabled()
    {
        await using SoulRpcHost disabledHost = SoulRpcHost.Start(memoryEnabled: false);
        (int disabledStatus, JsonNode? disabledBody) = await disabledHost.SendAsync(
            HttpMethod.Post,
            "/api/soul",
            new JsonObject { ["tone"] = "hype_friendly" },
            sessionId: "ghost");
        Assert.Equal(200, disabledStatus);
        Assert.Equal(
            "hype_friendly",
            Assert.IsType<JsonObject>(disabledBody)["soul"]!["tone"]!.GetValue<string>());

        await using SoulRpcHost enabledHost = SoulRpcHost.Start(memoryEnabled: true);
        (int ghostStatus, JsonNode? ghostBody) = await enabledHost.SendAsync(
            HttpMethod.Post,
            "/api/soul",
            new JsonObject { ["tone"] = "hype_friendly" },
            sessionId: "ghost");
        await AssertErrorAsync(
            (ghostStatus, ghostBody),
            412,
            MemoryErrorCodes.UnknownSession,
            ExitCodes.NotApplicable);

        enabledHost.RealMemory!.BindSession("s1", "poe2");
        (int validStatus, JsonNode? validBody) = await enabledHost.SendAsync(
            HttpMethod.Post,
            "/api/soul",
            new JsonObject { ["tone"] = "hype_friendly" },
            sessionId: "s1");
        Assert.Equal(200, validStatus);
        Assert.Equal(
            "hype_friendly",
            Assert.IsType<JsonObject>(validBody)["soul"]!["tone"]!.GetValue<string>());
    }

    [Fact]
    public async Task Soul_routes_report_not_applicable_without_soul_store()
    {
        await using SoulRpcHost host = SoulRpcHost.Start(withSoul: false);
        foreach ((HttpMethod method, string path, JsonNode? body) in new (HttpMethod, string, JsonNode?)[]
                 {
                     (HttpMethod.Get, "/api/soul", null),
                     (HttpMethod.Post, "/api/soul", new JsonObject { ["tone"] = "dry_tactical" }),
                     (HttpMethod.Post, "/api/soul/undo", new JsonObject()),
                 })
        {
            (int status, JsonNode? responseBody) = await host.SendAsync(method, path, body);
            await AssertErrorAsync(
                (status, responseBody),
                412,
                MemoryErrorCodes.NotApplicable,
                ExitCodes.NotApplicable);
            Assert.Equal(
                "Soul store is not available",
                Assert.IsType<JsonObject>(responseBody)["message"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task Soul_routes_honor_explicit_profile_and_reject_session_profile_mismatch()
    {
        await using SoulRpcHost host = SoulRpcHost.Start();

        (int generalStatus, JsonNode? generalBody) = await host.SendAsync(
            HttpMethod.Post,
            "/api/soul?profile=general",
            new JsonObject
            {
                ["spoiler_guard"] = "no_spoilers",
                ["add_custom_instruction"] = "General only rule",
            });
        Assert.Equal(200, generalStatus);
        JsonObject generalUpdated = Assert.IsType<JsonObject>(generalBody);
        Assert.Equal("no_spoilers", generalUpdated["soul"]!["spoiler_guard"]!.GetValue<string>());
        Assert.Equal("- General only rule", generalUpdated["soul"]!["custom_instructions"]!.GetValue<string>());

        (int generalGetStatus, JsonNode? generalGetBody) =
            await host.SendAsync(HttpMethod.Get, "/api/soul?profile=general");
        Assert.Equal(200, generalGetStatus);
        JsonObject generalSoul = Assert.IsType<JsonObject>(
            Assert.IsType<JsonObject>(generalGetBody)["soul"]);
        Assert.Equal("no_spoilers", generalSoul["spoiler_guard"]!.GetValue<string>());
        Assert.Equal("- General only rule", generalSoul["custom_instructions"]!.GetValue<string>());

        (int poe2BeforeStatus, JsonNode? poe2BeforeBody) =
            await host.SendAsync(HttpMethod.Get, "/api/soul?profile=poe2");
        Assert.Equal(200, poe2BeforeStatus);
        JsonObject poe2Before = Assert.IsType<JsonObject>(
            Assert.IsType<JsonObject>(poe2BeforeBody)["soul"]);
        Assert.Equal("light_hints", poe2Before["spoiler_guard"]!.GetValue<string>());
        Assert.Equal("", poe2Before["custom_instructions"]!.GetValue<string>());

        (int poe2Status, JsonNode? poe2Body) = await host.SendAsync(
            HttpMethod.Post,
            "/api/soul",
            new JsonObject
            {
                ["profile"] = "poe2",
                ["spoiler_guard"] = "full_info",
                ["add_focus_areas"] = new JsonArray("Boss Mechanics"),
                ["add_custom_instruction"] = "PoE2 only rule",
            });
        Assert.Equal(200, poe2Status);
        JsonObject poe2Updated = Assert.IsType<JsonObject>(poe2Body);
        Assert.Equal("full_info", poe2Updated["soul"]!["spoiler_guard"]!.GetValue<string>());
        Assert.Equal(
            ["Boss Mechanics"],
            ((JsonArray)poe2Updated["soul"]!["focus_areas"]!).Select(node => node!.GetValue<string>()).ToArray());
        Assert.Equal("- PoE2 only rule", poe2Updated["soul"]!["custom_instructions"]!.GetValue<string>());

        (int generalAfterStatus, JsonNode? generalAfterBody) =
            await host.SendAsync(HttpMethod.Get, "/api/soul?profile=general");
        Assert.Equal(200, generalAfterStatus);
        JsonObject generalAfter = Assert.IsType<JsonObject>(
            Assert.IsType<JsonObject>(generalAfterBody)["soul"]);
        Assert.Equal("no_spoilers", generalAfter["spoiler_guard"]!.GetValue<string>());
        Assert.Empty(Assert.IsType<JsonArray>(generalAfter["focus_areas"]));
        Assert.Equal("- General only rule", generalAfter["custom_instructions"]!.GetValue<string>());

        host.RealMemory!.BindSession("s1", "poe2");

        (int mismatchGetStatus, JsonNode? mismatchGetBody) = await host.SendAsync(
            HttpMethod.Get,
            "/api/soul?profile=general&session_id=s1");
        await AssertErrorAsync(
            (mismatchGetStatus, mismatchGetBody),
            412,
            MemoryErrorCodes.ProfileMismatch,
            ExitCodes.NotApplicable);

        (int mismatchPostStatus, JsonNode? mismatchPostBody) = await host.SendAsync(
            HttpMethod.Post,
            "/api/soul?profile=general",
            new JsonObject
            {
                ["session_id"] = "s1",
                ["tone"] = "dry_tactical",
            });
        await AssertErrorAsync(
            (mismatchPostStatus, mismatchPostBody),
            412,
            MemoryErrorCodes.ProfileMismatch,
            ExitCodes.NotApplicable);

        (int mismatchUndoStatus, JsonNode? mismatchUndoBody) = await host.SendAsync(
            HttpMethod.Post,
            "/api/soul/undo?profile=general",
            new JsonObject
            {
                ["session_id"] = "s1",
            });
        await AssertErrorAsync(
            (mismatchUndoStatus, mismatchUndoBody),
            412,
            MemoryErrorCodes.ProfileMismatch,
            ExitCodes.NotApplicable);

        (int boundStatus, JsonNode? boundBody) =
            await host.SendAsync(HttpMethod.Get, "/api/soul?session_id=s1");
        Assert.Equal(200, boundStatus);
        JsonObject boundSoul = Assert.IsType<JsonObject>(
            Assert.IsType<JsonObject>(boundBody)["soul"]);
        Assert.Equal("full_info", boundSoul["spoiler_guard"]!.GetValue<string>());
        Assert.Equal("- PoE2 only rule", boundSoul["custom_instructions"]!.GetValue<string>());
    }

    private sealed class SoulRpcHost : IAsyncDisposable
    {
        private readonly TempDirectory _temp;
        private readonly LoopbackHttpServer _server;
        private readonly HttpClient _client;
        private readonly IMemoryService? _memory;

        private SoulRpcHost(
            TempDirectory temp,
            IMemoryService? memory,
            LoopbackHttpServer server,
            HttpClient client,
            string token,
            RecordingRpcBus bus)
        {
            _temp = temp;
            _memory = memory;
            _server = server;
            _client = client;
            Token = token;
            Bus = bus;
        }

        public string Token { get; }

        public RecordingRpcBus Bus { get; }

        public MemoryService? RealMemory => _memory as MemoryService;

        public static SoulRpcHost Start(
            bool memoryEnabled = true,
            bool withSoul = true,
            bool withMemory = true)
        {
            var temp = new TempDirectory();
            AppConfig cfg = RpcTestSupport.CreateConfig(temp, memoryEnabled);
            IMemoryService? memory = withMemory
                ? new MemoryService(cfg, acquireLock: false, strictLock: false)
                : null;
            SoulStore? soul = withSoul
                ? new SoulStore(Path.Combine(temp.Root, "SOUL.md"))
                : null;
            var bus = new RecordingRpcBus();
            string token = MemoryRpcToken.Generate();
            var app = new MemoryRpcApp(
                memory,
                cfg,
                token,
                onCompact: null,
                bus: bus,
                logger: null,
                soulStore: soul);
            LoopbackHttpServer server = app.CreateServer();
            server.Start();
            var client = new HttpClient
            {
                BaseAddress = new Uri(server.BaseUrl),
                Timeout = TimeSpan.FromSeconds(15),
            };
            return new SoulRpcHost(temp, memory, server, client, token, bus);
        }

        public async Task<(int Status, JsonNode? Body)> SendAsync(
            HttpMethod method,
            string path,
            JsonNode? body = null,
            bool includeToken = true,
            string? sessionId = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null)
            {
                request.Content = new StringContent(
                    MemoryJson.Serialize(body),
                    Encoding.UTF8,
                    "application/json");
            }

            if (includeToken)
            {
                request.Headers.TryAddWithoutValidation("X-Backseat-Mem-Token", Token);
            }

            if (sessionId is not null)
            {
                request.Headers.TryAddWithoutValidation(MemoryRpcApp.SessionHeader, sessionId);
            }

            using HttpResponseMessage response = await _client.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            JsonNode? node = string.IsNullOrEmpty(text) ? null : JsonNode.Parse(text);
            return ((int)response.StatusCode, node);
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _server.StopAsync();
            _memory?.Dispose();
            _temp.Dispose();
        }
    }
}
