using System.Text;
using Backseat.Core.Contracts;
using Backseat.Core.Security;
using Backseat.Windows.Security;
using Xunit;

namespace Backseat.Windows.Tests.Security;

public sealed class WindowsCredentialSecretStoreTests
{
    private const string KeyPrimary = "primary/key";
    private const string KeySecondary = "secondary/key";

    private static string NewPrefix() => "BackseatTest:" + Guid.NewGuid().ToString("N") + ":";

    [Fact]
    public void Reports_persistent_store_metadata()
    {
        ISecretStore store = new WindowsCredentialSecretStore(NewPrefix());

        Assert.True(store.IsPersistent);
        Assert.Equal("Windows Credential Manager", store.StoreDescription);
        Assert.Equal("Windows Credential Manager", WindowsCredentialSecretStore.CredentialManagerDescription);
        Assert.Equal(2560, WindowsCredentialSecretStore.MaxSecretBytes);
    }

    [Fact]
    public void Round_trips_utf8_and_unicode_secret_and_cleans_up()
    {
        var store = new WindowsCredentialSecretStore(NewPrefix());
        const string secret = "AIza-test-\u00e9\u4e2d\u6587-\U0001F511-secret";

        try
        {
            Assert.False(store.HasSecret(KeyPrimary));
            Assert.Null(store.GetSecret(KeyPrimary));
            Assert.False(store.DeleteSecret(KeyPrimary));

            store.SetSecret(KeyPrimary, secret);

            Assert.True(store.HasSecret(KeyPrimary));
            Assert.Equal(secret, store.GetSecret(KeyPrimary));

            Assert.True(store.DeleteSecret(KeyPrimary));
            Assert.False(store.HasSecret(KeyPrimary));
            Assert.Null(store.GetSecret(KeyPrimary));
            Assert.False(store.DeleteSecret(KeyPrimary));
        }
        finally
        {
            store.DeleteSecret(KeyPrimary);
        }
    }

    [Fact]
    public void Overwrites_existing_secret()
    {
        var store = new WindowsCredentialSecretStore(NewPrefix());

        try
        {
            store.SetSecret(KeyPrimary, "first-secret-value");
            store.SetSecret(KeyPrimary, "second-secret-value");

            Assert.True(store.HasSecret(KeyPrimary));
            Assert.Equal("second-secret-value", store.GetSecret(KeyPrimary));
        }
        finally
        {
            store.DeleteSecret(KeyPrimary);
        }
    }

    [Fact]
    public void Isolates_entries_by_target_prefix()
    {
        var storeA = new WindowsCredentialSecretStore(NewPrefix());
        var storeB = new WindowsCredentialSecretStore(NewPrefix());

        try
        {
            storeA.SetSecret(KeyPrimary, "prefix-a-secret");

            Assert.True(storeA.HasSecret(KeyPrimary));
            Assert.False(storeB.HasSecret(KeyPrimary));
            Assert.Null(storeB.GetSecret(KeyPrimary));
        }
        finally
        {
            storeA.DeleteSecret(KeyPrimary);
            storeB.DeleteSecret(KeyPrimary);
        }
    }

    [Fact]
    public void Lists_known_present_keys_in_candidate_order_without_duplicates()
    {
        var store = new WindowsCredentialSecretStore(NewPrefix());

        try
        {
            store.SetSecret(KeyPrimary, "secret-one");
            store.SetSecret(KeySecondary, "secret-two");

            IReadOnlyList<string> present = store.ListKnownPresentKeys(
            [
                KeyPrimary,
                "missing/key",
                KeySecondary,
                KeyPrimary,
                " ",
            ]);

            Assert.Equal([KeyPrimary, KeySecondary], present);
        }
        finally
        {
            store.DeleteSecret(KeyPrimary);
            store.DeleteSecret(KeySecondary);
        }
    }

    [Fact]
    public void Accepts_secret_at_exact_2560_byte_boundary()
    {
        var store = new WindowsCredentialSecretStore(NewPrefix());
        string boundarySecret = new('a', WindowsCredentialSecretStore.MaxSecretBytes);

        try
        {
            store.SetSecret(KeyPrimary, boundarySecret);

            Assert.Equal(boundarySecret, store.GetSecret(KeyPrimary));
        }
        finally
        {
            store.DeleteSecret(KeyPrimary);
        }
    }

