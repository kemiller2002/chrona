/// The Summa screen's engine (WI-0090; requirements expansion 17, 34, 39 and
/// 45): which time is offered for publication, how a withdrawal is asked
/// for, the hand-off's confirmation and pasted feedback. Positive and
/// negative: only approved time is offered, approval is the stored period
/// review's, and nothing is asked of the store that the rules refuse.
[<Xunit.Collection("AppEngine")>]
module Chrona.Tests.AppEngineSummaTests

open Xunit
open Chrona.Domain
open Chrona.Domain.Activity
open Chrona.Engine.App
open Chrona.Engine.App.ModelPorts
open Chrona.Engine.App.ModelForms
open Chrona.Engine.App.Model
open Chrona.Engine.App.Update
open Chrona.Engine.App.UpdateDispatch
open Chrona.Tests.AppEngineFixture

let private activities (model: Model) = model.Ledger.Activities |> Map.toList |> List.map snd

let private withActivities (changed: Activity list) (model: Model) =
    { model with
        Ledger =
            { model.Ledger with
                Activities = changed |> List.fold (fun all a -> Map.add a.ActivityId a all) model.Ledger.Activities } }

/// A step of the period review that covers these activities as they are.
let private reviewOf (kind: PeriodReview.ReviewKind) (model: Model) (covered: Activity list) : PeriodReview.PeriodReview =
    { Kind = kind
      ActorId = model.Session.ActorId
      Period = Periods.containing model.PeriodConfig (covered.Head.Occurrence.LocalDate)
      SubmissionId = "SUB-1"
      By = "approver-1"
      At = start
      Covered = covered |> List.map (fun a -> a.ActivityId, a.Revision)
      Note = None }

let private requiring (model: Model) =
    { model with PeriodConfig = { model.PeriodConfig with ApprovalRequired = true } }

/// The three activities, approval required, approved by a stored approval.
let private approved =
    let model = requiring withThree
    let all = activities model |> List.map (fun a -> { a with Review = Approved })

    { withActivities all model with Reviews = [ reviewOf PeriodReview.Approval model all ] }

let private idsOf (found: Activity list) = found |> List.map _.ActivityId |> List.sort

/// What the screen offers to publish, and to withdraw, by activity id.
let private readyOf (model: Model) = itemsOf "summaReady" model |> List.map (field "id") |> List.sort
let private withdrawableOf (model: Model) = itemsOf "summaWithdraw" model |> List.map (field "id") |> List.sort

let private requests (effects: Effect list) =
    effects |> List.choose (function Publications request -> Some request | _ -> None)

/// The store's answer to what was published: the model holds the publication.
let private published (model: Model) =
    let all = activities model |> List.map (fun a -> { a with Publication = Published })
    withActivities all model

// ---- publishing only approved time ------------------------------------------------------

[<Fact>]
let ``recorded billable time is the time offered, and all of it where approval is not required`` () =
    Assert.True(activities withThree |> List.forall (fun a -> a.Billability = Billable), "the manual entries are billable")
    Assert.Equal<string list>(idsOf (activities withThree), readyOf withThree)

[<Fact>]
let ``where approval is required, time that is not approved is not offered and publishing it is refused`` () =
    let model = requiring withThree
    Assert.Empty(readyOf model)
    Assert.StartsWith("3 billable activities are not listed", textOf "summaWaiting" model)

    let next, effects = update (ctxAt start) (ui "publishApproved" "") model
    Assert.Empty(effects)
    Assert.True(next.Summa.Refused)
    Assert.Equal("No approved time is waiting to be published.", next.Summa.Answer)
    Assert.False(flagOf "hasSummaReady" next)
    Assert.True(flagOf "hasSummaWaiting" next)

[<Fact>]
let ``approval is the stored period review's: an activity marked approved without one is not offered`` () =
    let marked = activities (requiring withThree) |> List.map (fun a -> { a with Review = Approved })
    let model = withActivities marked (requiring withThree)
    Assert.Empty(readyOf model)

[<Fact>]
let ``an approval covers the exact revision approved, not a later one`` () =
    let later = approved |> activities |> List.head |> fun a -> { a with Revision = a.Revision + 1 }
    let model = withActivities [ later ] approved
    Assert.Equal<string list>(idsOf (activities approved |> List.filter (fun a -> a.ActivityId <> later.ActivityId)), readyOf model)

[<Fact>]
let ``time that was rejected or reopened after approval is not offered`` () =
    let reopened = activities approved |> List.map (fun a -> { a with Review = Reopened })
    Assert.Empty(readyOf (withActivities reopened approved))

