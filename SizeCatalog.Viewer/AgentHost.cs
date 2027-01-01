using Avalonia.Threading;
using ModelContextProtocol.Server;
using System.IO.Pipes;
using System.Reflection;

namespace SizeCatalog.Viewer;

internal static class AgentHost
{
    private static string PipeName(string name)
    {
        if (name.Length is < 1 or > 40 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            throw new ArgumentException("Use 1–40 letters, digits or hyphens for the session.", nameof(name));
        return "SizeCatalog-" + name;
    }

    internal static async Task<int> Attach(string name)
    {
        var pipe = new NamedPipeClientStream(".", PipeName(name), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await using var clientLifetime = pipe.ConfigureAwait(false);
        await pipe.ConnectAsync(5000).ConfigureAwait(false);
        var send = Task.Run(() => Console.OpenStandardInput().CopyToAsync(pipe));
        var receive = pipe.CopyToAsync(Console.OpenStandardOutput());
        var completed = await Task.WhenAny(send, receive).ConfigureAwait(false);
        await completed.ConfigureAwait(false);
        return 0;
    }

    private static async Task Serve(MainWindow window, Stream input, Stream output, CancellationToken token)
    {
        var tools = new MainWindow.AgentTools(window);
        var options = new McpServerOptions
        {
            ServerInfo = new() { Name = "sizecatalog-viewer", Version = typeof(AgentHost).Assembly.GetName().Version!.ToString(3) },
            ToolCollection = new(),
        };
        foreach (var method in tools.GetType().GetMethods().Where(m => m.IsDefined(typeof(McpServerToolAttribute))))
            options.ToolCollection.Add(McpServerTool.Create(method, tools));
        var server = McpServer.Create(new StreamServerTransport(input, output, "SizeCatalog"), options);
        await using var serverLifetime = server.ConfigureAwait(false);
        await server.RunAsync(token).ConfigureAwait(false);
    }

    internal static async Task Listen(MainWindow window, string? session, CancellationToken token)
    {
        try
        {
            if (session == null)
            {
                await Serve(window, Console.OpenStandardInput(), Console.OpenStandardOutput(), token).ConfigureAwait(false);
                return;
            }
            while (!token.IsCancellationRequested)
            {
                var pipe = new NamedPipeServerStream(PipeName(session), PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await using var listenerLifetime = pipe.ConfigureAwait(false);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                try { await Serve(window, pipe, pipe, token).ConfigureAwait(false); }
                catch (IOException) { /* client disconnected */ }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); Environment.ExitCode = 1; }
        finally
        {
            if (session == null && !token.IsCancellationRequested) Dispatcher.UIThread.Post(window.Close);
        }
    }
}
