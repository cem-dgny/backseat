using System.Runtime.CompilerServices;
using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Events;
using Backseat.Core.Llm;
using Backseat.Core.Orchestration;
using Xunit;

namespace Backseat.Core.Tests.Orchestration;

public sealed class OrchestratorRetryTurnTests
{
    private static UiEventBus CreateBus(AppConfig cfg) =>
        new(SnapshotBuilder.CreateInitial(cfg, SnapshotBuilder.DefaultEngine(cfg)));

    private static async Task WaitUntilAsync(Func<bool> condition, string message)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        Assert.True(condition(), message);
    }

    [Fact]
    public async Task Failed_turn_payload_replays_exact_prompt_items_and_screenshots_on_new_model_without_touching_new_staging()
    {
        var cfg = new AppConfig();
        cfg.Llm.Provider = "agy";
        cfg.Llm.Model = "gemini-4-neon-low";
        var primary = new FailingLlm { ErrorMessage = "quota exceeded" };
        var secondary = new FakeLlm();
        var switchable = new SwitchableLlmBackend(
            cfg.Llm,
            provider => provider == "agy" ? primary : secondary);
        UiEventBus bus = CreateBus(cfg);
        var memory = new FakeMemory();
        var h = new OrchestratorHarness(cfg: cfg, llm: switchable, memory: memory, eventSink: bus);
        try
        {
            await h.Orch.StartAsync(CancellationToken.None);
            h.Orch.MarkReady();
            await switchable.StartAsync(cfg.ActiveProfile());

            string firstItem = TestItems.Item("Headhunter");
            string secondItem = TestItems.Item("Mageblood");
            h.Staging.AddImage(TestItems.Shot(
                Encoding.UTF8.GetBytes("shot-one"),
                dhash: 11,
                width: 1920,
                height: 1080));
            h.Staging.AddImage(TestItems.Shot(
                Encoding.UTF8.GetBytes("shot-two"),
                dhash: 23,
                width: 1280,
                height: 720));
            h.Staging.AddClipboard(firstItem);
            h.Staging.AddClipboard(secondItem);

            Assert.True(await h.Orch.SubmitTextTurnAsync("Useless, right?", false));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(UiState.Error, h.Orch.Snapshot.State);
            TurnRecord failed = Assert.Single(bus.GetSnapshot().Turns);
            Assert.Equal("error", failed.Status);
            Assert.Equal("Useless, right?", failed.Question);
            Assert.Equal(4, failed.Attachments.Count);
            CopilotRequest firstRequest = Assert.Single(primary.Requests);
            Assert.Equal("Useless, right?", firstRequest.Transcript);
            Assert.Equal(2, firstRequest.Images.Count);
            Assert.Equal(new[] { firstItem, secondItem }, firstRequest.ClipboardItems);

            string stagedClip = TestItems.Item("Fresh Drop");
            h.Staging.AddClipboard(stagedClip);
            h.Staging.AddImage(TestItems.Shot(Encoding.UTF8.GetBytes("fresh-shot"), dhash: 41, width: 320, height: 200));
            StagingState stagingBefore = h.Orch.GetStagingState();
            IReadOnlyList<StagedItemInfo> stagedImagesBefore = stagingBefore.Images;
            IReadOnlyList<StagedItemInfo> stagedClipsBefore = stagingBefore.Clips;
            Assert.Single(stagedImagesBefore);
            Assert.Single(stagedClipsBefore);
            Assert.Equal(stagedClip, stagedClipsBefore[0].ItemText);

            cfg.Llm.Provider = "omp";
            cfg.Llm.Model = "opencode-go/deepseek-v4.1-flash";
            cfg.Llm.Effort = "high";
            await h.Orch.ReloadLlmConfigurationAsync();
            Assert.Empty(secondary.Requests);

            bool accepted = await h.Orch.RetryTurnAsync(new RetryTurnRequest
            {
                TurnId = failed.TurnId,
                Prompt = "Useless, right?",
                Mode = PttMode.Typed,
                Attachments = [.. failed.Attachments],
                SpeakReply = false,
            });
            Assert.True(accepted);
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Empty(primary.Requests.Skip(1));
            CopilotRequest retried = Assert.Single(secondary.Requests);
            Assert.Equal("Useless, right?", retried.Transcript);
            Assert.Equal(PttMode.Typed, retried.Mode);
            Assert.Equal(2, retried.Images.Count);
            Assert.Equal(Encoding.UTF8.GetBytes("shot-one"), retried.Images[0].Data);
            Assert.Equal(Encoding.UTF8.GetBytes("shot-two"), retried.Images[1].Data);
            Assert.Equal(new[] { firstItem, secondItem }, retried.ClipboardItems);

            StagingState stagingAfter = h.Orch.GetStagingState();
            IReadOnlyList<StagedItemInfo> stagedImagesAfter = stagingAfter.Images;
            IReadOnlyList<StagedItemInfo> stagedClipsAfter = stagingAfter.Clips;
            StagedItemInfo keptImage = Assert.Single(stagedImagesAfter);
            StagedItemInfo keptClip = Assert.Single(stagedClipsAfter);
            Assert.Contains("320x200", keptImage.Detail);
            Assert.Equal(stagedClip, keptClip.ItemText);
            Assert.Equal(1, h.Staging.ImageCount);
            Assert.Equal(1, h.Staging.ClipCount);

            UiSnapshot snapshot = bus.GetSnapshot();
            Assert.Equal(2, snapshot.Turns.Count);
            Assert.Equal("error", snapshot.Turns[0].Status);
            Assert.Equal("done", snapshot.Turns[1].Status);
            Assert.Equal("Useless, right?", snapshot.Turns[1].Question);
            Assert.Equal("Hello there. Next sentence.", snapshot.Turns[1].Answer);
            Assert.Equal(cfg.Llm.Model, snapshot.Turns[1].Model);
            Assert.Equal("omp", snapshot.Engine.LlmProvider);
            Assert.Equal(1, snapshot.TurnCount);

            Assert.Equal(2, memory.Turns.Count);
            Assert.Equal(2, memory.Turns[^1].ImageCount);
            Assert.Equal(new[] { firstItem, secondItem }, memory.Turns[^1].ClipboardItems);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Retry_is_rejected_while_another_turn_is_active()
    {
        var llm = new FailThenStallLlm();
        UiEventBus bus = CreateBus(new AppConfig());
        var h = new OrchestratorHarness(llm: llm, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            h.Staging.AddClipboard(TestItems.Item("Headhunter"));
            Assert.True(await h.Orch.SubmitTextTurnAsync("first fail", false));
            await h.Orch.WaitForTurnIdleAsync();
            TurnRecord failed = Assert.Single(bus.GetSnapshot().Turns);
            Assert.Equal("error", failed.Status);

            Assert.True(await h.Orch.SubmitTextTurnAsync("second active", false));
            await llm.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(h.Orch.TurnInProgress);
            Assert.Equal(CopilotState.Processing, h.Orch.State);
            Assert.Equal(2, bus.GetSnapshot().Turns.Count);

            bool accepted = await h.Orch.RetryTurnAsync(new RetryTurnRequest
            {
                TurnId = failed.TurnId,
                Prompt = "first fail",
                Mode = PttMode.Typed,
                SpeakReply = false,
            });

            Assert.False(accepted);
            Assert.Equal(2, llm.Requests.Count);
            Assert.Equal(2, bus.GetSnapshot().Turns.Count);
            Assert.Equal(CopilotState.Processing, h.Orch.State);

            llm.Gate.TrySetResult(true);
            await h.Orch.WaitForTurnIdleAsync();
            Assert.Equal(1, h.Orch.TurnCount);
            Assert.Equal(2, llm.Requests.Count);
        }
        finally
        {
            llm.Gate.TrySetResult(true);
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Retry_that_fails_a_second_time_remains_retryable()
    {
        var llm = new FailTwiceLlm();
        UiEventBus bus = CreateBus(new AppConfig());
        var h = new OrchestratorHarness(llm: llm, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            string item = TestItems.Item("Mageblood");
            h.Staging.AddImage(TestItems.Shot(Encoding.UTF8.GetBytes("shot"), dhash: 7, width: 800, height: 600));
            h.Staging.AddClipboard(TestItems.Item("Headhunter"));
            h.Staging.AddClipboard(item);

            Assert.True(await h.Orch.SubmitTextTurnAsync("still out of quota?", false));
            await h.Orch.WaitForTurnIdleAsync();
            TurnRecord firstFailed = Assert.Single(bus.GetSnapshot().Turns);
            Assert.Equal("error", firstFailed.Status);
            Assert.Single(llm.Requests);

            Assert.True(await h.Orch.RetryTurnAsync(new RetryTurnRequest
            {
                TurnId = firstFailed.TurnId,
                Prompt = "still out of quota?",
                Mode = PttMode.Typed,
                SpeakReply = false,
            }));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(2, llm.Requests.Count);
            Assert.All(llm.Requests, request =>
            {
                Assert.Equal("still out of quota?", request.Transcript);
                Assert.Single(request.Images);
                Assert.Equal(
                    new[] { TestItems.Item("Headhunter"), item },
                    request.ClipboardItems);
            });

            TurnRecord[] failedTurns = [.. bus.GetSnapshot().Turns];
            Assert.Equal(2, failedTurns.Length);
            Assert.All(failedTurns, turn => Assert.Equal("error", turn.Status));
            TurnRecord secondFailed = failedTurns[1];
            Assert.NotEqual(firstFailed.TurnId, secondFailed.TurnId);

            Assert.True(await h.Orch.RetryTurnAsync(new RetryTurnRequest
            {
                TurnId = secondFailed.TurnId,
                Prompt = "still out of quota?",
                Mode = PttMode.Typed,
                SpeakReply = false,
            }));
            await h.Orch.WaitForTurnIdleAsync();

            Assert.Equal(3, llm.Requests.Count);
            Assert.Equal("still out of quota?", llm.Requests[2].Transcript);
            Assert.Single(llm.Requests[2].Images);
            Assert.Equal(new[] { TestItems.Item("Headhunter"), item }, llm.Requests[2].ClipboardItems);
            UiSnapshot finalSnapshot = bus.GetSnapshot();
            Assert.Equal(3, finalSnapshot.Turns.Count);
            Assert.Equal("done", finalSnapshot.Turns[2].Status);
            Assert.Equal("Recovered.", finalSnapshot.Turns[2].Answer);
            Assert.Equal(1, h.Orch.TurnCount);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Restored_history_failed_turn_retries_with_user_text_and_persists_new_turn()
    {
        var store = new RestoredFailedTurnStore();
        UiEventBus bus = CreateBus(new AppConfig());
        var llm = new FakeLlm();
        var h = new OrchestratorHarness(llm: llm, eventSink: bus, sessions: store);
        try
        {
            await h.Orch.StartAsync(CancellationToken.None);
            h.Orch.MarkReady();

            TurnRecord restored = Assert.Single(bus.GetSnapshot().Turns);
            Assert.Equal("restored-fail-1", restored.TurnId);
            Assert.Equal("error", restored.Status);
            Assert.Equal("What did I miss?", restored.Question);
            Assert.Equal(2, restored.Attachments.Count);

            bool accepted = await h.Orch.RetryTurnAsync(new RetryTurnRequest
            {
                TurnId = restored.TurnId,
                Prompt = restored.Question,
                Mode = restored.Mode,
                Attachments = [.. restored.Attachments],
                SpeakReply = false,
            });
            Assert.True(accepted);
            await h.Orch.WaitForTurnIdleAsync();

            CopilotRequest request = Assert.Single(llm.Requests);
            Assert.Equal("What did I miss?", request.Transcript);
            Assert.Empty(request.Images);
            Assert.Empty(request.ClipboardItems);

            UiSnapshot snapshot = bus.GetSnapshot();
            Assert.Equal(2, snapshot.Turns.Count);
            Assert.Equal("done", snapshot.Turns[1].Status);
            Assert.Equal("Hello there. Next sentence.", snapshot.Turns[1].Answer);
            await WaitUntilAsync(
                () => store.AppendedTurns.Count == 1,
                "retried turn was not persisted to the chat session store");
            ChatSessionTurnRecord persisted = Assert.Single(store.AppendedTurns);
            Assert.Equal("What did I miss?", persisted.Question);
            Assert.Equal("done", persisted.Status);
            Assert.Empty(persisted.Attachments);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Retry_payload_does_not_leak_across_profile_switches()
    {
        var cfg = new AppConfig();
        var llm = new FailingLlm { ErrorMessage = "quota exceeded" };
        UiEventBus bus = CreateBus(cfg);
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, eventSink: bus);
        try
        {
            h.Orch.MarkReady();
            h.Staging.AddClipboard(TestItems.Item("Headhunter"));
            Assert.True(await h.Orch.SubmitTextTurnAsync("poe2 secret", false));
            await h.Orch.WaitForTurnIdleAsync();
            TurnRecord failed = Assert.Single(bus.GetSnapshot().Turns);
            Assert.Equal("error", failed.Status);
            Assert.Single(llm.Requests);

            await h.Orch.SwitchProfileToAsync("general");
            Assert.Equal("general", cfg.ActiveProfileKey);

            bool acceptedAfterSwitch = await h.Orch.RetryTurnAsync(new RetryTurnRequest
            {
                TurnId = failed.TurnId,
                Prompt = "poe2 secret",
                Mode = PttMode.Typed,
                Attachments = [.. failed.Attachments],
                SpeakReply = false,
            });
            Assert.False(acceptedAfterSwitch);
            Assert.Single(llm.Requests);

            await h.Orch.SwitchProfileToAsync("poe2");
            bool acceptedAfterReturn = await h.Orch.RetryTurnAsync(new RetryTurnRequest
            {
                TurnId = failed.TurnId,
                Prompt = "poe2 secret",
                Mode = PttMode.Typed,
                SpeakReply = false,
            });
            Assert.False(acceptedAfterReturn);
            Assert.Single(llm.Requests);
        }
        finally
        {
            await h.Orch.CloseAsync();
        }
    }

    [Fact]
    public async Task Retry_during_in_flight_profile_switch_is_rejected_without_extra_llm_request()
    {
        var cfg = new AppConfig();
        var llm = new FailingLlm { ErrorMessage = "quota exceeded" };
        UiEventBus bus = CreateBus(cfg);
        var h = new OrchestratorHarness(cfg: cfg, llm: llm, eventSink: bus);
        var switchEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSwitch = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            h.Orch.MarkReady();
            h.Staging.AddClipboard(TestItems.Item("Headhunter"));
            Assert.True(await h.Orch.SubmitTextTurnAsync("poe2 secret", false));
            await h.Orch.WaitForTurnIdleAsync();
            TurnRecord failed = Assert.Single(bus.GetSnapshot().Turns);
            Assert.Equal("error", failed.Status);
            Assert.Single(llm.Requests);

            llm.ResetHandler = async profile =>
            {
                if (string.Equals(profile.Key, "general", StringComparison.Ordinal))
                {
                    switchEntered.TrySetResult(true);
                    await releaseSwitch.Task.ConfigureAwait(false);
                }
            };

            Task<GameProfile> switching = h.Orch.SwitchProfileToAsync("general");
            await switchEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal("poe2", cfg.ActiveProfileKey);

            Task<bool> retrying = h.Orch.RetryTurnAsync(new RetryTurnRequest
            {
                TurnId = failed.TurnId,
                Prompt = "poe2 secret",
                Mode = PttMode.Typed,
                Attachments = [.. failed.Attachments],
                SpeakReply = false,
            });
            await Task.Delay(50);
            Assert.False(retrying.IsCompleted);

            releaseSwitch.TrySetResult(true);
            GameProfile switched = await switching.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal("general", switched.Key);
            Assert.Equal("general", cfg.ActiveProfileKey);

            bool accepted = await retrying.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(accepted);
            Assert.Single(llm.Requests);
            Assert.False(h.Orch.TurnInProgress);
            Assert.Equal(CopilotState.Idle, h.Orch.State);
        }
        finally
        {
            releaseSwitch.TrySetResult(true);
            await h.Orch.CloseAsync();
        }
    }

    private sealed class FailThenStallLlm : FakeLlm
    {
        public TaskCompletionSource<bool> SecondStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> Gate { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async IAsyncEnumerable<string> AskStreamAsync(
            CopilotRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            int count;
            lock (Requests)
            {
                Requests.Add(request);
                count = Requests.Count;
            }

            if (count == 1)
            {
                await Task.Yield();
                throw new InvalidOperationException("quota exceeded");
            }

            if (count == 2)
            {
                SecondStarted.TrySetResult(true);
                await Gate.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            await Task.Yield();
            yield return "Second done.";
        }
    }

    private sealed class FailTwiceLlm : FakeLlm
    {
        public override async IAsyncEnumerable<string> AskStreamAsync(
            CopilotRequest request,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            int count;
            lock (Requests)
            {
                Requests.Add(request);
                count = Requests.Count;
            }

            await Task.Yield();
            if (count <= 2)
            {
                throw new InvalidOperationException("still out of quota");
            }

            yield return "Recovered.";
        }
    }

    private sealed class RestoredFailedTurnStore : IChatSessionStore
    {
        private readonly ChatSessionRecord _record = new()
        {
            Meta = new ChatSessionMetaRecord
            {
                Id = "session-restored",
                Profile = "poe2",
                CreatedAt = "2026-01-01T00:00:00Z",
                UpdatedAt = "2026-01-01T00:01:00Z",
                Title = "Earlier chat",
                Model = "gemini-4-neon-low",
                Closed = false,
            },
            Entries =
            [
                new ChatSessionTurnEntry(new ChatSessionTurnRecord
                {
                    TurnId = "restored-fail-1",
                    Question = "What did I miss?",
                    Answer = "",
                    Mode = "vision",
                    Status = "error",
                    Model = "gemini-4-neon-low",
                    CreatedAt = "2026-01-01T00:01:00Z",
                    Attachments =
                    [
                        new ChatSessionAttachmentRecord
                        {
                            Kind = "image",
                            Label = "Screenshot 1",
                            Detail = "1280x720",
                        },
                        new ChatSessionAttachmentRecord
                        {
                            Kind = "clipboard",
                            Label = "Item Class: Helmets",
                            Detail = "140 chars",
                        },
                    ],
                }),
            ],
        };

        public List<ChatSessionTurnRecord> AppendedTurns { get; } = [];

        public ChatSessionRecord? LoadLatestActiveSession(string profileKey) =>
            string.Equals(profileKey, "poe2", StringComparison.Ordinal) ? _record : null;

        public IReadOnlyList<ChatSessionSummary> ListSessions(
            string profileKey,
            string? searchQuery = null,
            int limit = 50) => [];

        public ChatSessionRecord? LoadSession(string profileKey, string sessionId) => null;

        public bool AppendTurn(string profileKey, string sessionId, ChatSessionTurnRecord turn)
        {
            AppendedTurns.Add(turn);
            return true;
        }

        public bool AppendCompaction(
            string profileKey,
            string sessionId,
            ChatSessionCompactionRecord compaction) => false;

        public bool CloseSession(string profileKey, string sessionId) => true;

        public bool DeleteSession(string profileKey, string sessionId) => false;

        public string ExportSessionMarkdown(ChatSessionRecord session) => "";
    }
}
