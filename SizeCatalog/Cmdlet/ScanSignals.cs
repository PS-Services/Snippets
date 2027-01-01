using System.Runtime.InteropServices;

namespace Snippets.SizeCatalog.PowerShell;

internal sealed class ScanSignals : IDisposable
{
    private readonly CancellationTokenSource stop;
    private readonly Handler? handler;
    private delegate bool Handler(uint signal);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleCtrlHandler(Handler callback, bool add);

    internal ScanSignals(CancellationTokenSource source)
    {
        stop = source;
        // Intercept Ctrl+Break before the Windows PowerShell host enters the debugger.
        if (OperatingSystem.IsWindows())
        {
            Handler callback = OnSignal;
            if (SetConsoleCtrlHandler(callback, true))
            {
                handler = callback;
                return;
            }
        }
        Console.CancelKeyPress += OnCancel;
    }

    private bool OnSignal(uint signal)
    {
        if (signal > 1) return false;
        try { stop.Cancel(); }
        catch (ObjectDisposedException) { return false; }
        return true;
    }

    private void OnCancel(object? sender, ConsoleCancelEventArgs args) => args.Cancel = OnSignal(0);

    public void Dispose()
    {
        if (handler != null) SetConsoleCtrlHandler(handler, false);
        else Console.CancelKeyPress -= OnCancel;
    }
}
