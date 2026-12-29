/// Every state change of the Chrona application: `update ctx msg model`
/// returns the next model and the effects it wants, as data. Pure: the
/// current instant and fresh ids arrive in `Ctx`.
module Chrona.Engine.App.UpdateDispatch

open System
open Chrona.Domain
open Chrona.Domain.Diagnostics
open Chrona.Domain.Time
open Chrona.Domain.Activity
open Chrona.Engine.App.ModelPorts
open Chrona.Engine.App.ModelForms
open Chrona.Engine.App.Model
open Chrona.Engine.App.Update
open Chrona.Engine.App.UpdateCommands
open Chrona.Engine.App.UpdateHeldTimers
open Chrona.Engine.App.UpdateTimerKeeping
open Chrona.Engine.App.UpdateRecording
open Chrona.Engine.App.UpdateCorrections
open Chrona.Engine.App.UpdateReports
open Chrona.Engine.App.UpdatePlaces
open Chrona.Engine.App.UpdatePeriods
open Chrona.Engine.App.UpdateCandidates
open Chrona.Engine.App.UpdateMembers
open Chrona.Engine.App.UpdateResolving
open Chrona.Engine.App.UpdateEvents
open Chrona.Engine.App.UpdateDeviceTimer
open Chrona.Engine.App.UpdateSession
open Chrona.Engine.App.UpdateSignOut
open Chrona.Engine.App.UpdateRouting

/// What a change was, in a sentence.
let private named (request: StoreRequest) =
    match request.Activities with
    | [] -> "your change"
    | [ activity ] when activity.Revision > 1 -> $"your change to {activity.Classification.Description}"
    | first :: _ as activities -> $"{Format.minutes (activities |> List.sumBy _.Minutes)} of {first.Classification.Description}"

/// Said once when a change comes back not saved: the page said it was saved
/// when the person saved it.
let private notSaved (request: StoreRequest) (conflicts: ConflictCase list) =
    let name = named request
    let what = $"{Char.ToUpperInvariant name[0]}{name.Substring 1} was not saved."

    match conflicts |> List.tryFind (fun case -> case.Id = request.CommitId) |> Option.map _.Divergences with
    | Some divergences when UpdateResolving.retriable divergences -> $"{what} It is kept under More: try it again, or set it aside."
    | _ -> $"{what} It is kept under More for you to decide."

/// With the months the timers just found are judged by.
let private withMonths (model: Model, effects: Effect list) =
    let read, more = readNeeded model
    read, effects @ more