    [Fact]
    public void Rejects_oversized_secret_without_leaking_value()
    {
        var store = new WindowsCredentialSecretStore(NewPrefix());
        const string marker = "SUPER-SECRET-MARKER";
        string oversized = marker + new string('z', WindowsCredentialSecretStore.MaxSecretBytes);

        try
        {
            ArgumentException exception = Assert.Throws<ArgumentException>(
                () => store.SetSecret(KeyPrimary, oversized));

            Assert.DoesNotContain(marker, exception.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("zzzzzzzz", exception.Message, StringComparison.Ordinal);
            Assert.False(store.HasSecret(KeyPrimary));
        }
        finally
        {
            store.DeleteSecret(KeyPrimary);
        }
    }

    [Fact]
    public void Measures_oversized_limit_in_utf8_bytes_not_utf16_characters()
    {
        var store = new WindowsCredentialSecretStore(NewPrefix());
        const string marker = "MULTIBYTE-MARKER";
        string multibyte = marker + new string('\u00e9', 1300);

        Assert.True(multibyte.Length < WindowsCredentialSecretStore.MaxSecretBytes);
        Assert.True(Encoding.UTF8.GetByteCount(multibyte) > WindowsCredentialSecretStore.MaxSecretBytes);

        try
        {
            ArgumentException exception = Assert.Throws<ArgumentException>(
                () => store.SetSecret(KeyPrimary, multibyte));

            Assert.DoesNotContain(marker, exception.Message, StringComparison.Ordinal);
            Assert.False(store.HasSecret(KeyPrimary));
        }
        finally
        {
            store.DeleteSecret(KeyPrimary);
        }
    }

    [Fact]
    public void Rejects_blank_keys_and_empty_values()
    {
        var store = new WindowsCredentialSecretStore(NewPrefix());

        Assert.Throws<ArgumentException>(() => store.SetSecret(" ", "value"));
        Assert.Throws<ArgumentException>(() => store.GetSecret(""));
        Assert.Throws<ArgumentException>(() => store.HasSecret(""));
        Assert.Throws<ArgumentException>(() => store.DeleteSecret(""));
        Assert.Throws<ArgumentNullException>(() => store.SetSecret("key", null!));
        Assert.Throws<ArgumentException>(() => store.SetSecret("key", ""));
        Assert.Throws<ArgumentNullException>(() => store.ListKnownPresentKeys(null!));
        Assert.Throws<ArgumentException>(() => new WindowsCredentialSecretStore(" "));
    }

    [Fact]
    public void In_memory_store_matches_windows_store_roundtrip_behavior()
    {
        var windowsStore = new WindowsCredentialSecretStore(NewPrefix());
        var memoryStore = new InMemorySecretStore();

        try
        {
            var stores = new ISecretStore[] { windowsStore, memoryStore };
            foreach (ISecretStore store in stores)
            {
                Assert.False(store.HasSecret(KeyPrimary));
                Assert.Null(store.GetSecret(KeyPrimary));
                Assert.False(store.DeleteSecret(KeyPrimary));

                store.SetSecret(KeyPrimary, "first-value");
                store.SetSecret(KeySecondary, "second-value");
                store.SetSecret(KeyPrimary, "overwritten-value");

                Assert.True(store.HasSecret(KeyPrimary));
                Assert.Equal("overwritten-value", store.GetSecret(KeyPrimary));
                Assert.Equal([KeyPrimary, KeySecondary], store.ListKnownPresentKeys([KeyPrimary, "missing/key", KeySecondary, KeyPrimary]));

                Assert.True(store.DeleteSecret(KeyPrimary));
                Assert.False(store.HasSecret(KeyPrimary));
                Assert.Null(store.GetSecret(KeyPrimary));
                Assert.True(store.DeleteSecret(KeySecondary));
            }
        }
        finally
        {
            windowsStore.DeleteSecret(KeyPrimary);
            windowsStore.DeleteSecret(KeySecondary);
        }
    }
}
