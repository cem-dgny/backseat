using System.Text;

namespace Backseat.Windows.Interop;

/// <summary>
/// Attaches a GUI process to its parent terminal console and writes plain
/// text to stdout/stderr when a console is available.
/// </summary>
public static class ConsoleHelper
{
    public const int AttachParentProcess = -1;

    public static bool TryAttachParentConsole()
    {
        return TryAttachParentConsole(
            NativeMethods.AttachConsole,
            static () => NativeMethods.GetConsoleWindow() != IntPtr.Zero,
            InitializeWriters);
    }

    public static bool TryAttachParentConsole(
        Func<int, bool> attachConsole,
        Func<bool> alreadyAttached,
        Action? initializeWriters = null)
    {
        ArgumentNullException.ThrowIfNull(attachConsole);
        ArgumentNullException.ThrowIfNull(alreadyAttached);

        bool attached;
        try
        {
            attached = alreadyAttached() || attachConsole(AttachParentProcess);
        }
        catch
        {
            return false;
        }

        if (!attached)
        {
            return false;
        }

        try
        {
            initializeWriters?.Invoke();
        }
        catch
        {
        }

        return true;
    }

    public static void WriteOut(string text)
    {
        try
        {
            Console.Out.Write((text ?? string.Empty) + Environment.NewLine);
        }
        catch
        {
        }
    }

    public static void WriteError(string text)
    {
        try
        {
            Console.Error.Write((text ?? string.Empty) + Environment.NewLine);
        }
        catch
        {
        }
    }

    private static void InitializeWriters()
    {
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var stdout = new StreamWriter(Console.OpenStandardOutput(), encoding)
        {
            AutoFlush = true,
        };
        Console.SetOut(stdout);
        var stderr = new StreamWriter(Console.OpenStandardError(), encoding)
        {
            AutoFlush = true,
        };
        Console.SetError(stderr);
    }
}
