# Testing Requirements (Snippets)

## TEST-REPO

### TEST-REPO-001

Validate aliases, manager arguments, JSON/text parsing, scoped IDs, availability, simulated platform dispatch, direct/aggregate install selection, failure behavior and existing ProgramsList dispatch with mocked mutations.

**Acceptance Criteria:**
- [x] RepoManagers.Tests.ps1 succeeds with all its asserted manager and platform cases. (evidence: docs/receipts/snippets-yay-mise/repo-managers.json)
- [x] RepoInstall.Tests.ps1 reports 27 passed, 0 failed and 0 skipped, with explicit search/mutation counts. (evidence: docs/receipts/snippets-yay-mise/install-green.json)
- [x] ProgramsList.Tests.ps1 passes its real repos dispatcher and existing provider regressions. (evidence: docs/receipts/snippets-yay-mise/programs-list.json)
- [x] Independent final review agrees with zero FAIL/UNKNOWN and both accuracy/completeness at least 98 percent. (evidence: docs/receipts/hv/20261006T221500Z-snippets-yay-mise-green.verdict.md)
