# Chrona's screens against the legacy look

Work item: WI-0054 (CHX-005). This compares each of Chrona's screens with the legacy `time-tracking-application` captures in [`screenshots/`](screenshots/), as inventoried in [`look-and-feel-inventory.md`](look-and-feel-inventory.md). Chrona's screens are the visual baselines in `tests/visual/baselines/`:

- Every screen in light and dark.
- At 1440 and 390 CSS pixels, the widths of the legacy captures.
- Rendered by the pinned Chromium on CI's runner (`playwright.visual.config.js`).

Any change to a screen fails the build until its baseline is replaced on purpose.

## What is kept

All of these come from Forma tokens compiled from `brand/`:

- The warm paper surface (`#e8e4dc`) and the dark green sidebar and tracker.
- The circled-initial navigation marks, and the four sections: Today, Track, Month and More.
- The serif display titles over an uppercase eyebrow.
- Rounded cards.
- The ledger's signature time column, with its dot and rule.
- The mono durations.
- The huge mono elapsed time on the inverse "Timing now" hero.
- The light-on-dark Pause / Stop activity pair.
- The split sign-in page with its dark story panel.
- On a phone, the bottom tab bar replaces the sidebar, as in the legacy mobile captures.

## Screens

| Chrona baseline | Legacy capture | Differences, and why |
|---|---|---|
| `today-*` | [today](screenshots/today-desktop.jpg), [mobile](screenshots/today-mobile.jpg) | Record badges are Forma's text status lozenges, so tone is never carried by colour alone. Day status is Forma's `ef-facts`. "This period" (timesheet totals, WI-0036) is new. The date picker row replaces the arrow pair, so any day can be reached. |
| `track-*`, `timer-*` | [index](screenshots/index-desktop.jpg), [start](screenshots/start-desktop.jpg), [manual entry](screenshots/manual-entry-desktop.jpg) | The shipped legacy app put the timer and manual entry side by side; Chrona keeps that. "Recent" chips (WI-0062) replace the static Quick start grid. The timer title is the activity type, with the project and description beneath it. "Switch activity" is not built. |
| `completion-*` | [stop](screenshots/stop-desktop.jpg), [mobile](screenshots/stop-mobile.jpg) | Same structure: the exact held duration, then the record's details. "Discard this time" asks before it discards. "Save & start another" is not offered; stopping under thirty seconds discards on its own. |
| `month-*` | [month](screenshots/month-desktop.jpg), [mobile](screenshots/month-mobile.jpg) | Metric cards and by-activity totals are kept. The progress target and the daily-rhythm chart are reporting, and are not built. |
| `review-*` | [review](screenshots/review-desktop.jpg), [mobile](screenshots/review-mobile.jpg) | Same checks list and attestation card: each check with its mark, note and status, then the confirmation. |
| `activity-*` | [activity](screenshots/activity-desktop.jpg), plus [correction](screenshots/correction-desktop.jpg), [evidence](screenshots/evidence-desktop.jpg), [split](screenshots/split-desktop.jpg), [remove](screenshots/remove-desktop.jpg), [restore](screenshots/restore-desktop.jpg) | The legacy separate pages are sections of one activity screen: amend, void and restore, split, evidence and history. |
| `more-*` | [more](screenshots/more-desktop.jpg), [settings](screenshots/settings-desktop.jpg) | More holds the session, the people, the reference data, the period settings and the store's state, instead of a link list. In the in-memory session the baselines use, the session's "Unsent changes" fact reads "None" (WI-0059): it read "Kept in this browser by this tab", which was never true of a deployment that stores nothing. Its timesheet period card gains "Time is submitted at the end of each period", "Submitted time is approved" and "Save period settings" (WI-0036). |
| `reports-*` | none | New: reports and export through Folio. The filters gain "Whose time" (WI-0039), shown to someone who may see the organization's time (the baselines' session administers it): "Mine" or "Everyone's", and with everyone's a person to choose; the fields after it move one place along the grid, so the phone layout is about 90 pixels taller. `candidates-desktop-dark` re-rendered 32 pixels one level apart (anti-aliasing) and was put back. The export text names the organizations it covers (`# filter.organizations: …`, WI-0075), one more header line, so the lines after it in the export box move down one; nothing else on the screen changed (all four images differ only inside the export box). |
| `sign-in-*` | [sign-in](screenshots/sign-in-desktop.jpg) | Same split page; sign-in is GitHub through Fides. At phone width the tab bar below it no longer marks Today as the current page (WI-0071): the page's address is now `#/sign-in`, which is none of the four sections, where before the sign-in gate was drawn over Today's address. |
| `week-*`, `period-*` | none | New (WI-0071, CHX-460): the week and the timesheet period as places of their own, in the month's composition (metric cards, a days list linked to each day). The legacy app had neither page. The period gains "Your timesheet": where the person's period stands, with "Submit this period" (WI-0036); whoever approves also sees the submissions waiting for them there. |
| `projects-*`, `project-*` | none | New (WI-0071, CHX-460): the organization's projects, and one project with the person's time on it, linked to its day, week and report. |
| `candidates-*`, `candidate-*`, `more-inbox-*` | none | New (WI-0038, CHX-190, CHX-320): observations other systems filed, rendered against the GitHub fake because they exist only where records are kept on GitHub. The list filters by status and source with chips (the current one in the accent pair); each candidate shows what was observed beside the form that accepts it as the person's time, rejecting below a rule, and its decisions. `more-inbox-*` is More with the "Observation inboxes" card (what the last read found, the files that are not observations with their reasons, "Read the inboxes now") and, because it is signed in as the organization's administrator, the people card: each member's name now has a row of its own there, where the access select had squeezed it to a letter a line. |
| `not-found-*` | none | New (WI-0071, CHX-460): an address that names nothing, Forma's empty state with the way home. The not-permitted page is the same composition. |

