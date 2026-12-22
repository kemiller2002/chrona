/// The composition root the WebAssembly shim calls into: the one place with
/// effects (the clock, fresh ids, the browser's cryptographic random source,
/// the mutable page state and the identity port's in-flight sign-in work).
///
/// The shim cannot thread state between calls, so the page's state lives
/// here, behind one string-in/string-out function. Aegis is configured once,
/// at first use.
module Chrona.Application.Runtime

open Aegis

let private aegis = lazy (Boundary.configure [ Sinks.standardError ])

let mutable private state = Wire.initial

/// One kernel message for the slice page (web/).
let dispatch (messageJson: string) =
    let next, reply = Wire.handle aegis.Value state messageJson
    state <- next
    reply

let private bridge = Bridge.Bridge()

let private now () = System.DateTimeOffset.UtcNow

let private identity =
    Identity.create bridge now System.Security.Cryptography.RandomNumberGenerator.GetBytes

let private newId (prefix: string) = $"{prefix}-{System.Guid.NewGuid():N}"

/// The Chrona build this page runs: stamped into this assembly when the
/// WebAssembly build is published (`ChronaBuildId`; WI-0063).
let private build =
    typeof<AppState.State>.Assembly.GetCustomAttributes(typeof<System.Reflection.AssemblyMetadataAttribute>, false)
    |> Seq.cast<System.Reflection.AssemblyMetadataAttribute>
    |> Seq.tryFind (fun attribute -> attribute.Key = "ChronaBuildId")
    |> Option.bind (fun attribute -> Option.ofObj attribute.Value)
    |> Option.filter (System.String.IsNullOrWhiteSpace >> not)
    |> Option.defaultValue Chrona.Engine.App.Model.Development

let private appEnv: AppState.Env =
    { Now = now
      NewId = newId
      Session = AppState.localSession
      Bridge = bridge
      Identity = identity
      // Arca's GitHub adapter, through the bridge, with Fides' token
      // provider; used only when the deployment configures a location.
      Store = ArcaStore.arca bridge (StoreGitHub.gitHub bridge identity.TokenProvider identity.ApiBase identity.ReportUnauthorized) now newId
      Build = build }

let mutable private appState = AppState.initial

/// One kernel message for the Chrona application page (web/index.html).
let dispatchApp (messageJson: string) =
    let next, reply = App.handle aegis.Value appEnv appState messageJson
    appState <- next
    reply
