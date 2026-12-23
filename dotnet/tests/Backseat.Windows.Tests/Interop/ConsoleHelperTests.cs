using Backseat.Windows.Interop;
using Xunit;

namespace Backseat.Windows.Tests.Interop;

public sealed class ConsoleHelperTests
{
    [Fact]
    public void TryAttachParentConsole_attaches_when_not_already_attached()
    {
        var attachCalls = new List<int>();
        int initialized = 0;

        bool attached = ConsoleHelper.TryAttachParentConsole(
            pid =>
            {
                attachCalls.Add(pid);
                return true;
            },
            static () => false,
            () => initialized++);

        Assert.True(attached);
        Assert.Equal([-1], attachCalls);
        Assert.Equal(1, initialized);
        Assert.Equal(-1, ConsoleHelper.AttachParentProcess);
    }

    [Fact]
    public void TryAttachParentConsole_succeeds_when_already_attached()
    {
        int attachCalls = 0;
        int initialized = 0;

        bool attached = ConsoleHelper.TryAttachParentConsole(
            _ =>
            {
                attachCalls++;
                return false;
            },
            static () => true,
            () => initialized++);

        Assert.True(attached);
        Assert.Equal(0, attachCalls);
        Assert.Equal(1, initialized);
    }

    [Fact]
    public void TryAttachParentConsole_returns_false_and_skips_initializer_when_no_console()
    {
        var attachCalls = new List<int>();
        int initialized = 0;

        bool attached = ConsoleHelper.TryAttachParentConsole(
            pid =>
            {
                attachCalls.Add(pid);
                return false;
            },
            static () => false,
            () => initialized++);

        Assert.False(attached);
        Assert.Equal([-1], attachCalls);
        Assert.Equal(0, initialized);
    }

    [Fact]
    public void TryAttachParentConsole_handles_null_initializer()
    {
        Assert.True(ConsoleHelper.TryAttachParentConsole(static _ => true, static () => false, null));
    }

    [Fact]
    public void TryAttachParentConsole_swallows_delegate_and_initializer_exceptions()
    {
        Assert.False(ConsoleHelper.TryAttachParentConsole(
            static _ => throw new InvalidOperationException("attach failed"),
            static () => false));
        Assert.False(ConsoleHelper.TryAttachParentConsole(
            static _ => false,
            static () => throw new InvalidOperationException("probe failed")));
        Assert.True(ConsoleHelper.TryAttachParentConsole(
            static _ => true,
            static () => false,
            static () => throw new InvalidOperationException("writer failed")));
        Assert.Throws<ArgumentNullException>(() =>
            ConsoleHelper.TryAttachParentConsole(null!, static () => false));
        Assert.Throws<ArgumentNullException>(() =>
            ConsoleHelper.TryAttachParentConsole(static _ => false, null!));
    }

    [Fact]
    public void WriteOut_and_WriteError_append_newline_and_never_throw()
    {
        TextWriter originalOut = Console.Out;
        TextWriter originalError = Console.Error;
        try
        {
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            Console.SetOut(stdout);
            Console.SetError(stderr);

            ConsoleHelper.WriteOut("hello");
            ConsoleHelper.WriteError("problem");

            Assert.Equal("hello" + Environment.NewLine, stdout.ToString());
            Assert.Equal("problem" + Environment.NewLine, stderr.ToString());

            Console.SetOut(new ThrowingWriter());
            Console.SetError(new ThrowingWriter());
            ConsoleHelper.WriteOut("ignored");
            ConsoleHelper.WriteError("ignored");
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private sealed class ThrowingWriter : TextWriter
    {
        public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

        public override void Write(char[] buffer, int index, int count) =>
            throw new IOException("closed");
    }
}
