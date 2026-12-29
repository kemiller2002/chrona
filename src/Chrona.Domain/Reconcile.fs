/// Deciding a change again after the stored records moved (requirements
/// expansion 12, 21, 23, 26, 34; WI-0035).
///
/// A change is decided on the records as they were read. When the
/// repository has moved by the time it is committed, Chrona's own rules
/// decide it again on what is stored now; a clean Git merge is not proof.
/// What still fits is written, records already stored as asked are not
/// written again, and others' independent changes are kept. What no longer
/// fits is a divergence: never resolved by last-write-wins, never silently
/// dropped, but kept for the person to resolve, with a stable diagnostic.
///
/// Pure.
module Chrona.Domain.Reconcile

open Arca
open Chrona.Domain.Activity
open Chrona.Domain.Diagnostics

/// What no longer fits what is stored. Each case carries the person's
/// version (`mine`) and, where there is one, what is stored now.
type Divergence =
    /// The activity changed elsewhere after this change was decided on an
    /// earlier revision of it (or it is no longer stored as Chrona's).
    | ActivityChanged of mine: Activity * stored: Activity option
    /// The reference item changed elsewhere first.
    | ReferenceChanged of mine: Reference.Item * stored: Reference.Item option
    /// The membership changed elsewhere first.
    | MembershipChanged of mine: Access.Membership * stored: Access.Membership option
    /// The member to remove was already removed.
    | MemberGone of principalId: string
    /// An observation's candidate was decided elsewhere first (WI-0038).
    | CandidateChanged of mine: Observations.Candidate * stored: Observations.Candidate option
    /// The organization's period configuration was changed elsewhere first.
    | PeriodsChanged of mine: Periods.PeriodConfig * stored: Periods.PeriodConfig option
    /// The person's time overlaps time stored since.
    | OverlapsStored of mine: Activity * stored: Activity
    /// The time is in a period submitted since, or one this page had not read:
    /// it is reopened first (14).
    | TimeSubmitted of mine: Activity * held: PeriodReview.PeriodReview
    /// Some of the days submitted here were submitted elsewhere first: no day
    /// is submitted twice.
    | SubmittedAlready of mine: PeriodReview.PeriodReview * held: PeriodReview.PeriodReview
    /// Time stored on the days submitted is not part of the submission: the
    /// person had not seen it.
    | TimeLeftOut of mine: PeriodReview.PeriodReview * left: Activity list
    /// The submission to reopen is not stored, or holds nothing any more; or
    /// the one to approve or return was approved already.
    | SubmissionEnded of mine: PeriodReview.PeriodReview
    /// The submission to withdraw was approved since, and the person may not
    /// reopen approved time.
    | ApprovedSince of mine: PeriodReview.PeriodReview
    /// The repository moved on every attempt; nothing was found wrong.
    | KeptChanging
    /// It was not stored, for this reason, and what is stored does not
    /// contradict it: GitHub refused it, or it could not be sent.
    | StoreRefused of reason: string

/// The divergence's stable diagnostic (26: unresolved semantic merge
/// conflict; overlap and a busy repository keep their own codes).
let diagnostic =
    function
    | ActivityChanged(mine, _) -> SemanticConflict("activity", mine.ActivityId)
    | ReferenceChanged(mine, _) -> SemanticConflict(Reference.kindName mine.Kind, mine.Id)
    | MembershipChanged(mine, _) -> SemanticConflict("member", mine.Principal.PrincipalId)
    | MemberGone principalId -> SemanticConflict("member", principalId)
    | PeriodsChanged _ -> SemanticConflict("configuration", PeriodConfigRecord.Id)
    | CandidateChanged(mine, _) -> SemanticConflict("candidate", mine.CandidateId)
    | OverlapsStored(_, stored) -> OverlapsActivity stored.ActivityId
    | TimeSubmitted(_, held)
    | SubmittedAlready(_, held) -> SubmittedPeriodRestriction held.Period.Start
    | TimeLeftOut(mine, _) -> TimeLeftOutOfSubmission mine.Period.Start
    | SubmissionEnded mine -> SemanticConflict("submission", mine.SubmissionId)
    | ApprovedSince _ -> UnauthorizedCapability(Access.capabilityName Access.ReopenTime)
    | KeptChanging -> StoreKeptChanging
    | StoreRefused reason -> StorageOperationRefused reason

/// Whether `revision` is the next one after what is stored (or the first,
/// when nothing is).
let private follows (stored: int option) (revision: int) =
    match stored with
    | Some current -> revision = current + 1
    | None -> revision = 1

/// Whether a review transition is legal from the state stored (14): a
/// submission from time not submitted, reopened or rejected; an approval or
/// rejection of submitted time; a reopening of reviewed time.
let private legalReview (stored: ReviewState) (mine: ReviewState) =
    match stored, mine with
    | (Unsubmitted | Reopened | Rejected _), Submitted -> true
    | Submitted, (Approved | Rejected _) -> true
    | (Submitted | Approved | Rejected _), Reopened -> true
    | _ -> false

