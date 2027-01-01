namespace Snippets.SizeCatalog;

public sealed record CatalogResult(string DatabasePath, long FileCount, long FolderCount,
    long TotalBytes, long IssueCount, int WorkerCount)
{
    public long TotalLogicalBytes => TotalBytes;
    public long? TotalPhysicalBytes { get; init; }
    public long AddedFiles { get; init; }
    public long UpdatedFiles { get; init; }
    public long DeletedFiles { get; init; }
    public long UnchangedFiles => FileCount - AddedFiles - UpdatedFiles;
}
