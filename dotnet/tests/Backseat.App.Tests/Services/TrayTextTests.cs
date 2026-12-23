using Backseat.App.Infrastructure;
using Backseat.Core.Contracts;
using Backseat.Windows.Interop;
using Xunit;

namespace Backseat.App.Tests.Services;

public sealed class TrayTextTests
{
    [Theory]
    [InlineData(UiState.Starting, "Backseat - Starting (Path of Exile 2)")]
    [InlineData(UiState.Ready, "Backseat - Ready (Path of Exile 2)")]
    [InlineData(UiState.Listening, "Backseat - Listening (Path of Exile 2)")]
    [InlineData(UiState.Thinking, "Backseat - Thinking (Path of Exile 2)")]
    [InlineData(UiState.Speaking, "Backseat - Speaking (Path of Exile 2)")]
    [InlineData(UiState.Error, "Backseat - Error (Path of Exile 2)")]
    public void FormatTooltip_maps_each_ui_state(UiState state, string expected)
    {
        Assert.Equal(expected, TrayText.FormatTooltip(state, "Path of Exile 2"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void FormatTooltip_omits_parenthetical_for_blank_profile(string? profile)
    {
        Assert.Equal("Backseat - Ready", TrayText.FormatTooltip(UiState.Ready, profile));
    }

    [Fact]
    public void FormatTooltip_trims_profile_and_caps_at_tray_tooltip_limit()
    {
        Assert.Equal(
            "Backseat - Ready (General Gaming)",
            TrayText.FormatTooltip(UiState.Ready, "  General Gaming  "));

        string longProfile = new('P', 200);
        string tooltip = TrayText.FormatTooltip(UiState.Listening, longProfile);

        Assert.Equal(TrayIconService.MaxTooltipLength, tooltip.Length);
        Assert.StartsWith("Backseat - Listening (", tooltip, StringComparison.Ordinal);
    }
}
