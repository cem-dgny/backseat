using Backseat.Core.Contracts;
using Backseat.Speech.Zonos;
using Xunit;

namespace Backseat.Windows.Tests.Speech;

public sealed class ZonosVoiceCatalogTests
{
    [Fact]
    public void Catalog_exposes_27_preset_voices_with_savannah_default()
    {
        Assert.Equal(27, ZonosVoiceCatalog.Voices.Count);
        Assert.Equal(27, ZonosVoiceCatalog.VoiceIds.Count);
        Assert.Equal(27, ZonosVoiceCatalog.Options.Count);
        Assert.Equal("savannah", ZonosVoiceCatalog.DefaultVoiceId);
        Assert.Equal("savannah", new ZonosVoiceCatalog().DefaultVoice);
        Assert.Equal("savannah", ZonosVoiceCatalog.VoiceIds[0]);
        Assert.Equal(ZonosModelManifest.VoiceIds.ToArray(), ZonosVoiceCatalog.VoiceIds.ToArray());

        foreach (TtsVoiceDescriptor descriptor in ZonosVoiceCatalog.Voices)
        {
            Assert.True(ZonosModelManifest.TryGetVoice(descriptor.Id, out ZonosModelArtifact? artifact));
            Assert.Equal(artifact.SizeBytes, descriptor.ApproxDownloadBytes);
            Assert.Equal("Apache-2.0", descriptor.License);
            Assert.False(string.IsNullOrWhiteSpace(descriptor.Label));
            Assert.False(string.IsNullOrWhiteSpace(descriptor.Description));
            Assert.False(string.IsNullOrWhiteSpace(descriptor.Gender));
            Assert.False(string.IsNullOrWhiteSpace(descriptor.Accent));
            Assert.False(string.IsNullOrWhiteSpace(descriptor.Tone));
        }

        TtsVoiceDescriptor defaultVoice = ZonosVoiceCatalog.GetVoice("savannah");
        Assert.Equal("savannah", defaultVoice.Id);
        Assert.True(defaultVoice.IsDefault);
        Assert.Contains("Default", defaultVoice.Label, StringComparison.Ordinal);
        Assert.Equal("Female", defaultVoice.Gender);
        Assert.Equal("American English", defaultVoice.Accent);
        Assert.Single(ZonosVoiceCatalog.Voices, static voice => voice.IsDefault);
        Assert.Equal(10, ZonosVoiceCatalog.Voices.Count(static voice => voice.Accent.Contains("English", StringComparison.Ordinal)));
    }

    [Fact]
    public void Catalog_lists_options_and_normalizes_known_voices()
    {
        IVoiceCatalog catalog = new ZonosVoiceCatalog();
        IReadOnlyList<VoiceOption> options = catalog.ListVoices();

        Assert.Equal(27, options.Count);
        Assert.Equal("savannah", options[0].Id);
        Assert.Contains("Savannah", options[0].Label, StringComparison.Ordinal);
        Assert.Equal(
            ZonosVoiceCatalog.Options.Select(static option => option.Id).ToArray(),
            catalog.ListVoices("savannah").Select(static option => option.Id).ToArray());

        Assert.Equal("savannah", ZonosVoiceCatalog.NormalizeVoiceId(null));
        Assert.Equal("savannah", ZonosVoiceCatalog.NormalizeVoiceId("   "));
        Assert.Equal("savannah", ZonosVoiceCatalog.NormalizeVoiceId("unknown"));
        Assert.Equal("savannah", ZonosVoiceCatalog.NormalizeVoiceId("../savannah"));
        Assert.Equal("savannah", ZonosVoiceCatalog.NormalizeVoiceId("  SAVANNAH  "));
        Assert.Equal("rupert", ZonosVoiceCatalog.NormalizeVoiceId("  RuPeRt  "));

        Assert.True(ZonosVoiceCatalog.IsKnownVoice("savannah"));
        Assert.True(ZonosVoiceCatalog.IsKnownVoice("  SRAVYA  "));
        Assert.False(ZonosVoiceCatalog.IsKnownVoice("nobody"));
        Assert.False(ZonosVoiceCatalog.IsKnownVoice("../savannah"));
        Assert.Equal("savannah", ZonosVoiceCatalog.GetVoice("nobody").Id);
    }

    [Theory]
    [InlineData("../savannah")]
    [InlineData("..")]
    [InlineData("voices/savannah")]
    [InlineData("voices\\savannah")]
    [InlineData("savannah\u0000")]
    [InlineData("savannah\n")]
    [InlineData("savannah\r")]
    [InlineData("savannah:stream")]
    [InlineData("savannah.safetensors")]
    [InlineData("%2e%2e")]
    [InlineData("savannah savannah")]
    [InlineData("")]
    [InlineData("   ")]
    public void Catalog_rejects_traversal_and_control_voice_ids(string voiceId)
    {
        Assert.False(ZonosVoiceCatalog.IsSafeVoiceId(voiceId));
        Assert.False(ZonosModelManifest.IsSafeVoiceId(voiceId));
        Assert.False(ZonosVoiceCatalog.IsKnownVoice(voiceId));
        Assert.False(ZonosVoiceCatalog.TryValidateVoiceId(voiceId, out _));
        Assert.Throws<ArgumentException>(() => ZonosVoiceCatalog.ValidateVoiceId(voiceId));
        Assert.Equal(ZonosVoiceCatalog.DefaultVoiceId, ZonosVoiceCatalog.NormalizeVoiceId(voiceId));
        Assert.Equal(ZonosVoiceCatalog.DefaultVoiceId, ZonosVoiceCatalog.GetVoice(voiceId).Id);
    }

    [Fact]
    public void Catalog_rejects_oversized_and_unknown_voice_ids()
    {
        string oversized = new('a', 65);
        Assert.False(ZonosVoiceCatalog.IsSafeVoiceId(oversized));
        Assert.Throws<ArgumentException>(() => ZonosVoiceCatalog.ValidateVoiceId(oversized));

        Assert.True(ZonosVoiceCatalog.IsSafeVoiceId("nobody"));
        Assert.False(ZonosVoiceCatalog.IsKnownVoice("nobody"));
        Assert.False(ZonosVoiceCatalog.TryValidateVoiceId("nobody", out string normalized));
        Assert.Equal(ZonosVoiceCatalog.DefaultVoiceId, normalized);
        ArgumentException error = Assert.Throws<ArgumentException>(
            () => ZonosVoiceCatalog.ValidateVoiceId("nobody"));
        Assert.Contains("unknown", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("savannah", error.Message, StringComparison.Ordinal);

        Assert.True(ZonosVoiceCatalog.TryValidateVoiceId("  RuPeRt  ", out normalized));
        Assert.Equal("rupert", normalized);
        Assert.Equal("rupert", ZonosVoiceCatalog.ValidateVoiceId("  RuPeRt  "));
    }
}
