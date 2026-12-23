using System.Text.Json;
using Backseat.Core.Contracts;
using Backseat.Core.Llm;
using Backseat.Core.Tests.Infrastructure;
using Xunit;

namespace Backseat.Core.Tests.Llm;

[Collection("AgyBackend")]
public sealed class AgySessionIntegrationTests
{
    [Fact]
    public async Task Staged_shim_executes_fake_mem_cli_with_session_environment()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new TempDirectory();
        string workdir = temp.Combine("work");
        string memLog = temp.Combine("mem-cli.log");
        string fakeMemCli = temp.Combine("fake-mem-cli.cmd");
        File.WriteAllText(
            fakeMemCli,
            "@echo off\r\n"
            + $"powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{AgyTestSupport.FakeMemCliScript}\" -LogPath \"{memLog}\" -Mode \"%~1\" -OpFile \"%~2\"\r\n");

        string profiles = temp.CreateDirectory("profiles");
        string promptFile = Path.Combine(profiles, "poe2.md");
        File.WriteAllText(promptFile, "BUILD GUIDE");
        var profile = new GameProfile("poe2", "Path of Exile 2")
        {
            PromptFile = promptFile,
            CharacterFile = Path.Combine(profiles, "poe2_character.json"),
            GearFile = Path.Combine(profiles, "poe2_gear.md"),
            MemorySchema = "poe2",
        };

        var memory = new FakeMemoryService();
        var setup = new BackseatAgySetup(
            memory,
            rpcUrl: () => "http://127.0.0.1:8765",
            memToken: "mem-token-xyz",
            memoryConfig: new MemoryConfig(),
            memCliPath: fakeMemCli,
            shell: AgyShell.PowerShell);
        string logPath = temp.Combine("agy.log");
        await using AgyBackend backend = new(
            new LlmConfig { TurnTimeoutSeconds = 15 },
            cmdOverride: AgyTestSupport.FakeAgyCommand("integration", logPath),
            workdir: workdir,
            sessionSetup: setup);

        try
        {
            await backend.StartAsync(profile);
            string sid = backend.SessionId!;
            Assert.StartsWith("s-", sid);
            string settingsPath = Path.Combine(workdir, ".backseat", $"agy-settings-{sid}.json");
            string shimPath = Path.Combine(workdir, ".backseat", "bin", $"backseat-mem-{sid}.cmd");
            Assert.True(File.Exists(settingsPath));
            Assert.True(File.Exists(shimPath));

            string output = await AgyTestSupport.AskAsync(
                backend,
                AgyTestSupport.Voice("I just replaced my weapon with this wand"));

            Assert.Contains("RC=0", output);
            Assert.Contains("Updated Weapon -> Brimstone Weaver", output);
            Assert.Contains("ERR=", output);
            Assert.Equal(1, backend.LastToolCallCount);
            Assert.NotNull(backend.LastUsage);
            Assert.Equal(11, backend.LastUsage!["input_tokens"]);
            Assert.Equal(7, backend.LastUsage["output_tokens"]);
            Assert.Equal(18, backend.LastUsage["total_tokens"]);

            List<JsonElement> memEntries = AgyTestSupport.ReadLog(memLog);
            JsonElement memEntry = Assert.Single(memEntries);
            Assert.Equal("apply", memEntry.GetProperty("mode").GetString());
            Assert.Equal("http://127.0.0.1:8765", memEntry.GetProperty("mem_url").GetString());
            Assert.Equal("mem-token-xyz", memEntry.GetProperty("mem_token").GetString());
            Assert.Equal(sid, memEntry.GetProperty("session_id").GetString());
            Assert.Equal("poe2", memEntry.GetProperty("profile").GetString());
            string expectedInbox = Path.GetFullPath(Path.Combine(workdir, ".backseat", "inbox"));
            Assert.Equal(expectedInbox, Path.GetFullPath(memEntry.GetProperty("inbox").GetString()!));
            Assert.Equal(
                expectedInbox,
                Path.GetDirectoryName(Path.GetFullPath(memEntry.GetProperty("op_file").GetString()!)));
            Assert.Contains("\"gear.set\"", memEntry.GetProperty("payload").GetString());
            Assert.Contains("Brimstone Weaver", memEntry.GetProperty("payload").GetString());

            Assert.Equal([sid], memory.Bound.Select(item => item.SessionId).ToArray());
            Assert.Equal("poe2", memory.Bound[0].ProfileKey);

            string stagedGear = File.ReadAllText(
                Path.Combine(workdir, ".agents", "skills", "gear-locker", "SKILL.md"));
            Assert.DoesNotContain("{{", stagedGear);
            Assert.Contains("Weapon Swap", stagedGear);
            using JsonDocument settings = JsonDocument.Parse(File.ReadAllText(settingsPath));
            JsonElement deny = settings.RootElement.GetProperty("permissions").GetProperty("deny");
            Assert.All(
                deny.EnumerateArray().Select(item => item.GetString()!),
                rule => Assert.StartsWith("write_file(/", rule));

            await backend.CloseAsync();
            Assert.False(File.Exists(settingsPath));
            Assert.False(File.Exists(shimPath));
        }
        finally
        {
            await backend.CloseAsync();
        }
    }
}