let internal step (ctx: Ctx) (msg: Msg) (model: Model) : Model * Effect list =
    // An announcement is spoken once: a person's next action replaces it;
    // wake-ups and store answers leave it alone.
    let model =
        match msg with
        | Ui _ -> { model with Now = ctx.Now; Announcement = "" }
        | _ -> { model with Now = ctx.Now }

    match msg with
    | Started(page, fragment, query) ->
        // A sign-in callback: the address to return to was kept in this tab.
        let callback = query |> List.exists (fun (name, _) -> name = "state" || name = "code" || name = "error")

        { model with
            Page = page
            Router = { model.Router with Current = Some(PlaceAddresses.ofFragment fragment) }
            Identity = { model.Identity with Callback = query; ReadingReturn = callback } },
        [ DescribeEnvironment; ReadConfiguration ] @ (if callback then [ ReadReturn ] else [])
    | ReturnRead target ->
        // Read once: it is forgotten from the tab at once, and kept only if it
        // is still one of Chrona's places, in canonical form.
        { model with
            Identity =
                { model.Identity with
                    ReturnTo = target |> Option.bind PlaceAddresses.captureReturn
                    ReadingReturn = false } },
        [ KeepReturn None ]
    | ConfigurationRead text -> configurationRead text model
    | IdentityChanged change -> identityChanged change model
    | StoreOpened contents ->
        let opened, effects = storeOpened contents model
        let opened, ticking = tended opened
        let read, more = readNeeded opened
        read, effects @ ticking @ more
    | StoreUnavailable reason ->
        { model with Store = { model.Store with Opening = false; Failure = Some reason } }, []
    | StoreNeedsConfirmation(reason, canConfirm) ->
        { model with Store = { model.Store with Opening = false; Confirmation = Some(reason, canConfirm) } }, []
    | EnvironmentDescribed timeZone ->
        // An unknown zone falls back to UTC, visibly: the More screen says
        // which zone is in use.
        let zone = tryZone timeZone |> Result.toOption |> Option.orElse (tryZone "UTC" |> Result.toOption)

        { model with
            Zone = zone
            PeriodConfig = { model.PeriodConfig with ZoneId = zone |> Option.map _.Id |> Option.defaultValue "UTC" } },
        []
    | EnvironmentUnavailable -> { model with Zone = tryZone "UTC" |> Result.toOption }, []
    // Settled from the new address after this message, like every other.
    | LocationMoved fragment -> { model with Router = { model.Router with Current = Some(PlaceAddresses.ofFragment fragment) } }, []
    | Ticked generation ->
        match model.Timer with
        | Timer.Running _ when generation = model.TickGeneration -> model, [ Wake(generation, TickMs) ]
        | _ -> model, []
    | StoreAnswered(commitId, outcome) ->
        let pending = model.Store.Pending |> List.filter (fun request -> request.CommitId <> commitId)
        let sent = model.Store.Pending |> List.tryFind (fun request -> request.CommitId = commitId)

        // A refused change told again, after a reload, replaces what was said of it.
        let decided = model.Store.Conflicts |> List.filter (fun case -> case.Id <> commitId)

        let store =
            match outcome, sent with
            | Committed, _ ->
                { model.Store with
                    Pending = pending
                    Conflicts = decided
                    Committed = model.Store.Committed + 1
                    Problem = None }
            // Kept for the person to resolve, with what diverged (23, 34).
            | Conflict divergences, Some request ->
                { model.Store with
                    Pending = pending
                    Problem = None
                    Conflicts =
                        decided
                        @ [ { Id = commitId
                              Request = request
                              Divergences = divergences } ] }
            // Refused for good, with nothing to compare it with: kept too.
            | Failed reason, Some request ->
                { model.Store with
                    Pending = pending
                    Problem = None
                    Conflicts =
                        decided
                        @ [ { Id = commitId
                              Request = request
                              Divergences = [ Reconcile.StoreRefused reason ] } ] }
            // Not stored and not refused: on its way still, to be checked
            // before anything is sent again.
            | OutcomeUnknown _, _ -> { model.Store with Problem = Some outcome }
            | problem, None -> { model.Store with Problem = Some problem }

        let announcement =
            match outcome, sent with
            // Said once, not at every check.
            | OutcomeUnknown _, Some request when not (match model.Store.Problem with Some(OutcomeUnknown _) -> true | _ -> false) ->
                $"GitHub did not say whether {named request} was saved. It is kept, and checked before anything is sent again."
            | (Conflict _ | Failed _), Some request when model.QueueRead || model.Store.Kind = InMemory -> notSaved request store.Conflicts
            | _ -> model.Announcement

        { model with Store = store; Announcement = announcement }, []
    | StoreResumed requests ->
        let known = model.Store.Pending |> List.map _.CommitId |> Set.ofList
        let resumed = requests |> List.filter (fun request -> not (known.Contains request.CommitId))
        { model with Store = { model.Store with Pending = model.Store.Pending @ resumed } }, []
    | SyncChanged sync ->
        let announcement =
            match model.Store.Sync.Holder, sync.Holder with
            | HeldElsewhere _, HeldHere -> "This tab now holds your unsent changes and sends them."
            | _ -> model.Announcement

        // What this browser holds is the other tab's to open, and to say.
        let unseen = if sync.Holder = HeldHere then model.Store.Unseen else None
        tended { model with Store = { model.Store with Sync = sync; Unseen = unseen }; Announcement = announcement; QueueRead = true }
    | ChangesUnseen unseen -> { model with Store = { model.Store with Unseen = unseen } }, []
    | ChangesKept(commitIds, problem) ->
        { model with Store = { model.Store with Kept = Set.ofList commitIds; KeepProblem = problem; LeftInPage = model.Store.LeftInPage - Set.ofList commitIds } }, []
    | DeviceCleared(Ok()) ->
        { model with
            Identity = { model.Identity with DeviceClear = None; DeviceNote = None }
            Announcement = "Chrona's data was cleared from this browser." },
        [ SignOut ]
    | DeviceHolds changes ->
        { model with
            Identity = { model.Identity with DeviceClear = Some ConfirmingClear; DeviceLoss = Some changes }
            Announcement = "Nothing was cleared yet: this browser holds unsent changes." },
        []
    | DeviceCleared(Error reason) ->
        { model with Identity = { model.Identity with DeviceClear = None; DeviceNote = Some reason } }, []
    | InboxReconciled status -> { model with Inbox = status }, []
    | PublicationAnswered result -> UpdateSumma.answered result model, []
    | ElsewhereRead read ->
        let read = read |> List.map (fun elsewhere -> elsewhere.OrganizationId, elsewhere) |> Map.ofList

        { model with
            Elsewhere = Map.fold (fun all id elsewhere -> Map.add id elsewhere all) model.Elsewhere read
            ElsewhereReading = model.ElsewhereReading |> List.filter (read.ContainsKey >> not) },
        []
    | UnsentHandedOver commitIds ->
        let handed = Set.ofList commitIds
        let pending, moved = model.Store.Pending |> List.partition (fun request -> not (handed.Contains request.CommitId))

        let announcement =
            if moved.IsEmpty then
                model.Announcement
            else
                "Your unsent changes moved to the other Chrona tab, which now sends them."

        let conflicts = model.Store.Conflicts |> List.filter (fun case -> not (handed.Contains case.Id))
        { model with Store = { model.Store with Pending = pending; Conflicts = conflicts }; Announcement = announcement }, []
    | IndexRebuilt summary -> { model with Store = { model.Store with Index = summary }; Announcement = summary }, []
    | UnsentDiscarded count ->
        // The device's timers go with them (WI-0055).
        { model with
            Store = { model.Store with Pending = []; Conflicts = [] }
            Timer = Timer.Idle
            Stopped = None
            Held = []
            OtherTimers = []
            SavingTimers = []
            Identity = { model.Identity with SignOut = None; SignOutNote = None }
            Announcement = (if count = 1 then "1 unsent change was discarded." else $"{count} unsent changes were discarded.") },
        [ LeaveDevice(DiscardedUnsent, count); SignOut ]
    | UnsentWaiting(count, notice) ->
        // Reading them may have moved them from localStorage (WI-0059).
        let sync = { model.Store.Sync with Notice = notice |> Option.orElse model.Store.Sync.Notice }
        { model with Store = { model.Store with Waiting = count; Sync = sync } }, []
    | BuildKnown build ->
        let model = { model with Shell = { model.Shell with Build = build } }
        model, (if build = Development then [] else [ CheckShell ])
    | PageReturned -> pageReturned model
    // Back online: unsent changes are sent, and records shown from the read
    // cache are read from GitHub again (WI-0057).
    | ConnectionChanged true when not model.Store.Pending.IsEmpty || model.Store.Cached.IsSome -> model, [ SendUnsent ]
    | ConnectionChanged true -> model, []
    // Offline means the browser has no network: what waits is said to wait.
    | ConnectionChanged false -> { model with Store = { model.Store with Sync = { model.Store.Sync with Offline = true } } }, []
    | ShellChecked(Some build) when build <> model.Shell.Build && model.Shell.Build <> Development ->
        let first = model.Shell.Newer.IsNone

        { model with
            Shell = { model.Shell with Newer = Some build }
            Announcement = if first then "A newer Chrona is ready. Reload to use it." else model.Announcement },
        []
    | ShellChecked _ -> model, []
    | TimerLoaded(key, value) -> timerLoaded key value model |> withMonths
    | TimerFound(key, value) -> timerFound key value model |> withMonths
    | TimerReplaced(key, value) -> timerReplaced key value model |> withMonths
    | TimerSaved(key, value, result) -> timerSaved key value result model, []
    | IndexChanged(history, summary) -> { model with Store = { model.Store with History = history; Index = summary } }, []
    | StoreReadFailed reason ->
        { model with
            Store = { model.Store with Reading = []; OthersReading = [] }
            ElsewhereReading = []
            // Read only to judge a kept timer: the person asked for nothing.
            Announcement = if onlyForTimers model then model.Announcement else $"That month could not be read. {reason}" },
        []
    | Copied(ExportCopy, true) -> { model with CopyStatus = "Copied to the clipboard."; Announcement = "Copied to the clipboard." }, []
    | Copied(ExportCopy, false) ->
        let text = "This browser did not allow copying. Select the text and copy it yourself."
        { model with CopyStatus = text; Announcement = text }, []
    // Copied: the link is on the clipboard, so it is not shown to select.
    | Copied(BatchCopy, true) ->
        { model with
            Summa = { model.Summa with Answer = "Copied. Give it to Summa's import, then confirm it was handed over."; Refused = false }
            Announcement = "Batch copied to the clipboard." },
        []
    | Copied(BatchCopy, false) ->
        let text = "This browser did not allow copying. Select the batch and copy it yourself."
        { model with Summa = { model.Summa with Answer = text; Refused = true }; Announcement = text }, []
    | Copied(LinkCopy, true) -> { model with LinkStatus = "Link copied."; LinkText = ""; Announcement = "Link to this view copied." }, []
    | Copied(LinkCopy, false) ->
        let text = "This browser did not allow copying. Select the link below and copy it yourself."
        { model with LinkStatus = text; Announcement = text }, []
    // The skip link moves focus to the page's content; it is not an address.
    | Ui("skipToContent", _, _, _) -> model, [ FocusControl "main" ]
    | Ui("reloadShell", _, _, _) -> reloadShell model
    // Whoever is signed in may wait for the other tab's changes: they are
    // sent with the account that made them, never another's.
    | Ui("takeOverQueue", _, _, _) when model.Store.Sync.Holder = HeldElsewhere false ->
        { model with
            Store = { model.Store with Sync = { model.Store.Sync with Holder = HeldElsewhere true } }
            Announcement = "Taking over the unsent changes from the other tab." },
        [ TakeOverQueue ]
    | Ui("takeOverQueue", _, _, _) -> model, []
    // Unsent changes from an earlier version that name no one: only the
    // person decides whose they are (Arca 0.4.0, ARCA-OFF-007).
    | Ui("sendEarlier", _, _, _) when model.Store.Sync.Earlier > 0 ->
        { model with Earlier = Undecided; Announcement = "Sending the earlier changes as yours." }, [ SendEarlier ]
    | Ui("keepEarlier", _, _, _) -> { model with Earlier = KeptEarlier }, []
    | Ui("discardEarlier", _, _, _) when model.Store.Sync.Earlier > 0 -> { model with Earlier = ConfirmingEarlierDiscard }, []
    | Ui("discardEarlierCancel", _, _, _) -> { model with Earlier = Undecided }, []
    | Ui("discardEarlierConfirmed", _, _, _) when model.Earlier = ConfirmingEarlierDiscard ->
        { model with Earlier = Undecided; Announcement = "Discarding the earlier changes." }, [ DiscardEarlier ]
    | Ui(("sendEarlier" | "discardEarlier" | "discardEarlierConfirmed"), _, _, _) -> model, []
    | Ui(("signIn"
         | "signInRetention"
         | "signOut"
         | "signOutSend"
         | "signOutKeep"
         | "signOutDiscard"
         | "signOutDiscardConfirmed"
         | "signOutCancel"
         | "signOutAnyway"
         | "clearDevice"
         | "clearDeviceConfirmed"
         | "clearDeviceCancel"
         | "retryStore"
         | "chooseOrganization"
         | "confirmAdministrator") as name,
         _,
         value,
         _) ->
        onIdentityEvent name value model
    // Nothing is recorded or shown for anyone until they may work.
    // Starting offline, the device's own timer keeps working (WI-0055).
    | Ui(("pauseTimer" | "resumeTimer" | "stopTimer") as name, key, value, isChecked) when offlineTimer model ->
        onEvent ctx name key value isChecked model
    | Ui _ when not (canWork model) -> model, []
    | Ui(name, key, value, isChecked) -> authorized name key model (fun () -> onEvent ctx name key value isChecked model)

