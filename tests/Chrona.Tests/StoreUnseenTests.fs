/// Unsent changes this browser holds that the page cannot open: its storage
/// was full when the page asked for them, so Arca keeps the page's own
/// changes elsewhere. The page says so, never that all is saved, and nothing
/// deletes them without naming them.
[<Xunit.Collection("Store")>]
module Chrona.Tests.StoreUnseenTests

open System
open Xunit
open Arca
open Chrona.Domain
open Chrona.Engine.App
open Chrona.Engine.App.ModelPorts
open Chrona.Engine.App.ModelForms
open Chrona.Engine.App.Model
open Chrona.Engine.App.Update
open Chrona.Application
open Chrona.Tests.StoreBrowserFixture
open Chrona.Tests.StoreDeviceFixture
open Chrona.Tests.StoreFixtures

/// A page of this browser, not opened yet.
let private page (github: InMemoryStore) (browser: Browser) =
    Device(github, RepositoryVisibility.Private, "production", browser)

let private on github browser =
    let device = page github browser
    device.Open()
    device

let private onFull github browser =
    let device = page github browser
    device.Full <- true
    device.Open()
    device

/// Two changes kept in IndexedDB by a page that closed before sending them.
let private leftBehind () =
    let github, browser = InMemoryStore(), Browser()
    let device = on github browser
    record device "08:00" "08:30" "Setup"
    device.Offline <- true
    record device "09:00" "09:30" "First"
    record device "10:00" "10:30" "Second"
    device.Close()
    Assert.Equal(2, (inIndexedDb browser).Length)
    github, browser

let private saysUnseen (device: Device) = viewFlag "changesUnseen" device.Model

[<Fact>]
let ``a page that cannot open the changes kept here says so, and never that all is saved`` () =
    let github, browser = leftBehind ()
    let device = onFull github browser
    Assert.True(saysUnseen device)
    Assert.Contains("2 unsent changes", viewText "changesUnseenTitle" device.Model)
    let text = viewText "changesUnseenText" device.Model
    Assert.Contains("Free some space", text)
    Assert.Contains("reload", text)
    Assert.NotEqual<string>("All changes saved", headline device)

    // Nor after a change made here is saved.
    record device "11:00" "11:30" "Third"
    Assert.NotEqual<string>("All changes saved", headline device)
    device.Close()

    // Room again: they are opened and sent.
    let back = on github browser
    Assert.False(saysUnseen back)
    Assert.Equal("All changes saved", headline back)
    Assert.Equal<string list>([ "First"; "Second"; "Setup"; "Third" ], descriptions (reopenedElsewhere github))
    Assert.Empty(queued browser)

[<Fact>]
let ``a full browser that holds nothing unseen says all is saved`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = onFull github browser
    record device "08:00" "08:30" "Setup"
    Assert.False(saysUnseen device)
    Assert.Equal("All changes saved", headline device)
    device.Close()

    // Nor where changes were kept here once, and all were sent.
    let before = on github browser
    record before "09:00" "09:30" "First"
    before.Close()
    let device = onFull github browser
    Assert.False(saysUnseen device)
    Assert.Equal("All changes saved", headline device)

[<Fact>]
let ``a browser without IndexedDB says all is saved`` () =
    let github, browser = InMemoryStore(), Browser()
    browser.IndexedDb <- false
    let device = on github browser
    record device "08:00" "08:30" "Setup"
    Assert.False(saysUnseen device)
    Assert.Equal("All changes saved", headline device)
    device.Ui("clearDevice", "")
    Assert.Equal("", viewText "clearDeviceWarning" device.Model)

[<Fact>]
let ``clearing this device names the unsent changes it would delete`` () =
    for confirmed in [ false; true ] do
        let github, browser = leftBehind ()
        let device = onFull github browser
        device.Ui("clearDevice", "")
        Assert.Contains("2 unsent changes", viewText "clearDeviceWarning" device.Model)
        Assert.Equal(2, (inIndexedDb browser).Length)
        device.Ui((if confirmed then "clearDeviceConfirmed" else "clearDeviceCancel"), "")
        Assert.Equal(confirmed, signedOut device)
        Assert.Equal((if confirmed then 0 else 2), (inIndexedDb browser).Length)

[<Fact>]
let ``nothing to lose is asked about as before`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = on github browser
    record device "08:00" "08:30" "Setup"
    device.Ui("clearDevice", "")
    Assert.Equal("", viewText "clearDeviceWarning" device.Model)
    device.Ui("clearDeviceConfirmed", "")
    Assert.True(signedOut device)