/// A review step leaves the activity's content and revision as they are
/// (WI-0023): it fits what is stored when only the review state differs
/// and the step is legal from the state stored now (WI-0036).
let private reviewOnly (stored: Activity option) (mine: Activity) =
    match stored with
    | Some found -> found.Revision = mine.Revision && { mine with Review = found.Review } = found && legalReview found.Review mine.Review
    | None -> false

/// The change decided again on what is stored: the records still to write,
/// or every divergence found. A record already stored exactly as asked (an
/// earlier attempt landed) needs nothing; one the change made must be the
/// next revision of the stored one; new or changed time must not overlap
/// the time stored for other activities, nor be in time submitted; no day
/// submitted is submitted again, and none with stored time left out; and
/// only a submission stored and holding is approved, returned or reopened,
/// the last by who may.
let private decideAnew (stored: Stored.Stored) (change: StoredChanges.Changed) : Result<StoredChanges.Changed, Divergence list> =
    let activities = stored.Activities.Activities
    let storedActivity (id: string) = activities.TryFind id |> Option.map _.Activity
    let storedReference (item: Reference.Item) = stored.References.TryFind(Stored.referenceKey item) |> Option.map _.Item
    let storedMember (id: string) = stored.Members.TryFind id |> Option.map _.Membership

    let pending = change.Activities |> List.filter (fun mine -> storedActivity mine.ActivityId <> Some mine)
    let references = change.References |> List.filter (fun mine -> storedReference mine <> Some mine)
    let members = change.Members |> List.filter (fun mine -> storedMember mine.Principal.PrincipalId <> Some mine)

    let changedActivities =
        pending
        |> List.filter (fun mine ->
            not (follows (storedActivity mine.ActivityId |> Option.map _.Revision) mine.Revision)
            && not (reviewOnly (storedActivity mine.ActivityId) mine))
        |> List.map (fun mine -> ActivityChanged(mine, storedActivity mine.ActivityId))

    let changedReferences =
        references
        |> List.filter (fun mine -> not (follows (storedReference mine |> Option.map _.Revision) mine.Revision))
        |> List.map (fun mine -> ReferenceChanged(mine, storedReference mine))

    let changedMembers =
        members
        |> List.filter (fun mine -> not (follows (storedMember mine.Principal.PrincipalId |> Option.map _.Revision) mine.Revision))
        |> List.map (fun mine -> MembershipChanged(mine, storedMember mine.Principal.PrincipalId))

    // The configuration is the next revision of the one stored, or was
    // already stored exactly so (an earlier attempt landed).
    let storedPeriods = stored.Periods |> Option.map _.Periods
    let periods = change.Periods |> Option.filter (fun mine -> storedPeriods <> Some mine)

    let changedPeriods =
        periods
        |> Option.filter (fun mine -> not (follows (storedPeriods |> Option.map _.Revision) mine.Revision))
        |> Option.map (fun mine -> PeriodsChanged(mine.Config, storedPeriods |> Option.map _.Config))
        |> Option.toList

    let storedCandidate (id: string) = stored.Candidates.TryFind id |> Option.map _.Candidate
    let candidates = change.Candidates |> List.filter (fun mine -> storedCandidate mine.CandidateId <> Some mine)

    let changedCandidates =
        candidates
        |> List.filter (fun mine -> not (follows (storedCandidate mine.CandidateId |> Option.map _.Revision) mine.Revision))
        |> List.map (fun mine -> CandidateChanged(mine, storedCandidate mine.CandidateId))

    let gone =
        change.Removed |> List.filter (stored.Members.ContainsKey >> not) |> List.map MemberGone

    let mineIds = change.Activities |> List.map _.ActivityId |> Set.ofList

    let others =
        activities
        |> Map.toList
        |> List.map (fun (_, found) -> found.Activity)
        |> List.filter (fun other -> not (mineIds.Contains other.ActivityId) && consumesTime other)

    let overlapping =
        pending
        |> List.filter consumesTime
        |> List.collect (fun mine ->
            Overlap.overlapping others mine
            |> List.choose (fun id -> others |> List.tryFind (fun other -> other.ActivityId = id))
            |> List.map (fun other -> OverlapsStored(mine, other)))

    // A review step already stored (an earlier attempt landed) is not written again.
    let reviews =
        change.Reviews
        |> List.filter (fun review ->
            match ReviewRecord.path review with
            | Ok path -> not (stored.Reviews.ContainsKey(RelativePath.render path))
            | Error _ -> true)

    let storedReviews = Stored.reviews stored

    // Review steps change the review state of time they hold; anything else
    // changes the time itself, whatever it is sent with: a change refused
    // before may come again with the review step made after it.
    let submitted =
        pending
        |> List.filter (fun mine -> not (reviewOnly (storedActivity mine.ActivityId) mine))
        |> List.collect (fun mine ->
            mine :: Option.toList (storedActivity mine.ActivityId)
            |> List.collect (fun activity ->
                let date = activity.Occurrence.LocalDate
                PeriodReview.heldIn storedReviews activity.ActorId { Start = date; Finish = date })
            |> List.distinct
            |> List.map (fun held -> TimeSubmitted(mine, held)))

    let submissions = reviews |> List.filter (fun review -> review.Kind = PeriodReview.Submission)

    let leftOut =
        submissions
        |> List.choose (fun review ->
            let covered = review.Covered |> List.map fst |> Set.ofList

            activities
            |> Map.toList
            |> List.map (fun (_, found) -> found.Activity)
            |> PeriodReview.submittable review.ActorId review.Period
            |> List.filter (fun found -> not (covered.Contains found.ActivityId))
            |> function
                | [] -> None
                | left -> Some(TimeLeftOut(review, left)))

    // An approval, a return or a reopening of a submission that no longer
    // holds, or an approval or a return of one approved already: the step
    // falls as a whole, whatever its time became since.
    let approvedAlready (review: PeriodReview.PeriodReview) =
        (review.Kind = PeriodReview.Approval || review.Kind = PeriodReview.Rejection)
        && storedReviews |> List.exists (fun step -> step.Kind = PeriodReview.Approval && step.SubmissionId = review.SubmissionId)

    let ended =
        reviews
        |> List.filter (fun review ->
            review.Kind <> PeriodReview.Submission
            && (not (PeriodReview.isLive storedReviews review) || approvedAlready review))
        |> List.map SubmissionEnded

    let approvedSince =
        reviews
        |> List.filter (fun review -> review.Kind = PeriodReview.Reopening)
        |> List.filter (fun review ->
            let needed = PeriodReview.reopeningNeeds storedReviews review.ActorId review.Period
            storedMember review.By |> Option.exists (fun found -> not (found.Capabilities.Contains needed)))
        |> List.map ApprovedSince

    let submittedAlready =
        submissions
        |> List.collect (fun review -> PeriodReview.heldIn storedReviews review.ActorId review.Period |> List.map (fun held -> SubmittedAlready(review, held)))

    let diverged =
        changedActivities
        @ changedReferences
        @ changedMembers
        @ changedPeriods
        @ changedCandidates
        @ gone
        @ overlapping
        @ submitted
        @ submittedAlready
        @ leftOut
        @ approvedSince

    match (if ended.IsEmpty then diverged else ended) with
    | [] ->
        Ok
            { change with
                Activities = pending
                Candidates = candidates
                References = references
                Members = members
                Periods = periods
                Reviews = reviews
                // An audit entry already stored (an earlier attempt landed) is not written again.
                Audit =
                    change.Audit
                    |> List.filter (fun audited ->
                        match AuditRecord.path audited with
                        | Ok path -> not (stored.Audit.ContainsKey(RelativePath.render path))
                        | Error _ -> true) }
    | divergences -> Error divergences

