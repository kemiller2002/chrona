/// What the sign-in tests share: a deployment's configuration, a browser tab
/// with the Fides service behind it, and the loop that answers every request
/// the application makes.
module Chrona.Tests.SignInFixture

open System
open System.Collections.Generic
open System.Text.Json.Nodes
open Xunit
open Aegis
open Chrona.Engine.View
open Chrona.Engine.App
open Chrona.Engine.App.ModelPorts
open Chrona.Engine.App.ModelForms
open Chrona.Engine.App.Model
open Chrona.Engine.App.Update
open Chrona.Engine.App.UpdateSession
open Chrona.Engine.App.UpdateDispatch
open Chrona.Application

module Deployment = Chrona.Domain.Deployment
module Diagnostics = Chrona.Domain.Diagnostics

let identitySection (exchange: string) (redirect: string) =
    $$"""{"exchange":"{{exchange}}","application":"chrona-test","provider":"github","clientId":"Iv23liTEST","redirectUri":"{{redirect}}"}"""

let configured (identity: string) =
    $$"""{"environment":"test","environmentName":"test","identity":{{identity}}}"""

let signInConfiguration =
    configured (identitySection "https://fides.test" "http://127.0.0.1:4321/web/index.html")

let codeOf =
    function
    | Ok _ -> "ok"
    | Error diagnostic -> Diagnostics.code diagnostic

let start = DateTimeOffset(2026, 10, 8, 14, 10, 0, TimeSpan.FromHours -4.0)

let accessToken = "gho_CHRONATESTACCESSTOKEN0123456789"
let refreshToken = "ghr_CHRONATESTREFRESHTOKEN0123456789"

let centralAccessToken = "fides.access.token-for-chrona"

/// A browser tab and the exchange behind it: answers every request Chrona's
/// application makes, recording what it was asked.
type Browser(clock: DateTimeOffset ref) =
    member val Tab = Dictionary<string, string>()
    member val Device = Dictionary<string, string>()
    member val Posts = List<string * string>()
    member val Left = List<string>()
    member val Replaced = List<string>()
    member val Broadcasts = List<string>()
    member val Configuration = signInConfiguration with get, set

    /// Fides' exchange (EXCHANGE-PROTOCOL.md section 2), for any code.
    member this.Exchange (url: string) (body: string) =
        this.Posts.Add(url, body)
        let at (offset: TimeSpan) = clock.Value.UtcDateTime.Add(offset).ToString("yyyy-MM-ddTHH:mm:ssZ")

        match url with
        | "https://fides.test/v1/token" when body.Contains "\"code\":\"good-code\"" ->
            200,
            String.concat
                ""
                [ "{\"accessToken\":\""
                  accessToken
                  "\",\"accessTokenExpiresAt\":\""
                  at (TimeSpan.FromHours 8.0)
                  "\",\"refreshToken\":\""
                  refreshToken
                  "\",\"refreshTokenExpiresAt\":\""
                  at (TimeSpan.FromDays 180.0)
                  "\",\"identity\":{\"provider\":\"github\",\"subject\":\"583231\",\"login\":\"octocat\",\"name\":\"The Octocat\"}}" ]
        | "https://fides.test/v1/token" -> 400, """{"error":"code_rejected"}"""
        // Fides' central authority (OpenID Connect token endpoint): Fides'
        // own tokens, never GitHub's.
        | "https://fides.test/oauth2/token" when body.Contains "code=good-code" && body.Contains "grant_type=authorization_code" ->
            let nonce = (AppProtocol.queryPairs (Uri(Seq.last this.Left)).Query |> Map.ofList)["nonce"]
            let encoded (text: string) = Convert.ToBase64String(Text.Encoding.UTF8.GetBytes text).TrimEnd('=').Replace('+', '-').Replace('/', '_')
            let expires = clock.Value.AddMinutes(5.0).ToUnixTimeSeconds()

            let claims =
                $"""{{"iss":"https://fides.test","aud":"chrona","sub":"github:583231","exp":{expires},"nonce":"{nonce}","preferred_username":"octocat","name":"The Octocat"}}"""

            let idToken = String.concat "." [ encoded """{"alg":"RS256","typ":"JWT"}"""; encoded claims; "c2lnbmF0dXJl" ]

            200,
            $"""{{"access_token":"{centralAccessToken}","token_type":"Bearer","expires_in":300,"refresh_token":"fides-refresh-1","refresh_expires_at":{clock.Value.AddHours(8.0).ToUnixTimeSeconds()},"id_token":"{idToken}"}}"""
        | "https://fides.test/oauth2/token" -> 400, """{"error":"invalid_grant"}"""
        | "https://fides.test/v1/revoke" -> 204, ""
        | _ -> 404, """{"error":"not_found"}"""

let collector () =
    let sink = Sinks.Collector()
    sink, { Boundary.configure [ sink.Sink() ] with Persistence = Blocking }

let offer =
    let pack (o: AppProtocol.CapabilityOffer) = $"""{{"id":"{o.Id}","version":{o.Version},"fingerprint":"{o.Fingerprint}"}}"""
    $"""{{"protocol":{{"major":1,"minor":4}},"contract":{{"unit":"limen.core","version":1,"fingerprint":"{Limen.core.Fingerprint}"}},"capabilities":[{pack AppProtocol.environment},{pack AppProtocol.host}]}}"""