[<Fact>]
let ``changes kept by another tab are named before a clear deletes them`` () =
    let github, browser = InMemoryStore(), Browser()
    let holder = on github browser
    record holder "08:00" "08:30" "Setup"
    let second = on github browser
    holder.Offline <- true
    record holder "09:00" "09:30" "First"
    second.Ui("clearDevice", "")
    second.Ui("clearDeviceConfirmed", "")
    // Not cleared: asked again, with what would be lost.
    Assert.False(signedOut second)
    Assert.Single(inIndexedDb browser) |> ignore
    Assert.True(viewFlag "clearDeviceConfirming" second.Model)
    Assert.Contains("1 unsent change", viewText "clearDeviceWarning" second.Model)
    second.Ui("clearDeviceCancel", "")
    // The tab that holds them goes on.
    holder.Offline <- false
    holder.Wake()
    Assert.Equal("All changes saved", headline holder)
    Assert.Empty(queued browser)

let private twoOrganizations =
    let one = """{"id":"org_acme","displayName":"Acme Consulting","slug":"acme","timeZone":"America/New_York","administrators":["583231"]}"""

    (configurationText "production").Replace(one, one + "," + one.Replace("org_acme", "org_beta").Replace("\"acme\"", "\"beta\""))
    |> Deployment.parse
    |> ok

[<Fact>]
let ``changes kept for another organization are named before a clear deletes them`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = Device(github, RepositoryVisibility.Private, "production", octocat, twoOrganizations, browser)
    device.Open()
    record device "08:00" "08:30" "Setup"
    device.Offline <- true
    record device "09:00" "09:30" "First"
    device.Offline <- false
    device.Ui("chooseOrganization", "org_beta")
    Assert.Equal("org_beta", device.Model.Session.OrganizationId)
    Assert.Single(inIndexedDb browser) |> ignore
    device.Ui("clearDevice", "")
    device.Ui("clearDeviceConfirmed", "")
    Assert.False(signedOut device)
    Assert.Single(inIndexedDb browser) |> ignore
    Assert.Contains("1 unsent change", viewText "clearDeviceWarning" device.Model)

    // Knowingly, it is done.
    device.Ui("clearDeviceConfirmed", "")
    Assert.True(signedOut device)
    Assert.Empty(queued browser)

[<Fact>]
let ``another account's changes that cannot be opened are never cleared`` () =
    let github, browser = leftBehind ()
    let admin = reopenedElsewhere github
    admin.Ui("memberId", "1001")
    admin.Ui("memberName", "hubot")
    admin.Ui("memberAccess", "ownTime")
    admin.Ui("admitMember", "")
    let other = Device(github, RepositoryVisibility.Private, "production", hubot, configuration "production", browser)
    other.Full <- true
    other.Open()
    Assert.True(canWork other.Model)
    Assert.True(saysUnseen other)
    other.Ui("clearDevice", "")
    other.Ui("clearDeviceConfirmed", "")
    Assert.False(signedOut other)
    Assert.Contains("Another account's unsent changes", other.Model.Identity.DeviceNote.Value)
    Assert.Equal(2, (inIndexedDb browser).Length)

/// The queue this browser keeps for another organization is damaged.
let private damaged (browser: Browser) =
    let tab = browser.Tab()
    let key = (Arca.Limen.IndexedDbQueue.recordKey (folderOf (configuration "production"))).Replace("org_acme", "org_beta")

    let written =
        async {
            match! Arca.Limen.IndexedDbQueue.openDatabase tab.Execute with
            | Error failure -> return Error $"%A{failure}"
            | Ok opened ->
                let record: Arca.Limen.QueueRecord = { Namespace = key; Epoch = 1L; Queue = Some "{not a queue"; Migrated = None }
                let! result = Arca.Limen.IndexedDbQueue.write tab.Execute (Limen.Store.Connection.Open opened) "test" record None
                let! _ = Limen.Store.Store.close tab.Execute Arca.Limen.IndexedDbQueue.Database
                return result |> Result.mapError (fun failure -> $"%A{failure}")
        }
        |> Async.RunSynchronously

    ok written

[<Fact>]
let ``beside a damaged queue, another account's changes are never cleared, however often it is confirmed`` () =
    let github, browser = leftBehind ()
    let admin = reopenedElsewhere github
    admin.Ui("memberId", "1001")
    admin.Ui("memberName", "hubot")
    admin.Ui("memberAccess", "ownTime")
    admin.Ui("admitMember", "")
    damaged browser
    let other = Device(github, RepositoryVisibility.Private, "production", hubot, configuration "production", browser)
    other.Full <- true
    other.Open()

    for _ in 1..3 do
        other.Ui("clearDevice", "")
        other.Ui("clearDeviceConfirmed", "")
        Assert.False(signedOut other)

    Assert.Contains("cannot read", other.Model.Identity.DeviceNote.Value)
    Assert.Equal(2, (inIndexedDb browser).Length)

[<Fact>]
let ``a damaged queue may be another account's, so it is not cleared`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = on github browser
    record device "08:00" "08:30" "Setup"
    damaged browser
    device.Ui("clearDevice", "")
    device.Ui("clearDeviceConfirmed", "")
    device.Ui("clearDevice", "")
    device.Ui("clearDeviceConfirmed", "")
    Assert.False(signedOut device)
    Assert.Contains("another account's", device.Model.Identity.DeviceNote.Value)