[<Fact>]
let ``approved time is published as one request for exactly the approved activities`` () =
    Assert.Equal<string list>(idsOf (activities approved), readyOf approved)
    Assert.Equal("3 approved activities to publish", textOf "summaReadyTitle" approved)
    Assert.Equal("Publish 3 activities", textOf "summaPublishLabel" approved)

    let next, effects = update (ctxAt start) (ui "publishApproved" "") approved
    Assert.Equal<PublicationRequest list>([ PublishApproved(idsOf (activities approved)) ], requests effects |> List.map (function PublishApproved ids -> PublishApproved(List.sort ids) | other -> other))
    Assert.False(next.Summa.Refused)

[<Fact>]
let ``non-billable, unclassified, voided and already published time is not offered`` () =
    let all = activities approved
    let one, two, three = all[0], all[1], all[2]

    let model =
        withActivities
            [ { one with Billability = NonBillable }
              { two with Record = Voided "Entered twice" }
              { three with Publication = Published } ]
            approved

    Assert.Empty(readyOf model)

[<Fact>]
let ``publishing needs the access to publish billable time, and a refusal changes nothing`` () =
    let roster = approved.Roster
    let actor = approved.Session.ActorId
    let limited = { roster with Members = roster.Members.Add(actor, { roster.Members[actor] with Capabilities = set [ Access.ViewOwnTime ] }) }
    let model = { approved with Roster = limited }

    let next, effects = update (ctxAt start) (ui "publishApproved" "") model
    Assert.Empty(effects)
    Assert.True(flagOf "hasSummaProblems" next)
    Assert.False(flagOf "summaMay" next)
    Assert.True(flagOf "summaMayNot" next)

// ---- withdrawing a publication ---------------------------------------------------------

/// The first activity was published, then voided: Chrona asks for an adjustment.
let private corrected (model: Model) =
    let all = activities (published model)
    let voided = { all.Head with Record = Voided "Entered twice"; Publication = AdjustmentRequired }
    withActivities [ voided ] (published model), voided

[<Fact>]
let ``published time corrected so it is no longer billable can be withdrawn, once`` () =
    let model, voided = corrected approved
    Assert.Equal<string list>([ voided.ActivityId ], withdrawableOf model)
    Assert.True(flagOf "hasSummaWithdraw" model)

    let _, effects = update (ctxAt start) (keyed "withdrawPublication" voided.ActivityId "") model
    Assert.Equal<PublicationRequest list>([ WithdrawPublications [ voided.ActivityId ] ], requests effects)

    // Once recorded, it is no longer offered, and asking again asks nothing.
    let recorded = { model with Publications = { model.Publications with Withdrawing = [ voided.ActivityId ] } }
    Assert.Empty(withdrawableOf recorded)
    let next, effects = update (ctxAt start) (keyed "withdrawPublication" voided.ActivityId "") recorded
    Assert.Empty(effects)
    Assert.True(next.Summa.Refused)

[<Fact>]
let ``time that is still billable as published is not offered for withdrawal, only for publishing again`` () =
    let all = activities (published approved)
    let adjusted = { all.Head with Publication = AdjustmentRequired }
    let model = withActivities [ adjusted ] (published approved)
    Assert.Empty(withdrawableOf model)

    let next, effects = update (ctxAt start) (keyed "withdrawPublication" adjusted.ActivityId "") model
    Assert.Empty(effects)
    Assert.True(next.Summa.Refused)

// ---- the hand-off ----------------------------------------------------------------------

let private waiting =
    { approved with
        Publications = { idlePublications with Known = true; Awaiting = [ "pub-1"; "pub-2" ]; Batch = "{\"a\":1}\n{\"b\":2}" } }

[<Fact>]
let ``the batch is copied as it is, and the copy's answer is said`` () =
    let _, effects = update (ctxAt start) (ui "copyBatch" "") waiting
    Assert.Equal<Effect list>([ CopyText(BatchCopy, "{\"a\":1}\n{\"b\":2}") ], effects)

    let copied, _ = update (ctxAt start) (Copied(BatchCopy, true)) waiting
    Assert.StartsWith("Copied.", copied.Summa.Answer)
    let refused, _ = update (ctxAt start) (Copied(BatchCopy, false)) waiting
    Assert.True(refused.Summa.Refused)
    Assert.StartsWith("This browser did not allow copying.", refused.Summa.Answer)

