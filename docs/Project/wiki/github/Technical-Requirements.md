# Technical Requirements (Snippets)

## TR-MCP-ACKRECOVERY-001

**TR-MCP-ACKRECOVERY-001** - Placeholder requirement backfilled for TODO link TR-MCP-ACKRECOVERY-001.
**Status:** pending
Scope: layer-1+

## TR-REPO-ADAPTER-001

**Reuse package manager adapters for discovery and installation** - Implement YayManager over PacmanManager and a MiseManager adapter, register only present executables, parse mise JSON inventories without losing installed versions, and install selected ResultItems through manager execution rather than displayed command strings.
**Covered by:** FR: FR-REPO-001, FR-REPO-002; TEST: TEST-REPO-001
**Status:** completed
Scope: layer-1+
**Acceptance Criteria:**
- [x] ParseResults has no installation side effects; Invoke filters and handles failures before InstallResult calls the normal manager install path. (evidence: SnippetsManager.psm1; tests/RepoInstall.Tests.ps1)
- [x] Adapter arguments, elevation and platform availability match the documented mappings. (evidence: SnippetsManager.psm1; tests/RepoManagers.Tests.ps1)
- [x] Changed and relevant PowerShell files parse without errors. (evidence: docs/receipts/snippets-yay-mise/verification.json)
