2026-10-06T22:07:33.3208021Z - Independent hostile plan review

The amended F1 repair plan is approved for red-test preparation only. OverallVerdict: AGREE. Six planning checks PASS; zero planning FAIL; zero planning UNKNOWN. Accuracy 99 percent, completeness 98 percent. These scores assess this plan review, not a claim that the package-manager feature is complete.

The existing product failure F1 remains open. The prior independent mocked reproduction showed yy search node -Install -Raw attempting to execute -S and ms search node -Install -Raw attempting bare install. Source remains unchanged at SHA256 F85597BE310EE06D8CCB3CF50323E91C89C3E6D64271C78B104446475A409D85. At the final source check, tests/RepoInstall.Tests.ps1 did not exist. This gate does not claim a fix, green tests, feature completion, native Windows/macOS validation, package installation, or formal tracking completion.

P1, surface A, PASS: the core repair targets the demonstrated cause. PackageManager.ParseResults at SnippetsManager.psm1:205 currently splits the display command and executes this.Install, which is a subcommand. PackageManager.Invoke at :494 passes Install into that parser; its later Exact branch at :505 can install again and does not select an exact result first. The approved plan removes parser installation, obtains raw results when selection is necessary, filters matching ResultItem.ID before choosing, then invokes an installation operation through the selected manager. Install and Exact must be false on that recursive normal-install invocation, so selection is not re-entered. Global, Verbose, OtherParameters, the selected instance, and its existing elevation policy must reach the appropriate installation path. Failed searches retain diagnostics and install nothing, including under Exact. Empty successful searches and no exact match also install nothing.

P2, surfaces A and D, PASS after amendment: selected-ID installation alone would omit meaningful adapter context. Source inspection found WinGet display rows at :987 through :998 encode InteractiveParameter, known version, and the msstore fallback for Unknown versions. Scoop rows at :1033 through :1049 encode version and configured bucket. Ordinary direct-install dispatch has no corresponding WinGet or Scoop AddParameters override, so retaining the instance alone does not apply those policies. I raised this gap before approval. The parent's exact amendment is appended to the request JSONL: shared InstallResult(Item, Global, Verbose, OtherParameters) delegates to the normal install path; WinGet overrides add -i when requested, --version for a known selected version, and -s msstore for Unknown or the configured Store otherwise; Scoop uses selected Name@Version when known and the existing configured -bucket Store. All options are structured arguments, never parsed or evaluated from the displayed command. These overrides apply to selected-result installation and leave ordinary explicit install calls unchanged. This resolves the initial planning gap; it is not evidence of implemented correctness.

The question about version pins has an explicit disposition. Npm, Choco, Nuget, Apt and PSGallery also contain pinned suggestion strings, while the existing ordinary install path is driven by ID. The document at docs/articles/powershell-snippets-repo-like-a-pro.md:47 describes the rows as copyable commands; :51 promises first-result automatic installation and :53 documents interactive behavior. The reviewed repair preserves all existing suggestion formatting and uses ordinary selected-ID semantics for adapters other than the two overrides. I found no documented promise in that source that every shortcut must reuse a displayed version pin, and the shared shortcut already fails before reliable execution. Therefore I do not require unrelated adapter-wide pinning work to repair yy/ms. This is an explicit behavior choice, not an assertion that ID alone is equivalent to every displayed command. A later requirement to pin every selected version would be a separate contract decision. WinGet's source and interactive context and Scoop's bucket are addressed now because dropping them could change the selected repository or interaction behavior. No suggestion-string execution is approved.

P3, surfaces A and D, PASS: aggregate installation has one owner. Invoke-AllLinux at :1793 and Invoke-All at :1880 currently pass Install to each manager, then independently attempt installation again at :1818 and :1905 using firstItem.Repo and the split display command. The approved plan makes AllRepos suppress per-manager installation. Each dispatcher chooses the first eligible ResultItem across the collected manager results, then invokes that item's PackageManager.InstallResult exactly once. Diagnostics and non-ResultItem objects are never installation targets. The chosen instance must carry its context; replacing it with a fresh factory instance would be contrary to this plan. Existing result order governs selection. Existing non-install formatting remains unchanged. Tests must distinguish search calls from mutation calls and assert zero per-manager mutation plus one final selected mutation.

P4, surfaces B and C, PASS: the test plan is requirement-driven and safely bounded. This is class-1 product repair, so requirements and test intent apply even though no completed formal ledger is claimed. The latest user instruction prohibits MCP state work; local review evidence is therefore the authorized persistence method. The functional requirement is the documented first-result shortcut for supported managers, including yy/ms; Exact narrows the eligible result before installation. Technical criteria are correct resolved executable, selected ID, manager context and elevation, one mutation at most, preserved error output, and no display-string execution. The test requirement is an independent mocked call-capture harness which collects all case failures. These statements are acceptance criteria for this slice, not fabricated MCP records.

