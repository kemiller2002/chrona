# Work Queue

| ID | Work | Status | Tags | Priority |
|---|---|---|---|---|
| CHR-REQ-001 | CHR-REQ-001 | complete |  |  |
| FOUNDATIONS-APPLICABILITY | FOUNDATIONS-APPLICABILITY | complete |  |  |
| GH-112 | GH-112 | complete |  |  |
| GH-4 | Prepare Chrona implementation baseline | active | readiness,bootstrap | high |
| ROS-INSTALL-2-0-1 | ROS-INSTALL-2-0-1 | complete |  |  |
| WI-0001 | Install and verify Echelon Foundry toolchain: ROS, SDE, typescript-wasm-kernel | complete | setup,dependencies | high |
| WI-0002 | Record toolchain handoff state: SDE and wasm kernel alongside ROS | complete | governance | medium |
| WI-0003 | GitHub Actions never dispatches a runner: ROS validation workflow fails in ~3s with no job steps | complete | ci,infrastructure | high |
| WI-0004 | Maintain running log of assumptions, findings, and difficulties using the wasm kernel | blocked | wasm-kernel, journal | high |
| WI-0005 | Record wasm kernel assumptions, findings, and difficulties as a ROS research journal | complete | wasm-kernel, journal | high |
| WI-0006 | Kernel verification slice: run the wasm kernel bridge end to end in a real browser | complete | wasm-kernel, verification | high |
| WI-0007 | Upgrade the Limen installation to 0.7.0 (@echelon-foundry/limen) and declare the kernel slice as its boundary | complete |  | medium |
| WI-0008 | Align the declared Limen foundation baseline with the 0.7.0 installation | complete |  | medium |
| WI-0009 | Repin echelon-foundations workflow to praxis a95dbf2 (Limen 0.7.0-aware foundations verifier) | complete |  | medium |
| WI-0010 | Move the kernel slice to @echelon-foundry/limen 0.7.0 exactly and adapt it to the 0.7.0 protocol | complete |  | medium |
| WI-0011 | Upgrade the ROS installation to 3.1.4, the praxis baseline declared in .echelon/foundations.json (ECHELON-FND-PRAXIS-002) | complete |  | medium |
| WI-0012 | Restore Aegis to required in .echelon/foundations.json when the first .NET/F# project is added (DF-CHRONA-FND-2026-0001 trigger 1): reference EchelonFoundry.Aegis.Core 1.0.0, use it at the boundary, add aegis-boundaries.json | complete |  | medium |
| WI-0013 | Restore Forma to required in .echelon/foundations.json when the first interactive product surface is added or the kernel slice is promoted (DF-CHRONA-FND-2026-0001 trigger 2): consume the pinned @echelon-foundry/design-system | complete |  | medium |
| WI-0014 | Restore Folio to required in .echelon/foundations.json when the first time report, printable summary or PDF export is added (DF-CHRONA-FND-2026-0001 trigger 3): consume the pinned @echelon-foundry/print-components | complete |  | medium |
| WI-0015 | Upgrade to Forma 0.4.1 and Limen 0.7.1 | complete | foundations, limen | high |
| WI-0016 | Move Chrona to Praxis 3.7.1 (ROS -> Praxis rename) and Ordo 1.4.0 | complete | praxis, ordo, toolchain | medium |
| WI-0017 | Move chrona to Ordo 1.4.1 | complete | ordo, toolchain | medium |
| WI-0018 | Move chrona to Praxis 3.7.2, Ordo 1.4.2, Visual Engineering 1.0.1 and adopt Conditor | complete |  | medium |
| WI-0019 | Requirement gap analysis: compare every CHRONA-REQUIREMENTS-EXPANSION section against code and tests | complete | requirements,gap-analysis | high |
| WI-0020 | Chrona.Domain: authoritative activity record, separate state dimensions, manual entry and overlap rules (sections 5, 6, 9, 11, 12, 26) | complete | domain,activity,overlap | high |
| WI-0021 | Revision-safe lifecycle: amend, void, restore, split and merge with lineage and audit provenance (sections 12, 13, 21, 25) | complete | domain,lifecycle,audit | high |
| WI-0022 | Timer state machine: one active timer, pause/resume, persisted segments, cross-midnight split, long-running review (section 10) | complete | domain,timer | high |
| WI-0023 | Billing projection, review lifecycle, attestation and Summa publication eligibility (sections 7, 8, 14, 16, 17) | complete | domain,billing,approval | high |
| WI-0024 | Move chrona to Ordo 1.5.0 via echelon-current 1.2.0 (conditor upgrade --current) | complete |  | medium |
| WI-0025 | Capture the remaining Chrona requirements as dependency-ordered backlog slices; add CHX-DATALOC-001 and record the 2026-10-08 decisions | complete | planning, requirements | high |
| WI-0026 | Chrona 01: look-and-feel inventory of the legacy time-tracking-application (screens, layout, styles, interactions) | complete | chrona, order:01, legacy, ui, inventory | high |
| WI-0027 | Chrona 02: decide reconstruction versus migration, record legacy data status and rewrite the charter for the time-tracking product (CHX-011, CHX-012, CHX-300, CHX-310) | complete | chrona, order:02, legacy, decision | high |
| WI-0028 | Chrona 03: configurable data location and Chrona-owned namespace with organization manifests (CHX-DATALOC-001, CHX-024..027) | complete | chrona, order:03, data-location, depends:arca | high |
| WI-0029 | Chrona 04: GitHub sign-in through Fides and token safety (CHX-022, CHX-023) | complete | chrona, order:04, auth, depends:fides, depends:arca | high |
| WI-0030 | Chrona 05: actors, membership and capability-based authorization (CHX-030, CHX-260 remainder) | complete | chrona, order:05, authorization | high |
| WI-0031 | Chrona 06: reference data on Arca - authoritative reference records, their storage and administration across devices (CHX-040 remainder, CHX-063 remainder) | complete | chrona, order:06, reference-data | high |
| WI-0032 | Chrona 07: authoritative storage on Arca - partitioned layout, repository concurrency, integrity and manual edits (CHX-021, CHX-210, CHX-220, CHX-380, CHX-390, CHX-410, CHX-240 remainder, CHX-050 persistence) | complete | chrona, order:07, storage, depends:arca | high |
| WI-0033 | Chrona 08: offline change queue - Arca's offline queue on browser storage behind the store port, sync state and reconnect reconciliation (CHX-021, CHX-230, CHX-200 remainders) | complete | chrona, order:08, offline, depends:arca | high |
| WI-0034 | Chrona 09: rebuildable derived state - indexes, totals, approval and publication projections (CHX-400) | complete | chrona, order:09, derived-state | medium |
| WI-0035 | Chrona 10: conflict resolution and review of outside edits in the application (CHX-260, CHX-410, CHX-320 remainders) | complete | chrona, order:10, ui, limen, forma | high |
| WI-0036 | Chrona 11: timesheet periods on Arca - persisted period configuration, closed periods and their effect on submission and approval (CHX-150 remainder) | complete | chrona, order:11, periods | medium |
| WI-0037 | Chrona 12: consume Summa's Chrona-to-Summa billing contract through Conditor and map Chrona onto it (CHX-170, CHX-450 remainders) | complete | chrona, order:12, integration, summa, contracts, depends:summa | high |
| WI-0038 | Chrona 13: observation inboxes on Arca - reading producer inboxes, durable candidates and receipts, startup reconciliation (CHX-190 remainder, CHX-200, CHX-120 import path remainder, CHX-250 import audit remainder) | complete | chrona, order:13, observations | medium |
| WI-0039 | Chrona 14: search, reporting and export on stored data - rebuildable search indexes and reports across people and organizations (CHX-270, CHX-280, CHX-290 remainders) | complete | chrona, order:14, reporting, folio | medium |
| WI-0040 | Chrona 15: telemetry privacy, remaining scenario tests and the production completion gate (CHX-420, CHX-430, CHX-440, CHX-001, CHX-002, CHX-004 remainders) | complete | chrona, order:15, quality, gate | medium |
| WI-0041 | Stop the Chromium install from hanging the browser-suite CI (unbounded apt-get update in playwright install --with-deps) | complete | ci, playwright, reliability | high |
| WI-0042 | Raise Forma contract gaps G1-G6 from the legacy look-and-feel inventory (sidebar/tab bar, surface radius, display title scale, inverse hero, time-column timeline, filled primary action and control radius) so Chrona's chrona-* composition can retire | blocked | forma, ui, order:10 | medium |
| WI-0043 | Chrona.Domain: close the legacy rule gaps found reconciling DOMAIN-REQUIREMENTS.md (business purpose required, amendments revalidated, contiguous merge, timer nearest-minute and 30-second rule, evidence by record state, attestation statement) (CHX-012, CHX-090, CHX-103, CHX-130, CHX-160) | complete | chrona, domain, legacy, order:02b | high |
| WI-0044 | Chrona: import legacy time-tracking-application records on Arca if production records appear (CHX-300 remainder) | captured | chrona, legacy, migration, depends:arca | low |
| WI-0045 | Chrona 06a: reference data domain - clients, projects, engagements, activity types and tags with archive semantics, assignment rules, and billing references (CHX-040, CHX-080 remainder, scenario 15), in memory | complete | chrona, order:06a, reference-data, domain | high |
| WI-0046 | Chrona 10a: product UI on Limen/Forma in memory - app shell, Track (timer start/pause/resume/stop and completion), manual entry, Today ledger and reference-data administration, keeping the legacy look and feel (CHX-003, CHX-005, CHX-320, CHX-330 partial, CHX-350, CHX-360) | complete | chrona, ui, limen, forma | high |
| WI-0047 | Chrona 10b: lifecycle and review screens in memory - activity detail (amend, void, restore, split, evidence), merge, day review and attestation, month summary and the obligations queue (CHX-320, CHX-340 partial) | complete | chrona, ui, limen, forma | high |
| WI-0048 | Chrona 11a: timesheet periods in the pure domain - cadences, organization period configuration and period summaries, shown in the app in memory (CHX-150) | complete | chrona, periods, domain | medium |
| WI-0049 | Chrona 14a: search, reports and deterministic export in memory, printable through Folio (CHX-270, CHX-280, CHX-290, CHX-005) | complete | chrona, reporting, folio | medium |
| WI-0050 | Chrona 13a: observation processing in the pure domain - candidates, dispositions (pending, accepted, accepted with changes, rejected, duplicate, needs attention), source auto-accept policy, deduplication and receipts (CHX-190, CHX-120 import path, CHX-250 import audit; scenarios 25-30) | complete | chrona, observations, domain | high |
| WI-0051 | Chrona 07a: activity records on Arca - record codec, partitioned layout, change sets and integrity on load (CHX-220, CHX-390, CHX-410, CHX-050 persistence) | complete |  | medium |
| WI-0052 | Chrona 04b: real end-to-end sign-in against a deployed Fides exchange and GitHub App (CHX-022 remainder) | captured |  | medium |
| WI-0053 | Chrona 05b: bootstrap administrators from the deployment configuration; no first-opener takeover (CHX-030, CHX-027) | complete |  | high |
| WI-0054 | Chrona 16: visual regression against the legacy screens, closing the product UI (CHX-005 look and feel) | complete |  | medium |
| WI-0055 | Chrona 08b: the active timer persisted across refresh and restart, recovered at startup, and concurrent timers across devices as obligations (CHX-101, CHX-102, CHX-105, CHX-260 remainder) | complete |  | high |
| WI-0056 | Chrona 07b: store the audit trail - each command's audit entry as an immutable Arca record, read back with the activities (CHX-250, CHX-400 remainders) | complete |  | high |
| WI-0057 | Chrona 08c: offline start with a read cache (CHX-230 remainder) | complete | chrona, offline, limen, indexeddb | medium |
| WI-0058 | Chrona 08d: shared-device sign-out - unsent changes are never left behind unknowingly (CHX-230, CHX-023 remainders) | complete |  | high |
| WI-0059 | Chrona 08e: move the offline change queue from localStorage to Arca's IndexedDB adapter - one queue owner across tabs, durability mode in sync state, first-run migration (CHX-021, CHX-230, CHX-370; Limen LCP-059, LCP-065, LCP-066, LCP-070, LCP-073) | complete | chrona, offline, limen, indexeddb | medium |
| WI-0060 | Link Chrona's offline items to Limen's IndexedDB requirements (LCP-043..087): refine WI-0057 (read cache), capture WI-0059 (IndexedDB queue) | complete | chrona, limen | medium |
| WI-0061 | Chrona 12b: publication transport and stored publication records - send BillableTimePublished and PublicationWithdrawn to Summa and apply its feedback, durably (CHX-170, CHX-390, CHX-450 remainders) | complete |  | high |
| WI-0062 | Chrona 16a: quick entry - recent combinations, configurable common durations and copying an entry as a draft (CHX-330) | complete |  | medium |
| WI-0063 | Chrona 16b: browser reliability - suspension, shell updates, stale cached shell and intermittent connectivity (CHX-370) | complete |  | medium |
| WI-0064 | Chrona 16c: accessibility and mobile end to end - scenarios 42-44, zoom and reflow, reduced motion, weekly totals and sync problems on a phone (CHX-350, CHX-360) | complete |  | medium |
| WI-0065 | Move Chrona to Arca 0.2.1 through Conditor: the interim fix for the two-tab offline-queue loss (arca WI-0024, DF-ARCA-2026-0009) | complete | chrona, offline, arca, conditor | high |
| WI-0066 | Deploy Chrona to GitHub Pages in local demo mode (no Fides): Pages workflow, Pages deployment configuration, CSP meta, docs | complete |  | medium |
| WI-0067 | Chrona 08f: one tab owns the unsent changes - LocalStorageQueue.own over Limen's coordination pack, hand-off on close (CHX-021, CHX-230, CHX-370) | complete |  | high |
| WI-0068 | Chrona 16e: iPhone VoiceOver pass by a person, recorded against docs/accessibility-voiceover-checklist.md (CHX-350) | captured |  | medium |
| WI-0069 | Chrona 08g: a GitHub API fake for the browser suite, and the Chromium two-tab queue tests (CHX-021, CHX-230, CHX-370) | complete |  | high |
| WI-0070 | Chrona 16f: re-render the visual baselines routinely - a workflow that renders them with CI's pinned Chromium and opens a pull request (CHX-005) | complete |  | high |
| WI-0071 | Chrona 17: deep links - every navigable state in the URL on Limen's URL-state semantics (CHX-460) | complete | chrona, routing, limen | high |
| WI-0072 | Move Chrona to Limen 0.9.0 through Conditor: Limen.Routing from the attested package in place of the interim copy, @echelon-foundry/limen 0.9.0, the route inventory validated against contract/routes.schema.json (CHX-460) | complete | chrona, limen, conditor | high |
| WI-0073 | Move Chrona to Arca 0.4.0 through Conditor: namespace-scoped change tokens for reads, writes and the read cache, and sign-out discard by stable account id (arca WI-0018, arca#33) | complete | chrona, arca, conditor | high |
| WI-0074 | Chrona: observation source policies and receipt integrity - trusted sources a deployment configures to auto-accept, and receipts without their candidate detected (CHX-190, CHX-390 remainders) | complete |  | medium |
| WI-0075 | Chrona: reports and search across a deployment's organizations - one report over every organization the person may see, grouped and filtered by organization (CHX-270, CHX-280 remainders) | complete |  | medium |
| WI-0076 | Measurement: index where Chrona's historical evidence lives and when each Echelon capability was adopted (docs/measurement/baseline-sources.md) | complete |  | medium |
| WI-0077 | Chrona: report refresh latency - reads, histories and read-cache writes run together on the bridge thread (bounded at 6, order kept); histories cached by path and revision | complete |  | high |
| WI-0078 | Measurement: a test that every repository path and commit the baseline-sources index names exists | complete |  | medium |
| WI-0079 | Chrona: SDE/Ordo validation of Chrona's domain lifecycles - production completion gate item (CHX-002, CHX-440 remainders) | complete |  | medium |
| WI-0080 | Chrona: CSV exports neutralize spreadsheet formulas (CSV injection) in every text cell, numbers kept as numbers (CHX-290) | complete |  | high |
| WI-0081 | Chrona: sign-in reads pinned to observed states - the opening's manifests and datasets listing, the activity index at load's state, and one pin per inbox pass | complete |  | medium |
| WI-0082 | Echelon current 1.19.0 to 1.22.0 through Conditor 0.9.0: declare Forma and Folio, Forma 0.4.1 to 0.5.0 to 0.6.1, Folio 0.3.0 to 0.4.0, Ordo 1.5.0 to 1.6.0 to 1.7.0 (one registry set per PR) | complete |  | high |
| WI-0083 | Split oversized Chrona modules to SDE-STRUCT-001 limits | complete | sde, structure | medium |
| WI-0084 | Root-cause the intermittent failure of app-reliability.spec.js 'a hidden page that comes back keeps its timer, and a newer Chrona is offered as a safe reload' | active | browser-tests, timer | medium |
| WI-0085 | Upgrade Aegis 1.0.0 -> 2.0.0 (echelon-current 1.40.0) | complete |  | medium |
| WI-0086 | Retarget Aegis 2.0.1 -> 2.0.2 (detached capture no longer blocks single-threaded WebAssembly hosts) | complete |  | medium |
| WI-0087 | Upgrade to echelon-current 1.42.0 (praxis 3.25.0, ordo 1.20.0, Arca 0.7.0, Forma 1.0.1, Folio 0.4.1, Limen 0.9.1) | complete |  | medium |
| WI-0088 | Upgrade to echelon-current 1.43.0 (Praxis 3.26.0, Arca 0.7.1) | complete |  | medium |
| WI-0089 | Chrona 12c: publication screens and the stored outbox on GitHub - stage, publish, hand off to Summa and paste its feedback in the app; store the chrona.publication and chrona.summa-feedback records through the store port (CHX-170, CHX-390, CHX-450, CHX-340 remainders) | complete |  | high |
| WI-0090 | Chrona 12d: publication screens - stage and publish approved time (Chrona.Summa.Outbox.publish with approvals from the stored period reviews, stored in one commit with the activities), the hand-off screen (copy the batch, confirm it, paste Summa's feedback; Effect Publications and PublicationAnswered already exist), withdraw a publication, judge a publication whose source month was not read, and the Summa endpoint once Summa chooses one and the real end-to-end check once Summa is deployed (Summa WI-0036) (CHX-170, CHX-390, CHX-450, CHX-340 remainders; split from WI-0089) | complete |  | high |
| WI-0091 | Chrona 12e: judge a publication whose source month was not read (read the performer's months of the Summa screen's publications, so PublicationRecord.unsourced judges them), a Summa endpoint once Summa chooses one (another implementation of Transport.Endpoint; nothing recorded changes), and the real end-to-end check once Summa is deployed (Summa WI-0036); split from WI-0090 (CHX-170, CHX-340, CHX-390, CHX-450 remainders) | captured |  | medium |
| WI-0092 | Sign in through the Fides central authority and reach GitHub through its Arca gateway (Fides 0.4.0, DF-FIDES-2026-0020) | complete |  | medium |
| WI-0093 | Test period and billing rules that no test checked | complete |  | medium |
| WI-0094 | Keep refused time held and never show it as saved | complete |  | medium |
| WI-0095 | Keep every held timer until the person saves or discards it | complete |  | medium |
| WI-0096 | Keep submitted time locked, and let work taken for a duplicate count | complete |  | medium |
| WI-0097 | Never lose recorded time to a slow clock or a closed page | complete |  | medium |
| WI-0098 | Never delete unseen changes or repeat a stored review step | complete |  | medium |
