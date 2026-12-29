# Chrona handoff

## Objective

Bootstrap Chrona as a greenfield Repository Operating System pilot.

## Current state

- ROS 2.0.1 greenfield profile installed on 2026-09-13. The
  `project-administration` profile is deliberately not installed: this
  repository is a contributing repository, not a central reporting hub.
- SDE execution package 1.1.1 installed under `.sde/` on 2026-09-13
  (`npx @echelon-foundry/sde init`). SDE and ROS are independent; neither
  requires the other. Files under `.sde/` are versioned methodology inputs
  and must not be hand-edited -- change them with `sde update`.
- `@echelon-foundry/typescript-wasm-kernel` 0.4.1 was added as the first
  runtime dependency on 2026-09-13. On 2026-10-05 (WI-0010) it was replaced
  by `@echelon-foundry/limen` pinned exactly at 0.7.0 (the same library under
  its new package name), and `verification/kernel-slice/` was adapted to the
  0.7.0 protocol. Limen 0.7.0 has no runtime dependencies; the transitive
  `repository-operating-system` 1.2.1 that 0.4.1 pulled in is gone. On
  2026-10-06 (WI-0015) Limen moved to 0.7.1 and Forma to 0.4.1, the
  `echelon-current` registry selections.
- Project charter is a draft.
- No first vertical slice, evidence record, hypothesis, or experiment has been
  accepted.
- The operating system is under evaluation.

## Validation

Run:

```bash
./ros registry check
./ros validate
npx @echelon-foundry/sde verify
```

All three passed locally on 2026-09-13. `./ros validate` enforces work-item
attribution, so a meaningful change with no active or completed work item
fails it; see the Work Protocol section of `AGENTS.md`.

CI runs the first two automatically via `.github/workflows/ros-validation.yml`
on every push and pull request. Those runs failed from repository creation
until 2026-09-14 because GitHub never dispatched a runner; an owner settings
change fixed it, and both branches have been green since
`a117b1796ee31c890bbde0fd7b2fb00e7156e7e3`. See `.ros/work/items/WI-0003.md`
for the diagnosis, the evidence, and one unexercised watch item.

## Time domain (2026-10-07)

- Requirement coverage per section is tracked in
  [`docs/requirements/implementation-gap-analysis.md`](docs/requirements/implementation-gap-analysis.md)
  (`CHX-NNM` ids, baseline and current columns; `GapAnalysisTests` holds the
  counts). 54 tested, 10 partial, 0 missing of 64 (baseline 0 / 7 / 57).
- `src/Chrona.Domain` is the pure time domain: `Diagnostics`, `Time`,
  `Activity`, `Overlap`, `ManualEntry` (WI-0020), `Ledger` (WI-0021),
  `Timer` (WI-0022), `Billing` and `Review` (WI-0023), `Compatibility`
  (WI-0027), the legacy rules R1-R6 (WI-0043), `Reference` (WI-0045),
  `Periods` (WI-0048), `Reports` (WI-0049), `Observations` (WI-0050), and,
  on Arca 0.2.0, `Organization` and `Storage` (WI-0028): the configured data
  location, Chrona's namespace, per-organization folders and repositories,
  the organization manifest and the public-production refusal, tested
  against Arca's in-memory provider (which passes Arca's conformance suite);
  `ActivityRecord` and `Persistence` (WI-0051): activities as partitioned
  Arca records, one command per commit under revision checks, integrity on
  load, and manual edits held for review.
  35 of the 44 section-43 scenarios are tested.
- The product UI (`web/index.html`, DF-CHRONA-2026-0003) runs on Limen and
  Forma in memory: the pure engine `src/Chrona.Engine/App`, the effectful
  `Chrona.Application.Runtime`, identity and store ports with local and
  in-memory implementations. Track (timer and manual entry), Today and More
  (reference data) exist (WI-0046); so do the activity screen (correct,
  remove and restore, split, evidence, history), merge, the day review and
  attestation, the month and the obligations queue (WI-0047), timesheet
  periods (WI-0048) and search, reports, deterministic CSV/JSON export and a
  Folio print document (WI-0049). The kernel
  verification slice moved to `web/kernel-slice.html`.
