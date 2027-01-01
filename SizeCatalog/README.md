# Snippets.SizeCatalog

The Snippets profile loads `_sizecatalog.ps1`. Use `snippets sizecatalog`, `sizecatalog` or `szc` interchangeably. Run `szc help` to list actions. The viewer is the default action.

```powershell
snippets sizecatalog empty -DatabasePath ./inventory.sqlite
szc scan -Path . -DatabasePath ./inventory.sqlite -WorkerCount 8
szc refresh -DatabasePath ./inventory.sqlite
szc view ./inventory.sqlite
szc serve work ./inventory.sqlite
```

Scanning can create a new database or populate an empty one. Existing inventories require refresh. Use `szc mcp`, `szc mcp-ui` or `szc attach work` for the corresponding [viewer agent modes](../SizeCatalog.Viewer/README.md). For an MCP client configuration, launch the viewer executable directly so shell profile output cannot interfere with the protocol.

Call `await Snippets.SizeCatalog.Catalog.CreateAsync(new[] { "/data" }, "sizes.sqlite", workerCount: 4);` with non-overlapping directories or pass `Catalog.SystemRoots()` for ready local drives. Supply a new output filename. To replace an existing catalog's roots and inventory in place, use `Catalog.ReplaceRootsAsync`. The replacement commits as one transaction. The scanner records logical bytes per path and skips symbolic links and directory reparse points inside the tree. A directory reparse point cannot serve as a scan root. Inspect Issues for incomplete coverage.

In Snippets, run `New-SizeCatalog -Path .`, `New-SizeCatalog -Drive C -DatabasePath D:\sizes.sqlite -WorkerCount 8`, or `New-SizeCatalog -System`. Query `SELECT Path, TotalBytes FROM Folders ORDER BY TotalBytes DESC LIMIT 20;`. DirectBytes excludes descendants. Files contains Path, FolderId and SizeBytes. Root folders have NULL ParentId.

## Progress and cancellation

Scans and refreshes emit PowerShell progress records with current file and folder counts, logical MiB, scan issues, elapsed time and the current phase. Totals are unknown during discovery. Use `szc scan -Path . -ProgressAction SilentlyContinue` to suppress the display. A successful command returns a single catalog result.

Press Ctrl+C or, in a Windows console, Ctrl+Break to stop a scan. Wait for cleanup to finish. New scans publish a staged file only after success. A refresh or initial scan into an empty catalog rolls back if canceled before commit. An in-progress commit can finish. Terminals that intercept shortcuts may require PowerShell's Stop command instead.

## Refresh an existing database

```powershell
New-SizeCatalog -Path F:\GitHub -DatabasePath D:\inventory.sqlite -WorkerCount 8
New-SizeCatalog -Refresh -DatabasePath D:\inventory.sqlite -WorkerCount 8
```

In C#, call `await Snippets.SizeCatalog.Catalog.RefreshAsync("sizes.sqlite");`. Refresh reuses the original roots. Explicit roots must match. A missing root aborts refresh. A successful refresh upgrades older catalogs in the same SQLite transaction. Schema 3 stores Git worktree status. The scanner checks Git during a scan or refresh, including cataloged ancestors of a partial refresh. The viewer displays this saved snapshot. Use trusted repositories when scanning Git working trees.

The scanner enumerates the roots and stages observations in temporary SQLite tables, so allow space for a working copy. It inserts new paths, updates only changed file rows, and removes missing paths under successfully enumerated parents. A rename counts as deletion and insertion. Failed enumeration retains previous records under that directory. Check Issues for skipped links and read errors. Folder totals are recalculated. AddedFiles, UpdatedFiles, DeletedFiles and UnchangedFiles describe file row changes. A same-length content edit with unchanged metadata cannot be detected.

## Size and ownership columns

Files.LogicalBytes aliases SizeBytes. PhysicalBytes is the filesystem allocation for that path. Folders provides DirectLogicalBytes, TotalLogicalBytes, DirectPhysicalBytes and TotalPhysicalBytes. TotalLogicalBytes and TotalPhysicalBytes are also returned by the cmdlet. Hard links count once per path for logical size and once per file identity in each physical aggregate. Shared extents, filesystem overhead and directory storage are outside these totals. On Linux, the scanner uses the allocated block count when the filesystem reports it. Unavailable allocation yields NULL and an issue. A reported zero represents zero allocated bytes.

Files and Folders include Attributes, AttributeNames, CreatedUtc, ModifiedUtc, OwnerId, OwnerName, GroupId and Permissions. Windows stores owner and group SIDs with a best-effort owner name. Linux uses statx for allocation, numeric IDs and Unix mode bits. Other platforms lack allocation and owner support. Permissions is for Unix modes only.

```sql
SELECT Path, LogicalBytes, PhysicalBytes, OwnerName, AttributeNames, ModifiedUtc
FROM Files ORDER BY PhysicalBytes DESC LIMIT 25;
```

## Build

PowerShell 7.5+ and the .NET 9 or newer SDK are needed for first import. The Snippets module builds its binary cmdlet against the bundled scanner package and restores other dependencies from NuGet.org or the local NuGet cache. C# consumers can install [Snippets.SizeCatalog](https://www.nuget.org/packages/Snippets.SizeCatalog/1.5.2).

The scanner, viewer, and PowerShell module share the release version declared by `ModuleVersion` in `SizeCatalog.psd1`. Development builds of the viewer and cmdlet compile the scanner project directly. When Snippets imports the module, it restores the exact scanner package declared by the manifest. For a new release, update the manifest and pack both projects.

```powershell
dotnet pack SizeCatalog/SizeCatalog.csproj -c Release -o SizeCatalog/packages
dotnet pack SizeCatalog.Viewer/SizeCatalog.Viewer.csproj -c Release -o SizeCatalog.Viewer/packages
```

Run these commands from the Snippets repository root. Keep the resulting scanner package in the local package directory for the Snippets module.