/// Where focus goes after a timer control changed the timer: each control
/// replaces the one pressed (Start gives way to Pause, Pause to Resume, Stop
/// to the completion form), so focus moves to what took its place rather
/// than falling to the document (35, scenario 43).
let internal focusAfter (msg: Msg) (model: Model) (next: Model) =
    match msg with
    | Ui(("startTimer" | "pauseTimer" | "resumeTimer" | "stopTimer"), _, _, _) ->
        // The page that could not open the records has its own timer panel.
        let gate = offlineTimer model

        match model.Timer, next.Timer with
        | Timer.Idle, Timer.Running _ -> Some "pause-timer"
        | Timer.Running _, Timer.Paused _ -> Some(if gate then "offline-resume" else "resume-timer")
        | Timer.Paused _, Timer.Running _ -> Some(if gate then "offline-pause" else "pause-timer")
        | (Timer.Running _ | Timer.Paused _), Timer.Idle when gate -> Some "offline-timer-title"
        // Another tab's timer may take the stopped one's place at once.
        | (Timer.Running _ | Timer.Paused _), _ when (heldTimers next).Length > (heldTimers model).Length -> Some "completion-title"
        | (Timer.Running _ | Timer.Paused _), Timer.Idle -> Some "start-timer"
        | _ -> None
    // A held timer chosen, or stopped from here: its form.
    | Ui(("completeHeld" | "stopOtherTimer"), _, _, _) when next.Stopped.IsSome && next.Stopped <> model.Stopped -> Some "completion-title"
    // Said to be separate: what to decide takes the question's place.
    | Ui("separateWork", _, _, _) when next.Problems.TryFind CandidateForm = None && next.Candidates <> model.Candidates -> Some "candidate-decide-title"
    // One of several submissions reopened: its button is gone.
    | Ui("reopenPeriod", Some _, _, _) when next.Reviews.Length > model.Reviews.Length -> Some "period-review-title"
    // Discarding asks first: the question's answer takes the button's place.
    | Ui("discardHeld", _, _, _) when next.Discarding.IsSome -> Some "confirm-discard"
    | Ui("discardHeldCancel", _, _, _) -> model.Discarding |> Option.map (fun id -> $"discard-{id}")
    // Saved or discarded, its controls are gone: what is still held, or else
    // the timer.
    | Ui(("saveCompletion" | "discardHeldConfirmed"), _, _, _) when (heldTimers next).Length < (heldTimers model).Length ->
        match next.Stopped, next.Timer with
        | Some _, _ -> Some "completion-title"
        | None, Timer.Running _ -> Some "pause-timer"
        | None, Timer.Paused _ -> Some "resume-timer"
        | None, Timer.Idle -> Some "start-timer"
    // Clearing this browser asks first, or again with what it would lose:
    // the answer that changes nothing, which also brings both into view.
    | Ui("clearDevice", _, _, _)
    | DeviceHolds _ when next.Identity.DeviceClear = Some ConfirmingClear && model.Identity.DeviceClear <> next.Identity.DeviceClear ->
        Some "clear-device-keep"
    | Ui("clearDeviceCancel", _, _, _) when model.Identity.DeviceClear = Some ConfirmingClear -> Some "clear-device"
    | Ui("signOut", _, _, _) when next.Identity.SignOut = Some LeavingUnseen -> Some "sign-out-stay"
    | Ui("signOutCancel", _, _, _) when model.Identity.SignOut = Some LeavingUnseen -> Some "sign-out"
    | _ -> None

let update (ctx: Ctx) (msg: Msg) (model: Model) : Model * Effect list =
    let next, effects = step ctx msg model
    let next, routed = settle false next
    let effects = effects @ routed

    let next, ticking = ordered msg model next
    let next, effects = keeping msg model next (effects @ ticking)

    let effects = effects @ (focusAfter msg model next |> Option.map FocusControl |> Option.toList)

    match msg with
    // Signing out waits for the unsent changes it is sending.
    | StoreAnswered _
    | SyncChanged _
    | UnsentHandedOver _ ->
        let after, more = afterSending next
        after, effects @ more
    | _ -> next, effects