- Arca 0.2.0 is a Conditor-installed project binding: attested release
  assets in `vendor/nuget` (`arca.lock`), mapped in `NuGet.config`, pinned
  in `Directory.Packages.props`, with the echelon-current 1.7.0 authority in
  `.conditor/`.
- Sign-in (WI-0029, DF-CHRONA-2026-0004): Fides 0.2.0's own client runs in
  `Chrona.Application.Identity`, every browser service it needs a Limen
  request (core Http and Storage, and Chrona's `chrona.host` pack). The
  deployment's document `web/chrona.deployment.json`
  (`docs/deployment-configuration.md`) names the exchange and client id;
  the repository's copy is a local session. Tested against a fake exchange
  and GitHub; the real check waits on a deployment (WI-0052).
- Authorization (WI-0030): `Access` principals, the fifteen capabilities
  and per-organization rosters; the engine checks every command by
  capability (`Update.requirement`). The session's person founds and
  administers the in-memory organization until rosters are stored (WI-0031).
- Storage on GitHub (WI-0032, DF-CHRONA-2026-0005): `Chrona.Application.Store`
  runs Arca's provider (the GitHub adapter through the bridge, tokens from
  Fides) behind the store port: it opens the organization's records after
  sign-in, writes one commit per command conditioned on the repository
  state, reloads and decides again when it moved, and holds records edited
  outside Chrona. A local deployment keeps records in the tab. Tested
  against Arca's in-memory provider; the real check is WI-0052.
- Conflicts and outside edits (WI-0035): Chrona's rules decide a change
  again on what is stored (`Reconcile`); what no longer fits is kept under
  More with what diverged and a stable code, never dropped. The person keeps
  what is stored, redoes theirs on the current version through the usual
  forms, or tries again when the repository only kept moving. Redoing one
  new entry of a change saves its others on their own, decided again on what
  is stored; the parts of a split, a merge or an accepted observation stand
  together, so only the whole change can be set aside. A record of
  theirs edited outside Chrona is reviewed and accepted there, after the
  rules of a recorded activity, and stored as Chrona's next revision.
  Arca WI-0018 asks for namespace-scoped change tokens; until then a
  dedicated data repository avoids needless reloads.