[<Fact>]
let ``signing out leaves the changes that cannot be opened, and says so`` () =
    let github, browser = leftBehind ()
    let device = onFull github browser
    device.Offline <- true
    record device "11:00" "11:30" "Third"
    device.Ui("signOut", "")
    Assert.Contains("2 unsent changes", viewText "signOutSummary" device.Model)
    device.Ui("signOutDiscard", "")
    Assert.Contains("2 unsent changes", viewText "signOutDiscardText" device.Model)
    device.Ui("signOutDiscardConfirmed", "")
    Assert.True(signedOut device)
    Assert.Equal(2, (inIndexedDb browser).Length)
    device.Close()
    on github browser |> ignore
    Assert.Equal<string list>([ "First"; "Second"; "Setup" ], descriptions (reopenedElsewhere github))

[<Fact>]
let ``signing out with nothing else unsent asks first where changes cannot be opened`` () =
    let github, browser = leftBehind ()
    let device = onFull github browser
    device.Ui("signOut", "")
    Assert.False(signedOut device)
    Assert.True(viewFlag "signOutUnseen" device.Model)
    Assert.Contains("2 unsent changes", viewText "signOutSummary" device.Model)
    device.Ui("signOutAnyway", "")
    Assert.True(signedOut device)
    Assert.Equal(2, (inIndexedDb browser).Length)

[<Fact>]
let ``where the records do not open either, the page says it holds changes it cannot open`` () =
    let github, browser = leftBehind ()
    let device = page github browser
    device.Full <- true
    device.Refusing <- Some "Your GitHub account cannot see acme/chrona-data."
    device.Open()
    Assert.True(device.Model.Store.Failure.IsSome)
    Assert.Contains("2 unsent changes", viewText "offlineWaiting" device.Model)

[<Fact>]
let ``changes kept in both of the browser's stores are said until each is sent, and none is lost`` () =
    let github, browser = leftBehind ()
    let device = onFull github browser
    device.Offline <- true
    record device "11:00" "11:30" "Third"
    device.Close()
    Assert.Single(inLocalStorage browser) |> ignore

    // With room, those in IndexedDB go first; the other is said to wait.
    let back = on github browser
    Assert.False(saysUnseen back)
    Assert.StartsWith("1 earlier unsent change waits", back.Model.Store.Sync.Notice.Value)
    Assert.Equal("1 earlier change waits to be sent", headline back)
    Assert.Contains("Reload this page to send it", viewText "storeDetail" back.Model)
    Assert.Contains("Reload this page to send it", viewText "queueNotice" back.Model)
    // Clearing leaves it, and says so.
    back.Ui("clearDevice", "")
    Assert.Contains("1 earlier change in its older storage stays", viewText "clearDeviceText" back.Model)
    back.Ui("clearDeviceCancel", "")
    back.Close()
    let next = on github browser
    Assert.Equal<string list>([ "First"; "Second"; "Setup"; "Third" ], descriptions (reopenedElsewhere github))
    Assert.Empty(queued browser)
    Assert.Equal("All changes saved", headline next)

[<Fact>]
let ``a change stored already, that this browser still holds, is not reported as changed elsewhere`` () =
    let github, browser = InMemoryStore(), Browser()
    let device = on github browser
    record device "08:00" "08:30" "Setup"
    device.Offline <- true
    record device "09:00" "09:30" "First"
    let id = device.Model.Ledger.Activities |> Map.findKey (fun _ found -> found.Classification.Description = "First")
    amendFrom device id "First, corrected"
    record device "10:00" "10:30" "Second"
    // Sent, but the browser cannot store that they were.
    device.Full <- true
    device.Offline <- false
    device.Wake()
    Assert.Equal<string list>([ "First, corrected"; "Second"; "Setup" ], descriptions (reopenedElsewhere github))
    Assert.NotEmpty(queued browser)
    device.Close()

    // Changed once more, from another device.
    let phone = reopenedElsewhere github
    amendFrom phone id "First, again"
    let back = on github browser
    Assert.Empty back.Model.Store.Conflicts
    Assert.Equal<string list>([ "First, again"; "Second"; "Setup" ], descriptions (reopenedElsewhere github))
    Assert.Empty(queued browser)
    Assert.Equal("All changes saved", headline back)