The approved red-test matrix maps those criteria as follows:
- Direct yy and ms shortcut calls capture a single correct executable invocation, selected ID, and OtherParameters; no bare install/use/-S or manager executable fallback may run.
- Mise Global must use its normal use --global policy; scoped/backend IDs remain intact.
- Exact must select a matching later result rather than the first row; no match installs zero packages. Failed Exact search retains diagnostics and installs zero packages.
- Empty and error search results produce zero mutation. Errors are not silently converted into successful empty selection.
- Aggregate Linux, macOS and Windows fixtures install through one selected manager exactly once, including a global mise case. These are simulations of platform branches, not native OS test claims.
- Pacman uses a mocked sudo route to its known executable fixture; yay/mise do not inherit pacman's elevation. The sudo fixture must reject unrecognized targets.
- WinGet known-version plus Interactive and custom Store, WinGet Unknown/msstore, and Scoop version/bucket are explicitly covered after the amendment. Captured argument tokens must prove the selected context reaches the install operation, while existing suggestion strings remain unchanged.
- Existing RepoManagers and ProgramsList coverage, relevant Programs tests, and syntax validation remain regression gates as applicable. No exit gate may silently omit an applicable failure or report skipped required checks as green.

P5, surface B, PASS: review and workspace boundaries are respected. I executed add-profile first and reloaded after context compaction, reading the skill and all 19 applicable global markdown files completely, excluding add-profile*.md. I read the applicable workspace CLAUDE.md. The referenced hostile-validator skill file is absent; no claim of loading it is made. The latest explicit Snippets-only user direction overrides older MCP obligations in the profile and workspace instructions. I made no MCP calls, no package operations, no product/test edits, and no tracking or done-state changes. Review artifacts are native PowerShell object serialization in the requested local prefix. No Python or other shell was used. The wider pre-existing dirty tree is not attributed wholesale to yay/mise.

P6, surface D, PASS: phase boundaries and blast radius are explicit. The repair touches the shared selection/invocation path and the two aggregate dispatchers, with narrow selected-result overrides for WinGet/Scoop. That justifies sudo and representative Windows-adapter regression tests even though the user originally named yay/mise. The sequence remains amended plan approval, correct red tests with retained failing output and independent review, implementation, then green regression review. No implementation was authorized by this plan verdict alone before the requested red gate. No MCP ledger, unrelated repo, service, plugin, deployment or updater work is part of this plan. Parent should show F1 as unresolved until the later green review proves the repair.

All current planning FAIL and UNKNOWN findings: none after the explicit amendment. Historical planning concern: dropping WinGet/Scoop context, resolved in the plan and still requiring tests. Current product FAIL: F1 remains open as described above. No unknown runtime behavior is relabeled as verified; this gate evaluates readiness to write tests and deliberately makes no runtime completion claim.

Accuracy 99 percent: cause, shared call order, adapter differences, documentation and unchanged source hash were checked directly. Implementation outcome cannot be established by a plan. Completeness 98 percent: all applicable A-D planning surfaces and the concrete risk matrix are addressed; red-test correctness and green implementation remain future gates. The threshold is not used to declare the product complete.

Reviewer receipt corrections: one commentary message stamped 22:06 UTC was actually emitted at 22:05:06 UTC; the source transcript timestamp is authoritative. A first attempt to locate current commentary filtered the wrong metadata field, then a diagnostic timestamp comparison mixed local and UTC DateTime values and displayed earlier messages. These were reviewer receipt-query mistakes, not product findings. Final stream extraction uses serialized string timestamps with an ordinal cutoff and retains the current review's entire message/tool stream. Neither diagnostic changed product state.

Reviewer: /root/hv_permission_retry, Codex, inherited gpt-6-astra, xhigh. Local-only review: no MCP sessionId or turn requestId exists for this gate by explicit user direction. The full verdict, request and response stream must be present and the stream finalized before this review is treated as complete. The finalization event records exact verdict hash and length and JSONL validation.

Request: /home/sharpninja/.config/powershell/Snippets/docs/receipts/hv/20261006T220100Z-snippets-install-repair-plan.request.jsonl
Response: /home/sharpninja/.config/powershell/Snippets/docs/receipts/hv/20261006T220100Z-snippets-install-repair-plan.response.jsonl
Verdict: /home/sharpninja/.config/powershell/Snippets/docs/receipts/hv/20261006T220100Z-snippets-install-repair-plan.verdict.md

=== VERDICT JSON ===
{
  "OverallVerdict": "AGREE",
  "Gate": "Amended F1 repair plan, permission to write red tests only",
  "AccuracyPercent": 99,
  "CompletenessPercent": 98,
  "PassCount": 6,
  "FailCount": 0,
  "UnknownCount": 0,
  "KnownProductFailures": [
    "F1 remains open: shared search-and-install shortcut executes a subcommand instead of the selected manager"
  ],
  "Class": 1,
  "Surfaces": {
    "A": "PASS",
    "B": "PASS",
    "C": "PASS at planning gate",
    "D": "PASS at planning gate"
  },
  "Scope": "Snippets local files only; no MCP or tracking completion",
  "SessionId": null,
  "TurnRequestId": null,
  "RequestPath": "/home/sharpninja/.config/powershell/Snippets/docs/receipts/hv/20261006T220100Z-snippets-install-repair-plan.request.jsonl",
  "ResponsePath": "/home/sharpninja/.config/powershell/Snippets/docs/receipts/hv/20261006T220100Z-snippets-install-repair-plan.response.jsonl",
  "VerdictPath": "/home/sharpninja/.config/powershell/Snippets/docs/receipts/hv/20261006T220100Z-snippets-install-repair-plan.verdict.md",
  "Utc": "2026-10-06T22:07:33.3208021Z"
}