- Offline (WI-0033): every change goes through Arca's offline queue, kept
  write-ahead in this browser's IndexedDB (WI-0059: Arca's LimenQueue over
  Limen's store pack; localStorage, then the page, where it cannot be used)
  and sent in order; signing out with unsent changes asks
  to send, keep (per account) or discard them, per the deployment's
  `sharedDevicePolicy` (WI-0058); a lost connection backs off and
  retries, the queue survives refresh and restart and is sent after the
  records open, and a change the repository moved under is decided again
  and revised or becomes a conflict. A refused change stays in the queue,
  set aside: it survives a reload, is never sent by itself and blocks nothing
  after it, until the person decides it; each time the records open it is
  checked again on what is stored. The person's decision is kept as soon as
  the store takes its turn: one made while a change is being sent is not
  kept if the page closes before GitHub answers, and is then asked again.
  The sync state is shown. Opening the
  records needs GitHub or this browser's read cache (WI-0057): starting
  while GitHub cannot be reached, the records open as GitHub last gave them
  (Arca's `IndexedDbReadCache`, per account and folder), marked "as of";
  changes made there are decided again on GitHub's records before they are
  sent; signing out clears the account's cache unless its unsent work is
  kept under `ask`; "Clear this device" (More) clears the queue and the
  cache for every account. The persisted timer is WI-0055.
- Periods under review (WI-0036): the period settings are the
  organization's `chrona.configuration/periods.json` record; each period's
  submission, approval, rejection and reopening is an immutable
  `chrona.review` record. The period page submits the person's period and
  reopens it with a reason; whoever approves sees other members' waiting
  submissions there and approves or returns them. Time in a submitted or
  closed period is held (`CHRONA.REVIEW.SUBMITTED_PERIOD`) until reopened.
  A submission holds the days it was made for, whatever the period length
  becomes later: the review records decide, not the configuration. No day is
  submitted twice. Submitting a period that is partly submitted submits only
  the days left, one `chrona.review` record for each unbroken run of days
  with time (ids `<id>`, `<id>-2`, ...). The period page then lists each part
  and reopens it by itself; reopening frees only that submission's days.
  Time that reaches GitHub after its period was submitted (from another
  device, or offline) is not stored: it is kept under More as a change not
  stored, and can be tried again once the submission is reopened. An outside
  edit in submitted time is accepted only after reopening. The records'
  format did not change. Submissions stored overlapping by an older Chrona
  are read as they are; each is reopened by itself, and a day is open once
  none holds it. Withdrawing a submission nobody approved needs only the
  access to submit one's own time; reopening approved time needs the access
  to reopen time. Nobody reopens another person's time yet, and the messages
  say so. Steps are ordered by the submission they belong to, not by the
  devices' clocks. The store refuses a submission that leaves out time stored
  on its days (`CHRONA.REVIEW.TIME_LEFT_OUT`), and an approval, return or
  reopening of a submission that is not stored or holds nothing any more: an
  approver whose page is old is told that the person withdrew it or submitted
  it again. Where an older Chrona stored such an approval, the new submission
  can be neither approved nor returned (`CHRONA.REVIEW.STALE_APPROVAL`) until
  the person withdraws it and submits it again. Time an older Chrona left out
  of a submission is listed on the period page as "Not in any submission". A
  period with a month not read shows no totals and is neither submitted nor
  reopened (`CHRONA.REVIEW.PERIOD_NOT_READ`).
- Arca 0.4.1 and Praxis 3.11.0 (WI-0073, through `conditor upgrade
  --current`, echelon-current 1.18.0): writes are conditioned on the
  organization's folder (namespace tokens), so other applications' commits
  in a shared repository no longer force a decide-again; queued changes
  name their account, and sign-out matches by it. Entries from before 0.4.0
  are attributed to the actor they record; any naming no one wait for the
  person (send as theirs, keep, or discard).
- Observation inboxes (WI-0038): producers write `chrona.time-observation`
  version 1 (`src/Chrona.Integration`) to `inbox/<source>/<id>.json` in the
  organization's folder. Each time the records open from GitHub (and from
  "Read the inboxes now" under More), up to 20 files a pass become
  `chrona.candidate` records with an immutable `chrona.receipt`, the file
  removed in the same commit; a payload that is not an observation gets a
  receipt with its reasons and stays. Candidates are reviewed at
  `#/candidates` and accepted (classified, under every ledger rule) or
  rejected with a reason; a decided candidate moves to its decision month.
  A candidate taken for the same work as another ("duplicate") is found under
  "Decided". Its page asks whether it is separate work; only the person's own
  choice there makes it so. It then waits like any other candidate, and no
  time is recorded until it is accepted; time that overlaps is still refused.
  The candidate it was taken for says how many others were.
  The choice is a decision in the candidate's history (`Duplicate`, then
  `Pending` by the person), so the pair is not matched again.
  Work observed across midnight becomes one activity on each day, stored
  together or not at all; the first carries the evidence. Each keeps the
  clock times observed; when midnight cuts a minute, that minute counts on
  the later day, so an entry's length and its clock times differ by less
  than a minute.
  Source policies that auto-accept are WI-0074.
- Reports on stored data (WI-0039): a report reads every month of its range
  from GitHub. Whoever may see the organization's time reports on everyone's
  (`#/reports?people=everyone`, one person with `&person=`, grouped by
  person); other people's months are read on demand, guided by the activity
  index when it is current. `organizations=all` (WI-0075) reads each other
  organization the person belongs to from its own folder, as its roster lets
  them see it, grouped and filtered by organization.