[<Fact>]
let ``nothing is marked handed over until the person confirms it, and each step moves focus`` () =
    let asking, effects = update (ctxAt start) (ui "handedOver" "") waiting
    Assert.True(asking.Summa.ConfirmingHandoff)
    Assert.True(flagOf "summaConfirming" asking)
    Assert.Equal<Effect list>([ FocusControl "hand-off-confirmed" ], effects)

    let declined, effects = update (ctxAt start) (ui "handedOverCancel" "") asking
    Assert.False(declined.Summa.ConfirmingHandoff)
    Assert.Equal<Effect list>([ FocusControl "hand-off-copy" ], effects)

    let confirmed, effects = update (ctxAt start) (ui "handedOverConfirmed" "") asking
    Assert.False(confirmed.Summa.ConfirmingHandoff)
    Assert.Equal<PublicationRequest list>([ HandedOff [ "pub-1"; "pub-2" ] ], requests effects)

[<Fact>]
let ``confirming without having asked, or with no batch, marks nothing`` () =
    let _, effects = update (ctxAt start) (ui "handedOverConfirmed" "") waiting
    Assert.Empty(effects)

    let empty = { waiting with Publications = { waiting.Publications with Awaiting = []; Batch = "" } }
    let next, effects = update (ctxAt start) (ui "handedOver" "") empty
    Assert.Empty(effects)
    Assert.False(next.Summa.ConfirmingHandoff)
    Assert.True(next.Summa.Refused)

// ---- pasted feedback -------------------------------------------------------------------

[<Fact>]
let ``pasted feedback is sent as pasted, and kept until it was applied`` () =
    let typed, _ = update (ctxAt start) (ui "summaFeedback" "line one\nline two") waiting
    Assert.Equal("line one\nline two", textOf "summaFeedback" typed)

    let sent, effects = update (ctxAt start) (ui "applyFeedback" "") typed
    Assert.Equal<PublicationRequest list>([ FeedbackPasted "line one\nline two" ], requests effects)
    Assert.True(sent.Summa.Applying)

    // Refused: the text stays, to correct.
    let refused, _ = update (ctxAt start) (PublicationAnswered(Error "The time the feedback is about could not be read. Nothing changed.")) sent
    Assert.Equal("line one\nline two", refused.Summa.Feedback)
    Assert.True(refused.Summa.Refused)
    Assert.True(flagOf "summaAnswerRefused" refused)

    // Applied: the text is cleared, and what happened is said.
    let applied, _ = update (ctxAt start) (PublicationAnswered(Ok "0 applied, 2 kept without being applied, with why.")) sent
    Assert.Equal("", applied.Summa.Feedback)
    Assert.True(flagOf "summaAnswerOk" applied)
    Assert.Equal("0 applied, 2 kept without being applied, with why.", applied.Announcement)

[<Fact>]
let ``nothing pasted asks nothing of the store`` () =
    let next, effects = update (ctxAt start) (ui "applyFeedback" "") (fst (update (ctxAt start) (ui "summaFeedback" "  \n ") waiting))
    Assert.Empty(effects)
    Assert.True(next.Summa.Refused)
    Assert.Equal("Paste Summa's feedback first: one message per line.", next.Summa.Answer)

[<Fact>]
let ``a person without the access to publish cannot confirm a hand-off or apply feedback`` () =
    let roster = waiting.Roster
    let actor = waiting.Session.ActorId
    let limited = { roster with Members = roster.Members.Add(actor, { roster.Members[actor] with Capabilities = set [ Access.ViewOwnTime ] }) }
    let model = { waiting with Roster = limited; Summa = { waiting.Summa with ConfirmingHandoff = true; Feedback = "x" } }

    for name in [ "handedOverConfirmed"; "applyFeedback"; "publishApproved" ] do
        let next, effects = update (ctxAt start) (ui name "") model
        Assert.Empty(effects)
        Assert.True(flagOf "hasSummaProblems" next, name)

// ---- where the Summa obligations lead --------------------------------------------------

[<Fact>]
let ``an obligation about Summa opens the Summa screen`` () =
    let model = { waiting with Publications = { waiting.Publications with Refused = [ "pub-3", "pub-3", "closed" ] } }
    let ids = itemsOf "obligations" model |> List.map (field "id")
    Assert.Contains("summa-handoff", ids)
    Assert.Contains("summa-refused", ids)

    for id in [ "summa-handoff"; "summa-refused"; "summa-feedback"; "summa-adjustment" ] do
        let next, _ = update (ctxAt start) (keyed "resolveObligation" id "") model
        Assert.Equal(Places.Summa, next.Place)
        Assert.True(flagOf "screenSumma" next)

[<Fact>]
let ``the Summa screen has its own deep link`` () =
    let next, _ = update (ctxAt start) (LocationMoved "#/summa") waiting
    Assert.Equal(Places.Summa, next.Place)
    Assert.Equal("#/summa", textOf "summaHref" next)
