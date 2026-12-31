using Backseat.App.Infrastructure;
using Xunit;

namespace Backseat.App.Tests.Infrastructure;

public sealed class ReadyHintFormatterTests
{
    [Fact]
    public void Hold_and_tap_ready_hints_keep_existing_format()
    {
        Assert.Equal(
            "F8 Talk \u00b7 Hold F9 + Screenshot",
            ReadyHintFormatter.Format("Hold", "F9", "F8"));
        Assert.Equal(
            "F8 Talk \u00b7 Tap F9 + Screenshot",
            ReadyHintFormatter.Format("Tap", "F9", "F8"));
        Assert.Equal(
            "Hold F9 + Screenshot",
            ReadyHintFormatter.Format("Hold", "F9", ""));
    }

    [Fact]
    public void Open_mic_ready_hint_is_clean_and_uses_configured_keys()
    {
        Assert.Equal(
            "F8 Talk \u00b7 Open Mic \u00b7 F9 + Screenshot",
            ReadyHintFormatter.Format("Hold", "F9", "F8", "open_mic"));
        Assert.Equal(
            "Open Mic \u00b7 F11 + Screenshot",
            ReadyHintFormatter.Format("Hold", "F11", "", " OPEN_MIC "));
        Assert.Equal(
            "F8 Talk \u00b7 Hold F9 + Screenshot",
            ReadyHintFormatter.Format("Hold", "F9", "F8", "hold"));
    }
}