- Telemetry and scenarios (WI-0040): Chrona's only telemetry is the Aegis
  fault event, which records no exception message that could hold what the
  page sent (`Boundary.withheld`); every one of the 44 required scenarios
  has a test named `scenario N: …`, checked by `ScenarioCoverageTests`.
  The production completion gate is `docs/requirements/production-completion-gate.md`
  (checked by `ProductionGateTests`): 21 of 24 items demonstrated; GitHub
  identity on a real deployment (WI-0052), the VoiceOver pass (WI-0068) and
  SDE/Ordo validation (WI-0079) remain.
- Trusted sources (WI-0074): a deployment's `sourcePolicies` accept a
  trusted source's observations as the named member's time, under every
  ordinary rule, in one commit with the candidate and receipt; receipts
  naming a candidate no folder holds are listed under More.
- Reading together (WI-0077): folders, records, histories and read-cache
  writes go out together, at most six at a time, on the bridge's thread
  (`InTurn`); histories are kept per page by path and revision. With Arca
  0.5.0 a refresh keeps its cache partitions in one transaction (`KeepMany`)
  and reads every folder through a pin at the state it observed.
- Derived state (WI-0034): the activity index, an Arca derived index under
  `derived/indexes/activity-months.json` with one entry per activity record,
  is written in the same commit as the records it covers, so it is always
  what Arca's rebuild would make; it lists every month that holds time, and
  a month not read yet is read only when the person goes to it. An
  administrator rebuilds it from the records under More (recovery, and for
  an organization from before it). Every projection the page shows is
  computed from stored records alone, the activity history included: each
  command's audit entry is an immutable `chrona.audit` record written with
  the records it audits (WI-0056).
- Rosters, people and organizations (WI-0031): member records in each
  organization's folder; only the configuration's listed administrators
  set an organization up or administer it first (WI-0053); only members work;
  administrators add people and change their access under More; a
  deployment lists its organizations and a person chooses one. Publication
  staging (ReadyForPublication) and Summa's invoice report
  (InvoicedExternally) are domain transitions; their transport is WI-0061.
- Summa (WI-0037): Summa's Chrona-to-Summa billing contract
  (summa-contracts 0.1.0, echelon-current 1.8.0) is installed by Conditor;
  `src/Chrona.Summa` maps Chrona's published, withdrawn, invoiced and
  adjustment facts onto it, and every golden vector round-trips.
- Summa transport and publication records (WI-0061, DF-CHRONA-2026-0008):
  Summa receives Chrona's time today only as a pasted batch, one canonical
  message per line (DF-SUMMA-2026-0039), and names no automatic feed, so
  Chrona records first and sends through a port. `Chrona.Summa.Outbox`
  records each `BillableTimePublished` and `PublicationWithdrawn` before it
  is sent (`chrona.publication`, `PublicationRecord`), keyed by the
  contract's idempotency key; failed or unanswered sends are retried as the
  same message, refused ones are not sent again, and other content under a
  recorded id is refused. Summa's feedback gets an immutable
  `chrona.summa-feedback` receipt and is applied exactly once, only for a
  publication recorded here (stable codes otherwise, including
  `CHRONA.INTEGRATION.UNSUPPORTED_CONTRACT_VERSION`). `Transport.exchange`
  drives an `Endpoint`; `Transport.Handoff` is the batch Summa reads.
  Loading validates the records; `PublicationRecord.unsourced` reports a
  publication without its source revision. Tested in `SummaTransportTests`
  against a fake Summa endpoint and Arca's in-memory provider, and no real
  end-to-end check against Summa (waits on Summa WI-0036).
