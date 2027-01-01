namespace Snippets.SizeCatalog;

// Only the SQLite consumer updates these counters. Never call the host from worker threads.
internal sealed class ScanReporter(Action<ScanProgress> report)
{
    private long files, folders, bytes, issues;
    private long? lastUpdate;

    internal void Observe(Catalog.Entry entry)
    {
        if (entry.Issue != null || entry.Info?.Error != null) issues++;
        if (entry.Directory) folders++;
        else if (entry.Issue == null)
        {
            files++;
            bytes = checked(bytes + entry.Bytes);
        }

        var now = Environment.TickCount64;
        if (lastUpdate.HasValue && now - lastUpdate.Value < 250) return;
        lastUpdate = now;
        report(new("Scanning", files, folders, bytes, issues, entry.Path));
    }

    internal void Phase(string phase) => report(new(phase, files, folders, bytes, issues, null));
}
