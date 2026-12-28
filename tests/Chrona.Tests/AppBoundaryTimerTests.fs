/// The person's timers at the application's boundary: what the kernel is asked
/// to read and write in this browser's storage, and what is made of each of
/// its answers, another tab's timers and a refusal among them.
[<Xunit.Collection("AppBoundary")>]
module Chrona.Tests.AppBoundaryTimerTests

open System
open System.Text.Json
open System.Text.Json.Nodes
open Xunit
open Chrona.Domain
open Chrona.Engine.App
open Chrona.Engine.App.Model
open Chrona.Application
open Chrona.Tests.AppBoundaryFixture

let private slot = TimerRecord.key AppState.localSession.OrganizationId AppState.localSession.ActorId
let private shelf = TimerRecord.shelfKey AppState.localSession.OrganizationId AppState.localSession.ActorId

let private storageRequests (text: string) =
    effects text |> List.filter (fun e -> e.["kind"].GetValue<string>() = "Storage")

let private storageResult (request: JsonNode) (outcome: string) =
    let id = request.["correlationId"].GetValue<string>()
    $"""{{"kind":"EffectResult","result":{{"kind":"StorageResult","correlationId":"{id}","outcome":{outcome}}}}}"""

/// One browser's localStorage under the application: carries out what each
/// reply asks for, in turn. `between` runs before each request, as another
/// tab may; `full` refuses writes to a key.
type private Tab(env: AppState.Env, aegis, stored: Collections.Generic.Dictionary<string, string>) =
    let mutable state = AppState.initial
    member val Full: string -> bool = (fun _ -> false) with get, set
    member val Between: string -> string -> unit = (fun _ _ -> ()) with get, set
    member _.Model = state.Model.Value

    member this.Send(message: string) =
        let next, text = App.handle aegis env state message
        state <- next
        Assert.False(viewFlag "hasOperationalFault" text)

        for request in effects text do
            if request.["kind"].GetValue<string>() = "Http" then
                this.Send(httpResult (request.["correlationId"].GetValue<string>()) 200 localConfiguration)

        for request in storageRequests text do
            let key, operation = request.["key"].GetValue<string>(), request.["operation"].GetValue<string>()
            this.Between operation key

            let outcome =
                match operation with
                | "get" ->
                    let value = match stored.TryGetValue key with | true, text -> JsonSerializer.Serialize text | _ -> "null"
                    $"""{{"kind":"Success","value":{value}}}"""
                | "set" when this.Full key -> """{"kind":"Failure","reason":"quota-exceeded"}"""
                | "set" ->
                    stored[key] <- request.["value"].GetValue<string>()
                    """{"kind":"Success","value":null}"""
                | _ ->
                    stored.Remove key |> ignore
                    """{"kind":"Success","value":null}"""

            this.Send(storageResult request outcome)

let private tab (stored: Collections.Generic.Dictionary<string, string>) =
    let _, aegis = collector ()
    let env, _ = envWith committed
    // Two tabs never mint the same id.
    let page = Tab({ env with NewId = fun prefix -> $"{prefix}-{Guid.NewGuid():N}" }, aegis, stored)
    page.Send(initializeWith events (offer schedule) "#/track")
    page

/// Reference data and a timer started now.
let private started (description: string) (page: Tab) =
    if (Reference.selectable Reference.Project page.Model.References).IsEmpty then
        for name, add, value in [ "newProjectName", "addProject", "HelixNote"; "newActivityTypeName", "addActivityType", "Research" ] do
            page.Send(event name None value)
            page.Send(event add None "")

    let first kind = (Reference.selectable kind page.Model.References).Head.Id
    page.Send(event "timerActivityType" None (first Reference.ActivityType))
    page.Send(event "timerProject" None (first Reference.Project))
    page.Send(event "timerDescription" None description)
    page.Send(event "startTimer" None "")

let private described (timers: TimerRecord.Kept list) =
    timers |> List.map (fun timer -> (TimerRecord.timerOf timer).Classification.Value.Description) |> List.sort