- The stored outbox in the application (WI-0089): `Chrona.Application` reads
  the `chrona.publication` and `chrona.summa-feedback` records with the
  records (`StoreReads.readOutbox`, kept in `Opened.Publications`; not in
  the read cache, so nothing is shown or changed from it) and gives the
  engine plain data only (`ModelPorts.PublicationStatus`, `model.Publications`;
  the engine still does not reference `Chrona.Summa`). The engine asks with
  `Effect.Publications (HandedOff ids | FeedbackPasted text)` and hears
  `PublicationAnswered`; `StorePublications.publicationJob` applies Chrona's
  rules (`Transport.Handoff.handedOff`, `Transport.applyFeedback`) to what is
  stored and writes the outbox, the activities the feedback changed, their
  audit entries and the index in one commit conditioned on the records as
  read (the way `InboxPass` writes), refusing, with nothing changed, while
  GitHub is out of reach or the person's own changes wait to be sent.
  Feedback about a month this page has not read reads it first. Obligations
  (`ProjectObligations.summaObligations`): adjustment-required time,
  refused messages, feedback not applied, messages waiting to be handed
  over; More shows the batch and the reasons (`#publications`, read-only).
  `PublicationRecord.unsourced` runs for messages whose performer's month was
  read (`StorePublicationStatus.problems`). Tested in `StorePublicationTests`.
  WI-0090 added the Summa screen (`#/summa`; `UpdateSumma`, `ProjectSumma`,
  `Chrona.Summa.Publishing`): `PublishApproved` stages and publishes the
  approved time offered (approval from `PeriodReview.workflowWithApprovals`,
  the stored steps), `WithdrawPublications` records a withdrawal of a
  corrected publication once, `HandedOff` is asked only after the
  confirmation, `FeedbackPasted` keeps what it cannot apply. Each is one
  commit (`StorePublications`) and needs `PublishBillableTime`. Judging
  publications whose month was not read, an endpoint and the real check are
  WI-0091. Every Summa obligation opens the Summa screen (WI-0089's
  obligation buttons had no handler for their ids until WI-0090).
- Several stopped timers: every stopped timer is held until the person saves
  or discards it, each on its own; none of it counts as recorded time. A
  timer is not sent to other devices: each browser keeps its own. Two devices
  can both time; the second save that overlaps is refused, and that timer
  stays held until the person decides.
  - Where they are kept: `chrona.timer.<organization>.<person>` keeps one
    timer in the format it always had: the active one, or else the last one
    stopped. `chrona.timers.<organization>.<person>` (format 2,
    `TimerRecord.Shelf`) keeps all of them, that one too, with the timers
    whose save is on its way and the ids already saved or discarded. The ids
    are never dropped (about 40 bytes each), so no tab brings one back.
  - Older versions read and change only the first entry. After a rollback the
    other timers are not shown, but they stay in the browser and return with
    the newer version. A timer an older version saved is recognised from its
    record; the month it started in is read for that. Offline, it stays until
    the month can be read. One an older version discarded can come back:
    discard it again.
  - Writing (`UpdateTimerKeeping`): one entry at a time, the next only after
    the browser has answered. Each write first reads the entry. If another
    tab changed it, nothing is written (`TimerFound`) and the timers are
    joined. The only stored copy of a timer is never written over before
    another copy is stored; where that copy is in the other entry, the other
    entry is read again first.
  - A browser that refuses (storage full or blocked): the page names the
    timers it could not keep, asks the person to keep the page open, and
    tries again at the next action. It does not say they are safe.
  - A save GitHub refuses for good (no access, not found, not valid) is kept
    as a change to decide under More: "Try again" or "Set it aside". This
    holds for every change, not only timers. A save with no answer stays
    unsent and is checked before it is sent again.
  - A timer is let go only when GitHub has its time, or the person discards
    it or sets it aside. A saved timer names its activities, so saving it in
    two tabs cannot record it twice. A renewed sign-in of the same person
    leaves the page as it is.
  - `TimerSequenceTests` runs random sequences on two devices and on two
    tabs, some with storage, GitHub and tabs failing.