let initialize (query: string) =
    $"""{{"kind":"Initialize","protocolVersion":1,"capabilities":["Http","Storage","Clipboard","Navigation"],"location":{{"origin":"http://127.0.0.1:4321","path":"/web/index.html","query":"{query}","hash":""}},"handshake":{offer}}}"""

let json (value: string) = Text.Json.JsonSerializer.Serialize value

let result (id: string) (kind: string) (outcome: string) =
    $"""{{"kind":"EffectResult","result":{{"kind":"{kind}","correlationId":"{id}","outcome":{outcome}}}}}"""

let hostResult (id: string) (value: string option) =
    let result =
        match value with
        | Some v -> $"""{{"kind":"Value","value":{json v}}}"""
        | None -> """{"kind":"Done"}"""

    $"""{{"kind":"EffectResult","result":{{"kind":"CapabilityResult","correlationId":"{id}","capability":"chrona.host","version":1,"outcome":{{"kind":"Completed","result":{result}}}}}}}"""

/// Everything the kernel was asked and the page showed, across a pump.
[<NoComparison; NoEquality>]
type Pumped =
    { State: AppState.State
      Replies: string list }

/// Sends a message, then answers every request the replies make, as the
/// browser and the exchange would, until nothing is left to answer.
let pump aegis (env: AppState.Env) (browser: Browser) (state: AppState.State) (message: string) =
    let rec loop (state: AppState.State) (queue: string list) (replies: string list) =
        match queue with
        | [] -> { State = state; Replies = replies }
        | message :: rest ->
            let state, text = App.handle aegis env state message
            let answers =
                (JsonNode.Parse text).["effects"].AsArray()
                |> Seq.choose (fun effect ->
                    let id = effect.["correlationId"].GetValue<string>()
                    let field (name: string) = effect.["request"].[name].GetValue<string>()

                    match effect.["kind"].GetValue<string>() with
                    | "Http" when effect.["method"].GetValue<string>() = "GET" ->
                        Some(result id "HttpResult" $"""{{"kind":"Success","status":200,"body":{json browser.Configuration}}}""")
                    | "Http" ->
                        let status, body = browser.Exchange (effect.["url"].GetValue<string>()) (effect.["body"].GetValue<string>())
                        Some(result id "HttpResult" $"""{{"kind":"Success","status":{status},"body":{json body}}}""")
                    | "Storage" ->
                        let key = effect.["key"].GetValue<string>()

                        match effect.["operation"].GetValue<string>() with
                        | "get" ->
                            match browser.Device.TryGetValue key with
                            | true, v -> Some(result id "StorageResult" $"""{{"kind":"Success","value":{json v}}}""")
                            | _ -> Some(result id "StorageResult" """{"kind":"Success","value":null}""")
                        | "set" ->
                            browser.Device[key] <- effect.["value"].GetValue<string>()
                            Some(result id "StorageResult" """{"kind":"Success","value":null}""")
                        | _ ->
                            browser.Device.Remove key |> ignore
                            Some(result id "StorageResult" """{"kind":"Success","value":null}""")
                    | "Capability" when effect.["capability"].GetValue<string>() = "chrona.host" ->
                        match field "operation" with
                        | "tabGet" ->
                            match browser.Tab.TryGetValue(field "key") with
                            | true, v -> Some(hostResult id (Some v))
                            | _ -> Some(hostResult id None)
                        | "tabSet" ->
                            browser.Tab[field "key"] <- field "value"
                            Some(hostResult id None)
                        | "tabRemove" ->
                            browser.Tab.Remove(field "key") |> ignore
                            Some(hostResult id None)
                        | "leave" ->
                            browser.Left.Add(field "url")
                            Some(hostResult id None)
                        | "replaceAddress" ->
                            browser.Replaced.Add(field "url")
                            Some(hostResult id None)
                        | _ ->
                            browser.Broadcasts.Add(field "message")
                            Some(hostResult id None)
                    | "Capability" ->
                        Some(
                            $"""{{"kind":"EffectResult","result":{{"kind":"CapabilityResult","correlationId":"{id}","capability":"limen.environment","version":1,"outcome":{{"kind":"Completed","result":{{"kind":"Described","environment":{{"locale":"en-US","languages":["en-US"],"timeZone":"America/New_York","direction":"ltr","preferences":[]}}}}}}}}}}"""
                        )
                    | _ -> None)
                |> List.ofSeq

            loop state (rest @ answers) (replies @ [ text ])

    loop state [ message ] []

let view (pumped: Pumped) = (JsonNode.Parse(List.last pumped.Replies)).["view"]
let viewFlag (key: string) (pumped: Pumped) = (view pumped).[key].GetValue<bool>()
let viewText (key: string) (pumped: Pumped) = (view pumped).[key].GetValue<string>()

let event (name: string) (value: string) =
    $"""{{"kind":"Event","event":{{"kind":"Event","name":"{name}","value":"{value}"}}}}"""

let envFor (clock: DateTimeOffset ref) : AppState.Env =
    let counter = ref 0uy
    let bridge = Bridge.Bridge()

    { Now = fun () -> clock.Value
      NewId = fun prefix -> $"{prefix}-{Guid.NewGuid():N}"
      Session = AppState.localSession
      Bridge = bridge
      // Deterministic, distinct bytes: the test's stand-in for crypto.getRandomValues.
      Identity =
        Identity.create
            bridge
            (fun () -> clock.Value)
            (fun count ->
                Array.init count (fun _ ->
                    counter.Value <- counter.Value + 1uy
                    counter.Value))
      Store = Store.inMemory bridge
      Build = Chrona.Engine.App.Model.Development }
