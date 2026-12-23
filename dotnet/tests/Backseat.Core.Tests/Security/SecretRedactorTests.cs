using Backseat.Core.Contracts;
using Backseat.Core.Security;
using Xunit;

namespace Backseat.Core.Tests.Security;

public sealed class SecretRedactorTests
{
    private const string GeminiKey = "AIzaSyD-1234567890abcdefghijklmnopQRST";
    private const string OpenAiProjectKey = "sk-proj-abcdefghijklmnopqrstuvwxyz0123456789";
    private const string OpenRouterKey = "sk-or-v1-abcdef0123456789abcdef0123456789";
    private const string AnthropicKey = "sk-ant-api03-abcdefghijklmnopqrstuvwxyz0123456789";

    [Fact]
    public void Redacts_gemini_api_keys()
    {
        var redactor = new SecretRedactor();

        string result = redactor.Redact("provider key: " + GeminiKey + " (end)");

        Assert.Equal("provider key: [REDACTED] (end)", result);
        Assert.DoesNotContain(GeminiKey, result, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(OpenAiProjectKey)]
    [InlineData(OpenRouterKey)]
    [InlineData(AnthropicKey)]
    [InlineData("sk-1234567890abcdefghij")]
    [InlineData("sk-or-abcdef0123456789abcdef")]
    public void Redacts_known_sk_key_shapes(string key)
    {
        var redactor = new SecretRedactor();

        string result = redactor.Redact("before " + key + " after");

        Assert.Equal("before [REDACTED] after", result);
        Assert.DoesNotContain(key, result, StringComparison.Ordinal);
    }

    [Fact]
    public void Redacts_multiple_key_shapes_in_one_line()
    {
        var redactor = new SecretRedactor();
        string text = $"gemini={GeminiKey} openai={OpenAiProjectKey} router={OpenRouterKey}";

        string result = redactor.Redact(text);

        Assert.Equal("gemini=[REDACTED] openai=[REDACTED] router=[REDACTED]", result);
        Assert.DoesNotContain("AIza", result, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-", result, StringComparison.Ordinal);
    }

    [Fact]
    public void Redacts_authorization_bearer_headers_and_standalone_bearer_tokens()
    {
        var redactor = new SecretRedactor();

        string header = redactor.Redact("Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.payload.sig");
        string lowercaseHeader = redactor.Redact("authorization: bearer token1234567890");
        string standalone = redactor.Redact("Sent Bearer abcdef1234567890 to provider");

        Assert.Equal("Authorization: Bearer [REDACTED]", header);
        Assert.Equal("authorization: bearer [REDACTED]", lowercaseHeader);
        Assert.Equal("Sent Bearer [REDACTED] to provider", standalone);
    }

    [Fact]
    public void Redacts_x_goog_api_key_header_and_query_parameter()
    {
        var redactor = new SecretRedactor();

        string header = redactor.Redact("x-goog-api-key: " + GeminiKey);
        string equalsHeader = redactor.Redact("x-goog-api-key=customheaderkey123");
        string query = redactor.Redact("https://example.test/v1beta/models?key=plainsecret123&pageSize=20");

        Assert.Equal("x-goog-api-key: [REDACTED]", header);
        Assert.Equal("x-goog-api-key=[REDACTED]", equalsHeader);
        Assert.Equal("https://example.test/v1beta/models?key=[REDACTED]&pageSize=20", query);
    }

    [Fact]
    public void Redacts_registered_runtime_secret_values()
    {
        var redactor = new SecretRedactor();
        redactor.RegisterSecret("custom-token-abcdef");

        string result = redactor.Redact("failure with token=custom-token-abcdef and more");

        Assert.Equal("failure with token=[REDACTED] and more", result);
        Assert.DoesNotContain("custom-token-abcdef", result, StringComparison.Ordinal);
    }

    [Fact]
    public void Registered_secrets_are_replaced_longest_first()
    {
        var redactor = new SecretRedactor();
        redactor.RegisterSecret("abcdefghij");
        redactor.RegisterSecret("abcdefghijklmnop");

        string result = redactor.Redact("abcdefghijklmnop tail");

        Assert.Equal("[REDACTED] tail", result);
    }

    [Fact]
    public void Ignores_short_or_blank_registered_secrets_and_clears_on_request()
    {
        var redactor = new SecretRedactor();
        redactor.RegisterSecret("12345");
        redactor.RegisterSecret("      ");
        redactor.RegisterSecret("secret123");

        Assert.Equal("12345", redactor.Redact("12345"));
        Assert.Equal("[REDACTED]", redactor.Redact("secret123"));

        redactor.ClearSecrets();

        Assert.Equal("secret123", redactor.Redact("secret123"));
    }

    [Fact]
    public void Handles_null_empty_and_plain_text_without_throwing()
    {
        var redactor = new SecretRedactor();
        redactor.RegisterSecret(null);
        redactor.RegisterSecret("");
        redactor.RegisterSecret("abc");

        Assert.Equal(string.Empty, redactor.Redact(null));
        Assert.Equal(string.Empty, redactor.Redact(""));
        Assert.Equal("plain sentence with sk-short and AIza", redactor.Redact("plain sentence with sk-short and AIza"));
    }

    [Fact]
    public void Is_thread_safe_under_concurrent_registration_and_redaction()
    {
        var redactor = new SecretRedactor();
        string[] tokens = Enumerable.Range(0, 32)
            .Select(index => $"runtime-secret-{index:D2}-abcdef")
            .ToArray();

        Parallel.For(0, 128, index =>
        {
            redactor.RegisterSecret(tokens[index % tokens.Length]);
            _ = redactor.Redact($"value {tokens[index % tokens.Length]} and {GeminiKey}");
        });

        string combined = string.Join(" | ", tokens);
        string redacted = redactor.Redact(combined);

        Assert.Equal(string.Join(" | ", tokens.Select(_ => "[REDACTED]")), redacted);
    }
}

public sealed class InMemorySecretStoreTests
{
    [Fact]
    public void Reports_ephemeral_store_metadata()
    {
        ISecretStore store = new InMemorySecretStore();

        Assert.False(store.IsPersistent);
        Assert.Equal("In-memory (test)", store.StoreDescription);
    }

    [Fact]
    public void Round_trips_overwrites_and_deletes_secrets()
    {
        var store = new InMemorySecretStore();
        const string key = SecretKeys.GeminiApiKey;

        Assert.False(store.HasSecret(key));
        Assert.Null(store.GetSecret(key));
        Assert.False(store.DeleteSecret(key));

        store.SetSecret(key, "first-secret-value");
        Assert.True(store.HasSecret(key));
        Assert.Equal("first-secret-value", store.GetSecret(key));

        store.SetSecret(key, "second-secret-value");
        Assert.Equal("second-secret-value", store.GetSecret(key));

        Assert.True(store.DeleteSecret(key));
        Assert.False(store.HasSecret(key));
        Assert.Null(store.GetSecret(key));
        Assert.False(store.DeleteSecret(key));
    }

    [Fact]
    public void Lists_present_keys_in_candidate_order_without_duplicates()
    {
        var store = new InMemorySecretStore();
        store.SetSecret(SecretKeys.OpenAiApiKey, "openai-secret");
        store.SetSecret(SecretKeys.GeminiApiKey, "gemini-secret");

        IReadOnlyList<string> present = store.ListKnownPresentKeys(
        [
            SecretKeys.OpenAiApiKey,
            SecretKeys.OpenRouterApiKey,
            SecretKeys.OpenAiApiKey,
            " ",
            SecretKeys.GeminiApiKey,
        ]);

        Assert.Equal([SecretKeys.OpenAiApiKey, SecretKeys.GeminiApiKey], present);
    }

    [Fact]
    public void Rejects_blank_keys_and_empty_values()
    {
        var store = new InMemorySecretStore();

        Assert.Throws<ArgumentException>(() => store.SetSecret(" ", "value"));
        Assert.Throws<ArgumentException>(() => store.GetSecret(""));
        Assert.Throws<ArgumentException>(() => store.HasSecret(""));
        Assert.Throws<ArgumentException>(() => store.DeleteSecret(""));
        Assert.Throws<ArgumentNullException>(() => store.SetSecret("key", null!));
        Assert.Throws<ArgumentException>(() => store.SetSecret("key", ""));
        Assert.Throws<ArgumentNullException>(() => store.ListKnownPresentKeys(null!));
    }

    [Theory]
    [InlineData("gemini", SecretKeys.GeminiApiKey)]
    [InlineData("openai", SecretKeys.OpenAiApiKey)]
    [InlineData("openrouter", SecretKeys.OpenRouterApiKey)]
    [InlineData(" Gemini ", SecretKeys.GeminiApiKey)]
    public void Maps_llm_provider_keys_to_secret_keys(string providerKey, string expected)
    {
        Assert.Equal(expected, SecretKeys.ForLlmProvider(providerKey));
    }

    [Fact]
    public void Rejects_unknown_llm_provider_keys()
    {
        Assert.Equal("backseat/llm/gemini", SecretKeys.GeminiApiKey);
        Assert.Equal("backseat/llm/openai", SecretKeys.OpenAiApiKey);
        Assert.Equal("backseat/llm/openrouter", SecretKeys.OpenRouterApiKey);

        Assert.Throws<ArgumentOutOfRangeException>(() => SecretKeys.ForLlmProvider("agy"));
        Assert.Throws<ArgumentOutOfRangeException>(() => SecretKeys.ForLlmProvider(""));
    }
}