let private kept (page: Tab) = described (UpdateHeldTimers.kept page.Model)

let private onShelf (stored: Collections.Generic.Dictionary<string, string>) =
    match TimerRecord.decodeShelf stored[shelf] with
    | Ok found -> described found.Timers
    | Error reason -> failwith reason

/// Another tab's timer, as it stores one.
let private another () =
    let stored = Collections.Generic.Dictionary<string, string>()
    tab stored |> started "Theirs"
    stored

[<Fact>]
let ``a timer another tab kept meanwhile is found, not written over, and both are kept`` () =
    let theirs = another ()
    let stored = Collections.Generic.Dictionary<string, string>()
    let page = tab stored
    stored[slot] <- theirs[slot]
    started "Mine" page
    Assert.Equal<string list>([ "Mine"; "Theirs" ], kept page)
    Assert.Equal<string list>([ "Mine"; "Theirs" ], onShelf stored)

[<Theory>]
[<InlineData(false)>]
[<InlineData(true)>]
let ``a timer another tab writes between this page's look and its write is told, and both are kept`` (first: bool) =
    let theirs = another ()
    let stored = Collections.Generic.Dictionary<string, string>()
    let page = tab stored
    let key = if first then slot else shelf
    let mutable looks = 0

    // The second look at an entry is in the reply that writes it.
    page.Between <-
        fun operation asked ->
            if operation = "get" && asked = key then
                looks <- looks + 1
                if looks = 2 then stored[key] <- theirs[key]

    started "Mine" page
    Assert.True(looks >= 2)
    Assert.Equal<string list>([ "Mine"; "Theirs" ], kept page)
    Assert.Equal<string list>([ "Mine"; "Theirs" ], onShelf stored)

[<Fact>]
let ``the other entry is looked at before a write that relies on it, and not written past when it changed`` () =
    let stored = Collections.Generic.Dictionary<string, string>()
    let page = tab stored
    started "Mine" page
    clock.Value <- now.AddMinutes 10.0
    page.Send(event "stopTimer" None "")
    // Another tab, short of room, cleared the second entry.
    let held = stored[slot]
    stored.Remove shelf |> ignore
    page.Full <- fun key -> key = shelf
    started "Next" page
    Assert.Equal(held, stored[slot])
    Assert.Equal<string list>([ "Mine"; "Next" ], kept page)

[<Fact>]
let ``a write the browser refuses is said on the page, and not once it is kept`` () =
    let stored = Collections.Generic.Dictionary<string, string>()
    let page = tab stored
    page.Full <- fun _ -> true
    started "Mine" page
    Assert.Empty stored
    let view () = Project.project page.Model |> Map.ofList
    Assert.Equal(Chrona.Engine.View.Value(Chrona.Engine.View.Flag true), view()["timersNotKept"])

    match view()["timersNotKeptText"] with
    | Chrona.Engine.View.Value(Chrona.Engine.View.Text text) -> Assert.Contains("its storage is full", text)
    | other -> failwith $"%A{other}"

    page.Full <- fun _ -> false
    page.Send(event "timerDescription" None "")
    Assert.Equal(Chrona.Engine.View.Value(Chrona.Engine.View.Flag false), view()["timersNotKept"])
    Assert.Equal<string list>([ "Mine" ], onShelf stored)

[<Fact>]
let ``the button that sent the form names the timer it was shown for`` () =
    let page = tab (Collections.Generic.Dictionary<string, string>())
    started "Mine" page
    clock.Value <- now.AddMinutes 10.0
    page.Send(event "stopTimer" None "")
    page.Send(event "completePurpose" None "Delivery")
    let submitted (name: string) = $"""{{"kind":"Event","event":{{"kind":"Event","name":"saveCompletion","submitter":"{name}"}}}}"""
    page.Send(submitted "TMR-of-another")
    Assert.Empty page.Model.Ledger.Activities
    page.Send(submitted page.Model.Stopped.Value.Timer.TimerId)
    Assert.Single page.Model.Ledger.Activities |> ignore