Every screen's top bar also has "Copy link" (WI-0071), and the day's ledger a project filter (so `today-*` is taller: about 70 pixels at desktop width, 100 at phone width); the navigation items and record titles are links to their places, styled as the buttons they replaced. The day's navigation also links to its week ("Week"), "This period" to the period's own page, and More's reference data to the projects.

Forma 1.0.1 (echelon-current 1.42.0, WI-0087) re-rendered every screen. The palette, type, sidebar, cards and layout are unchanged: Chrona's brand is compiled by Forma 1.0.1's brand compiler from the same `brand/chrona.brand.json`, under Forma 1.0's `forma-` names. What moved is Forma's own: status lozenges ("Manual entry", "Recorded", and the like) carry Forma 1.0's left rule and slightly wider padding, so rows that hold them shift by a pixel or two, and some screens grow by a few pixels (15 for More at phone width) as wrapped content takes new line breaks. No element lost its styles.

## Remaining gaps

Forma cannot yet express some of the legacy presentation: the dark sidebar, the large radius, the display scale, the inverse hero, the timeline and the filled primary action (G1-G6 in the inventory, filed as WI-0042). Chrona composes these from tokens, and the baselines hold that composition.

## Found while making the baselines

- In the narrow "Add time manually" panel, the side-by-side selects cut off their choices ("Choose an …"). The form grid now drops to one column where two fields do not fit.
- The "Recent" chips on the dark tracker had light text on a light chip, which was unreadable. They now take the tracker's inverse colours.

## Changing a baseline

The baselines are re-rendered by a workflow (DF-CHRONA-2026-0006):

```
npm run visual:rebaseline -- <branch> "<why the screens change>"
```

The command starts the "Re-render the visual baselines" workflow, which you can also start from the Actions tab. The workflow:

1. renders every screen with CI's pinned Chromium and checks the render is stable;
2. commits the images to `visual/rebaseline-<run>`;
3. opens a pull request that lists each changed image;
4. starts the Build workflow on that branch.

The command waits for the run and prints the pull request. It opens the pull request itself when the repository does not let workflows do so.

Review each image against this page, then merge under the usual gate.

A screen that has no baseline yet fails CI. Its first render is uploaded in the failure's `playwright-traces` artifact, under `tests/visual/baselines/`. Running the workflow on the branch proposes it.

`CHRONA_VISUAL_PREVIEW=1 npm run test:visual` renders the screens locally into `test-results/visual-preview/` for a look. That render is compared with nothing, because a local browser and its fonts differ from CI's.