/// Whether a change to time was stored before, though its records changed
/// again since. A commit is stored whole, so one record that is never
/// changed and is only this change's tells: its review steps, or without
/// any its audit entries, all there exactly as sent. (An approver's page
/// does not read the audit of other people's time.) Each activity must be
/// there too, in a later revision or as sent. The review state is left out:
/// a review step keeps the revision (WI-0023), so one made since shows only
/// there. The audit alone does not tell: it names revisions, not contents,
/// and two devices may make it alike.
let private storedBefore (stored: Stored.Stored) (change: StoredChanges.Changed) =
    let onlyTime = { change with Activities = []; Audit = []; Reviews = [] } = StoredChanges.nothing

    let audited (mine: AuditRecord.Audited) =
        match AuditRecord.path mine with
        | Ok path -> stored.Audit.TryFind(RelativePath.render path) = Some mine
        | Error _ -> false

    let landed (mine: Activity) =
        match stored.Activities.Activities.TryFind mine.ActivityId with
        | Some found -> found.Activity.Revision > mine.Revision || { mine with Review = found.Activity.Review } = found.Activity
        | None -> false

    let reviews = Stored.reviews stored

    let proven =
        if change.Reviews.IsEmpty then
            not change.Audit.IsEmpty && List.forall audited change.Audit
        else
            change.Reviews |> List.forall (fun mine -> List.contains mine reviews)

    onlyTime && proven && List.forall landed change.Activities

/// The change decided again on what is stored (`decideAnew`); nothing is left
/// to write of one that was stored before.
let decide (stored: Stored.Stored) (change: StoredChanges.Changed) : Result<StoredChanges.Changed, Divergence list> =
    if storedBefore stored change then Ok StoredChanges.nothing else decideAnew stored change
