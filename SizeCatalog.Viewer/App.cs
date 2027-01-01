using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;

namespace SizeCatalog.Viewer;

public sealed class App : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Styles.Add(new Avalonia.Markup.Xaml.Styling.StyleInclude(new Uri("avares://SizeCatalog.Viewer/"))
        {
            Source = new Uri("avares://SizeCatalog.Viewer/ButtonStates.axaml"),
        });
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = desktop.Args ?? [];
            var listen = args.FirstOrDefault() is "--serve";
            var stdio = args.FirstOrDefault() is "--mcp" or "--mcp-ui";
            var window = new MainWindow(args.ElementAtOrDefault(listen ? 2 : stdio ? 1 : 0));
            desktop.MainWindow = window;
            if (listen || stdio)
            {
                var stop = new CancellationTokenSource();
                window.Opened += (_, _) => _ = Task.Run(() => AgentHost.Listen(window, listen ? args[1] : null, stop.Token));
                window.Closed += (_, _) => stop.Cancel();
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
