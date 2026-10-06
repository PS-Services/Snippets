# Functional Requirements (Snippets)

## FR-MCP-ACKRECOVERY-001 FR-MCP-ACKRECOVERY-001

Placeholder requirement backfilled for TODO link FR-MCP-ACKRECOVERY-001.
Scope: layer-1+

## FR-REPO-001 Yay and mise package manager support

Provide yy for installed yay on Linux and ms for installed mise on supported platforms through the unified repository interface, including documented commands and aggregate repos participation.
Scope: layer-1+
**Acceptance Criteria:**
- [x] Yay supports search, list, install, uninstall, update, upgrade and show without wrapping yay in sudo. (evidence: tests/RepoManagers.Tests.ps1; SnippetsManager.psm1 YayManager)
- [x] Mise supports the documented operations, versioned and backend-qualified IDs, installed version inventories, and global installation through mise use --global. (evidence: tests/RepoManagers.Tests.ps1; SnippetsManager.psm1 MiseManager)
- [x] Aliases and repos include only available managers; yay is Linux-only and mise participates on Linux, macOS and Windows. (evidence: tests/RepoManagers.Tests.ps1; README.md; docs/index.md)
- [x] Literal yy list -Raw and ms list -Raw parse native installed inventories on this Linux host. (evidence: docs/receipts/snippets-yay-mise/native-list.json)

## FR-REPO-002 Install one eligible repository search result

The documented search -Install shortcut installs the first eligible result through its selected manager, applies Exact filtering before mutation, and prevents installs on failed, empty or unmatched searches.
Scope: layer-1+
**Acceptance Criteria:**
- [x] Direct search shortcuts select the first eligible result, preserve mise Global and extra options, and retain pacman elevation. (evidence: tests/RepoInstall.Tests.ps1)
- [x] Aggregate repos search defers per-manager installation and performs exactly one selected install. (evidence: tests/RepoInstall.Tests.ps1)
- [x] Failed, empty and exact no-match searches cause zero installations; search and installation diagnostics remain visible. (evidence: tests/RepoInstall.Tests.ps1)
- [x] The selected WinGet instance preserves interactive/source/version options and Scoop preserves configured bucket/version; displayed suggestions stay unchanged. (evidence: tests/RepoInstall.Tests.ps1)
