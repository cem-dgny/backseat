using Backseat.Windows.Interop;
using Xunit;

namespace Backseat.Windows.Tests.Interop;

public sealed class DpiHelperTests
{
    [Fact]
    public void TryEnablePerMonitorV2_is_idempotent_and_never_throws()
    {
        bool first = DpiHelper.TryEnablePerMonitorV2();
        bool second = DpiHelper.TryEnablePerMonitorV2();

        Assert.True(first);
        Assert.True(second);
        Assert.True(DpiHelper.IsPerMonitorV2());
    }
}