- Changes are stored as they are made (`StoreKeeping`). The store does one
  job at a time, and a job may wait seconds for GitHub. A change made
  meanwhile is stored at once, after what the queue holds, and sent when its
  own job runs. The queue's format is unchanged.
  - The engine is told which changes the browser holds (`ChangesKept`). Only
    those are counted as waiting to be sent. The page says of the others that
    they are still being saved, or are in this page only, and why.
  - The browser asks before the page is left only while something is not
    stored: the page then holds `#leave-warns`, which the kernel's
    `beforeunload` listener looks for.
  - When the storage is full, each next change tries again with those before
    it. A tab that does not hold the queue still keeps its changes in the page
    only, and says so.
  - A link into another organization waits while a change is in the page only.
  - A try to send counts towards "kept changing" only when GitHub answered.
  - A tab that opens or takes the queue while the storage is full gets
    localStorage from Arca, which does not say that a queue is left in
    IndexedDB. Chrona looks (`StoreUnseen`; reading needs no room), says how
    many changes it cannot open, and never says that all is saved. With room
    again, a reload opens them. Changes kept in localStorage meanwhile and
    not sent move into the queue at the next load that finds it empty. Until
    then the page says that they wait, and that a reload sends them.
  - "Clear this device" looks at what it would delete: changes this page did
    not name, of another tab or organization too, are named and confirmed
    first; another account's are never cleared. A queue that cannot be read
    may be another account's, so then nothing is cleared at all. A queue in
    localStorage is left where it is.
  - A queued change to time was stored before, and is not reported as changed
    elsewhere or made again, when its review steps (without any, its audit
    entries) are stored as sent, and its activities are stored as sent or in
    a later revision (`Reconcile.decide`). A review step keeps the revision,
    so the review state is not compared: someone may have decided since.
    `StoreLandedTests` covers it.
  - A queued approval or return that is decided again reads the time it
    covers first; a page just opened has not (`othersIn`).
  - `StoreKeepingTests` (with random runs of two tabs, more of them with
    `CHRONA_KEEPING_SEEDS`) and `app-kept-changes.spec.js` cover it, and
    `StoreUnseenTests` and `app-unseen-changes.spec.js` the full storage. The browser
    test kills Chromium at random moments (`CHRONA_KILL_ROUNDS` sets how
    often).
- Clocks that are behind: a revision is never timed before the one it
  follows. Older Chrona wrote such records. They are read when the revision is
  2 or more, since the times say when and never how long. A first revision
  changed before it was made, a revision below 1 and negative minutes are
  still damage.
- Time that cannot be read is said to be missing (`UpdateReports.missingTime`):
  above every page, beside the period's submission, in the report, on paper
  and in both exports (a `# incomplete:` line, or an `incomplete` field, only
  then). Records changed outside Chrona and not yet accepted count as missing
  too. The period can still be submitted.
- The device's timer (WI-0055): the active or stopped timer is kept in this
  browser per account (`TimerRecord`), recovered explicitly at startup, and
  keeps working when the records cannot be opened; a timer overlapping time
  recorded elsewhere is an obligation (`CHRONA.TIMER.CONCURRENT_CONFLICT`);
  sign-out treats it as unsent work. Its time keeps the day and clock time of
  the zone it was started in, and so do the parts of a split entry; a zone
  the device does not know is refused by name. A timer started within the
  part of a minute that rounding added to the timer before is moved to that
  timer's end, its minutes unchanged. An overlap of less than a minute with
  the end of an earlier timer is always taken for that rounding, even where
  two devices' timers really ran at once; a minute or more, or any overlap
  with time that was not timed, is refused. A timer that goes on past
  midnight may be placed up to half a minute before it began, and is then
  still refused right after another timer: its time stays held.
- Quick entry (WI-0062): recent combinations, the deployment's common
  durations and copying an entry as a draft.
- Browser reliability (WI-0063): a page that comes back catches up (Limen
  lifecycle pack); a newer Chrona deployed since is offered as a reload that
  keeps unsent changes and the timer (build stamped at publish, compared
  with `build/wasm/wwwroot/chrona-build.json`).
- One tab holds the unsent changes (WI-0067, WI-0059): the queue kept in
  this browser is opened through Arca's `LimenQueue.own` (a Web Lock
  through Limen's coordination pack; the queue in IndexedDB through the
  store pack, registered as `storeCapability({ namespace: "chrona" })`).
  Another tab says so, sends its own changes from the page, and can take
  the queue over at once ("Use this tab instead", `LimenQueue.takeOver`);
  the tab that lost it hands what it kept over and never sends it. When
  the holder closes, the other tab holds the queue once the person returns
  to it. Without Web Locks, each tab keeps its changes in its page. The
  first load moves an older localStorage queue into IndexedDB and says so
  (an interrupted move finishes without sending twice; one that cannot be
  read is left as it is). The iPhone and iPad manual passes of this stay
  with the user.
