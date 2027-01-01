# SizeCatalog Viewer

Install the [.NET 10 tool from NuGet.org](https://www.nuget.org/packages/Snippets.SizeCatalog.Viewer/1.5.4).

```powershell
dotnet tool install --global Snippets.SizeCatalog.Viewer --version 1.5.4
```

Use `dotnet tool update --global Snippets.SizeCatalog.Viewer --version 1.5.4` if the tool is already installed. Version 1.5.4 bundles scanner 1.5.4. Run `sizecatalog-viewer [catalog.sqlite]`. With no argument, it opens `SizeCatalog.sqlite` in the current working directory, or offers to create an empty catalog there.

From Snippets, `szc view [catalog.sqlite]` launches the desktop and returns the prompt immediately. MCP commands retain their console connection.

In **New scan**, select an existing catalog as the destination to replace its roots and saved scan results in the same SQLite file. The previous inventory stays available if the scan is canceled or fails before commit. Use **Refresh all** or **Refresh selected** to rescan existing roots without changing which roots the catalog covers.

During a scan or refresh, the status area reports the phase, file and folder counts, logical bytes, issues and current path. The total is unknown during discovery. Cancel disables immediately while outstanding work stops. An interrupted SQLite rollback journal can trigger **Recover copy**. Choose a new filename to open the last committed catalog or an empty catalog if the first scan never committed. The original database and journal remain untouched. Agents can inspect `viewer_status` and call `recover_copy` with a new destination.

## Tree scope and Git status

Right-click a device or folder and choose **Set View Scope** to make it the root. Choose **Restore View Scope** from the scoped grid or its footer to return to all devices. Filters, sorting and marks remain active. Review includes hidden marks. Scope only changes the display. **Refresh all** still covers the catalog roots. MCP provides `set_view_scope` and `restore_view_scope`.

On Windows, right-click a file, folder or drive and choose **Properties** to open its Windows Properties dialog. MCP clients connected to a Windows desktop viewer can call `show_properties` for a visible row.

The scanner saves Git status in SQLite when it scans or refreshes a working tree. A green Git icon means clean. Red indicates changes in that working tree or a cataloged nested one, including ignored linked worktrees. Gray means Git could not verify the status. Hover for details. On Windows, saved Git paths match folder paths regardless of case. Older catalogs display badges after a scan or refresh records their status. Opening and browsing a catalog reads the saved status without running Git. The scanner uses Git from PATH with optional locks disabled. Git may use repository configuration such as clean filters, so scan trusted repositories for Git status. The tree and command icons use Microsoft Fluent System Icons (acc9fdaa) and the Git glyph uses Material Design Icons (57b567a4). Licenses are packaged with the viewer.

## Sorting the tree

Select any column header to sort ascending. Select it again to reverse the direction. The arrow indicates the active order. Sorting applies to siblings at every level and follows newly expanded branches, searches and refreshes. Windows keeps folders above files in either direction and sorts each group independently. Linux sorts folders and files together. Sizes use bytes, and unknown physical sizes stay last within their group. Marks and selection stay with the same rows when sorting.

MCP clients can call `sort_rows` with `column` set to Name, Logical, Physical, Owner, Modified or Attributes and an optional `descending` boolean. Read `sortColumn` and `descending` from `viewer_status`.

## First launch

With no argument and no existing `SizeCatalog.sqlite`, select **Create empty catalog** to initialize the database in the working directory. No files or folders are scanned. Choose **Open existing** to browse or **Cancel** to skip creation. An explicit database argument bypasses this prompt.

## New filesystem scan

Choose **New scan** and select a folder, a mounted drive, or the entire system. System scope uses the scanner's ready local fixed, removable and RAM drives. Choose 1–256 workers and a destination. An open empty catalog is selected by default. If the default file already contains data, the dialog suggests a timestamped filename. An existing directory as destination means SizeCatalog.sqlite inside that directory. Press **Start scan** to populate a new or empty catalog. A canceled scan can leave an empty catalog ready for retry. To update populated catalogs, use the refresh controls.

## Explore

Open a SizeCatalog SQLite file. Click an arrow, double-click a branch or use the left and right arrow keys. Devices come from drive letters, UNC shares or the Unix root. Each catalog root appears under its device. Folder totals include all descendants even during search. Physical totals for devices with multiple catalog roots are left blank because hard links may span roots. A dash also indicates unavailable metadata.

Search combines folder path and file name with AND. Plain text matches anywhere, ignoring case. Patterns containing * or ? match the entire field. For example, enter Documents and *.pdf. Press Enter or Search. Clear restores the unfiltered tree. SQLite applies both filters and finds the folders needed to display matching branches. Select a row to see the full path.

## Refresh

Only refresh trusted catalogs created on this machine. Refresh all scans the original roots. Refresh selected scans one folder subtree or all catalog roots on the selected device, including those hidden by search. It updates the SQLite file, removing records for confirmed deletions. It never modifies scanned files. Confirm the scope before starting. The worker count defaults to four. Cancel requests a rollback before commit. A missing scan root aborts the scan. To reconcile a deleted folder, refresh its parent. Use a full refresh to populate all metadata when upgrading an original version 1.0 catalog.

## Permanent batch deletion

Mark files or folders with the row checkboxes. Marks survive filtering and collapsing. Switching databases clears them. **Review marked** shows exact paths and totals including descendants hidden by filters. Uncheck rows to keep them, then choose **Review remaining**. A marked folder includes everything below it. To keep one child, unmark the folder and mark only the items you want removed. Nested marks are rejected.

The **Blocked** tab lists each failing path, its marked target, the operation, the reason and available sizes. Inaccessible contents have unknown sizes. **Eligible** shows the individual files and folders that passed review. **Parents kept** identifies directories that must remain to hold excluded descendants. Folder figures include descendants. The eligible total sums file lengths once per path. Cataloged physical bytes may differ from the space released, particularly for hard links.

When a blocker prevents full deletion, choose **Review deletable items…** to inspect a separate list, then **Delete eligible items** to permanently remove only those entries. This mode also continues after individual filesystem failures such as sharing violations and reports the failures. Neither mode changes permissions. Changes to the reviewed set before deletion require a fresh review.

**Delete marked** permanently removes the reviewed items from the filesystem without using Trash or the Recycle Bin. The viewer checks live metadata and refuses links, protected roots, changed or unrecorded entries. Refresh older catalogs first. The viewer reconciles affected parent folders after deletion. Cancel also stops or skips reconciliation. Deletions already made are permanent. If you cancel a partial deletion, refresh the affected parent folders to update the catalog. Only operate on trusted local trees that are not being concurrently modified.

## MCP access

Ordinary launch does not start a server. These modes grant control as the user running the viewer, including permanent deletion. Only connect trusted agents. Use SSH with an existing authorized account for remote access. No TCP listener or new credentials are needed. All paths refer to the viewer host.

- `sizecatalog-viewer --mcp [catalog.sqlite]` runs a private headless session over standard input and output.
- `sizecatalog-viewer --mcp-ui [catalog.sqlite]` shows the same session in a desktop window.
- `sizecatalog-viewer --serve work [catalog.sqlite]` opens a desktop window for same-user attachment via a named pipe. Start it from the desktop session. Use `sizecatalog-viewer --attach work` as the MCP stdio command. One client can attach at a time. Closing the desktop window ends the listener.

Example MCP client configuration for an SSH-hosted viewer:

```json
{
  "mcpServers": {
    "sizecatalog": {
      "command": "ssh",
      "args": ["-T", "-o", "BatchMode=yes", "LAB-OMARCHY", "sizecatalog-viewer", "--mcp"]
    }
  }
}
```

Replace `--mcp` with `--attach`, `work` as two arguments to control a shared window. Use **viewer_status** to check readiness and the active database. **list_drives**, **create_empty_catalog**, **open_catalog**, **new_scan**, **refresh**, and **cancel_operation** control the inventory. Poll **viewer_status** until busy is false, check error, and keep the session connected during scans. **search**, **list_rows** and **navigate** filter, page, select and expand. Use exact paths from the results. To replace a catalog's roots with **new_scan**, supply its `database` path and set `replaceRoots` to true.

Use **mark_rows** with paths and marked true or false. **list_rows** with markedOnly true includes hidden marks. **review_marked** returns sizes, targets, blockers, retained parents and a single-use five-minute token only if deletion is available. To review the eligible subset use **review_marked** with `skipBlocked=true`, inspect `eligible`, obtain explicit approval and use the new token with confirmation `DELETE ELIGIBLE`. Check `deletionFailures` for paths skipped during execution. Changes invalidate it. For a full batch, obtain explicit operator approval before calling **delete_marked** with the current token and confirmation string `DELETE MARKED`. This action is permanent. MCP does not display a second desktop approval dialog.

## Development

Run `dotnet run --project Tests -c Release` for the Avalonia headless integration test. Build the tool with `dotnet pack SizeCatalog.Viewer.csproj -c Release -o packages`. The tool build compiles the sibling scanner project and bundles its output. The installed tool includes the scanner and does not require PowerShell.
