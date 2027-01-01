using System.ComponentModel;
using System.Diagnostics;

namespace Snippets.SizeCatalog;

/// <summary>2027-01-01. Read one Git working tree during catalog capture.</summary>
internal static class GitStatus
{
    internal static async Task<string> ReadAsync(string folder, CancellationToken token)
    {
        try
        {
            return await Dirty(folder, token).ConfigureAwait(false) switch
            {
                true => "Dirty",
                false => "Clean",
                null => "Unknown",
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return "Unknown";
        }
    }

    private static async Task<bool> HasOutput(StreamReader stream, CancellationToken token)
    {
        char[] buffer = new char[4096];
        bool any = false;
        while (await stream.ReadAsync(buffer, token).ConfigureAwait(false) > 0) any = true;
        return any;
    }

    private static async Task<bool?> Dirty(string folder, CancellationToken token)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            ArgumentList = { "--no-optional-locks", "-c", "core.fsmonitor=false", "status", "--porcelain=v1",
                "--untracked-files=normal", "--ignore-submodules=none" },
        };
        foreach (string key in new[] { "GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_COMMON_DIR" })
            start.Environment.Remove(key);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_CEILING_DIRECTORIES"] = Path.GetDirectoryName(folder) ?? "";
        using var process = Process.Start(start) ?? throw new IOException("Git did not start.");
        process.StandardInput.Close();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var data = await Task.WhenAll(HasOutput(process.StandardOutput, limit.Token),
                HasOutput(process.StandardError, limit.Token)).ConfigureAwait(false);
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            if (process.ExitCode != 0) return null;
            if (data[0]) return true;
            return data[1] ? null : false;
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            token.ThrowIfCancellationRequested();
            return null;
        }
    }
}