- The GitHub API fake (WI-0069): `tests/browser/github-fake.js` is a pure
  `respond(state, request)` over the endpoints Arca's GitHub provider uses,
  served to every tab of a browser context by one Playwright route.
  `app-github.spec.js` stores records on it, and `app-github-offline.spec.js`
  runs the two-tab queue and the read cache in Chromium (shared fixtures in
  `github-app.js`).
- Accessibility and mobile end to end (WI-0064): scenarios 42-44 in a real
  browser, focus kept on the timer control that replaced the pressed one
  (`chrona.host` focus), reflow at 320 CSS pixels, reduced motion, the week's
  totals and a sync problem on a phone. The iPhone VoiceOver pass needs a
  person (`docs/accessibility-voiceover-checklist.md`, WI-0068).
- Visual regression (WI-0054): every screen, light and dark, desktop and
  phone, against baselines rendered by the pinned Chromium on CI
  (`playwright.visual.config.js`, `tests/visual/`); each screen reviewed
  against the legacy captures in `docs/legacy/visual-comparison.md`.
- Deep links (WI-0071, DF-CHRONA-2026-0007, requirement section 46):
  Chrona's places and their canonical fragment addresses are a typed codec
  (`src/Chrona.Engine/App/Places.fs`, `PlaceAddresses.fs`) over Limen's URL-state semantics,
  `EchelonFoundry.Limen.Routing` 0.9.0 installed by Conditor (WI-0072; the
  interim copy is gone); the route inventory `.echelon/routes.json` is
  validated against Limen's `contract/routes.schema.json` and rendered from
  the table
  (`CHRONA_WRITE_ROUTES=1 dotnet test --filter PlacesTests` rewrites it).
  The engine adopts every address (`Update.settle`, after every message):
  opening one never pushes, going somewhere pushes, refining a view replaces;
  not-found and not-permitted pages; "Copy link"; the return target kept in
  the tab across the GitHub round trip (`chrona.returnTo`, read once). The
  Pages site root keeps the fragment (`forward.js`), and CI opens deep links
  cold against the assembled site and, after each deploy, the live one
  (`playwright.pages.config.js`). The week (`#/week/…`), the timesheet period
  (`#/periods/…`) and the projects (`#/projects`, `#/projects/<id>`) are
  places of their own; where a deployment serves several organizations,
  every address names the one worked in (`?org=`), and a link into another
  switches to it; candidate review comes with WI-0038.
- Not built: the iPhone VoiceOver pass (WI-0068),
  the Summa endpoint and real check (WI-0091), submission and approval screens (need actors and
  authorization, WI-0030 after Fides), and reports over stored data across
  people and organizations (WI-0039).
- The legacy `time-tracking-application` is reconstructed, not migrated
  (DF-CHRONA-2026-0001, DF-CHRONA-2026-0002): its look and feel is inventoried
  in `docs/legacy/` and expressed as the Chrona Forma brand (`brand/`), its
  rules are reconciled against `Chrona.Domain` (gaps R1-R6: WI-0043), and its
  data repository holds only demo records, so nothing is migrated.

## Next action (time domain)

The iPhone VoiceOver pass, by a person (WI-0068); judging publications whose source month was not read, a Summa endpoint once Summa chooses one, and the real end-to-end check once Summa is deployed (WI-0091);
the real sign-in and storage check once a deployment exists (WI-0052).

## Unresolved questions

1. What concrete communication problem and user should the first slice serve?
2. What baseline workflow will be used for comparison?
3. What data, privacy, safety, and accessibility constraints apply?
4. Which outcome would distinguish useful engineering from additional process?

## Next action

Complete `PROJECT-CHARTER.md`, choose the first bounded outcome, and record its
baseline and acceptance criteria in `context/CURRENT-STATE.md`.
