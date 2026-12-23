using Backseat.Windows.Interop;
using Xunit;

namespace Backseat.Windows.Tests.Interop;

public sealed class DarkTitleBarTests
{
    [Fact]
    public void Apply_null_handle_returns_false_without_calling_setter()
    {
        var calls = new List<int>();

        bool applied = DarkTitleBar.Apply(IntPtr.Zero, (_, attribute) =>
        {
            calls.Add(attribute);
            return true;
        });

        Assert.False(applied);
        Assert.Empty(calls);
        Assert.False(DarkTitleBar.Apply(IntPtr.Zero));
    }

    [Fact]
    public void Apply_uses_attribute_20_first()
    {
        var calls = new List<int>();
        var hwnd = new IntPtr(0x1234);

        bool applied = DarkTitleBar.Apply(hwnd, (handle, attribute) =>
        {
            Assert.Equal(hwnd, handle);
            calls.Add(attribute);
            return true;
        });

        Assert.True(applied);
        Assert.Equal(new[] { DarkTitleBar.UseImmersiveDarkMode }, calls);
        Assert.Equal(20, DarkTitleBar.UseImmersiveDarkMode);
    }

    [Fact]
    public void Apply_falls_back_to_attribute_19_when_20_is_rejected()
    {
        var calls = new List<int>();
        var hwnd = new IntPtr(0x1234);

        bool applied = DarkTitleBar.Apply(hwnd, (_, attribute) =>
        {
            calls.Add(attribute);
            return attribute == 19;
        });

        Assert.True(applied);
        Assert.Equal(new[] { 20, 19 }, calls);
        Assert.Equal(19, DarkTitleBar.UseImmersiveDarkModeBefore20H1);
    }

    [Fact]
    public void Apply_returns_false_when_both_attributes_fail()
    {
        bool applied = DarkTitleBar.Apply(new IntPtr(0x1234), (_, _) => false);

        Assert.False(applied);
    }

    [Fact]
    public void Apply_invalid_native_handle_is_safe()
    {
        Assert.False(DarkTitleBar.Apply(new IntPtr(0x7FFF1234)));
    }

    [Fact]
    public void Apply_null_setter_throws_argument_null()
    {
        Assert.Throws<ArgumentNullException>(() => DarkTitleBar.Apply(new IntPtr(1), null!));
    }
}
