using Avalonia;
using Avalonia.Headless;

namespace SizeCatalog.Viewer;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--attach", var session]) return AgentHost.Attach(session).GetAwaiter().GetResult();
        var headless = args is ["--mcp"] or ["--mcp", _];
        var graphical = args is ["--mcp-ui"] or ["--mcp-ui", _];
        var listen = args is ["--serve", _] or ["--serve", _, _];
        if (!(headless || graphical || listen) && (args.Length > 1 || args.FirstOrDefault()?.StartsWith("--", StringComparison.Ordinal) == true || args is ["-h"]))
        {
            Console.WriteLine("Usage: sizecatalog-viewer [--mcp | --mcp-ui | --serve NAME] [catalog.sqlite] or sizecatalog-viewer --attach NAME");
            return args is ["--help"] or ["-h"] ? 0 : 2;
        }
        var builder = AppBuilder.Configure<App>();
        builder = headless ? builder.UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            : builder.UsePlatformDetect();
        return builder.WithInterFont().StartWithClassicDesktopLifetime(args);
    }
}
