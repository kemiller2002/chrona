/// Sign-in through Fides' central authority (WI-0092): the deployment names
/// the authority, the page holds Fides' tokens only, and Arca is sent to the
/// authority's gateway.
module Chrona.Tests.CentralSignInTests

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
open Chrona.Tests.SignInFixture

let private centralSection =
    """{"authority":"https://fides.test","clientId":"chrona","redirectUri":"http://127.0.0.1:4321/web/index.html"}"""

[<Fact>]
let ``a deployment may name Fides' central authority instead of an exchange`` () =
    let config = Deployment.parse (configured centralSection) |> Result.defaultWith (fun e -> failwith $"{e}")

    match config.Identity with
    | Some identity ->
        Assert.Equal(Deployment.CentralAuthority, identity.Service)
        Assert.Equal("https://fides.test", identity.Exchange)
        Assert.Equal("chrona", identity.ClientId)
        Assert.Equal("github", identity.Provider)
        Assert.Equal(Some "https://fides.test/arca", Identity.apiBase identity)
    | None -> failwith "no identity"

    // The exchange form is unchanged, and sends Arca to GitHub itself.
    match (Deployment.parse signInConfiguration |> Result.defaultWith (fun e -> failwith $"{e}")).Identity with
    | Some identity ->
        Assert.Equal(Deployment.DirectExchange, identity.Service)
        Assert.Equal(None, Identity.apiBase identity)
    | None -> failwith "no identity"

    let refused identity = configured identity |> Deployment.parse |> codeOf
    let invalid = "CHRONA.STORAGE.INVALID_CONFIGURATION"
    // The two forms do not mix, the authority is an https origin, and there is no place for a secret.
    Assert.Equal(invalid, refused (centralSection.Replace("{", """{"exchange":"https://fides.test",""")))
    Assert.Equal(invalid, refused (centralSection.Replace("{", """{"provider":"github",""")))
    Assert.Equal(invalid, refused (centralSection.Replace("https://fides.test", "http://fides.example.com")))
    Assert.Equal(invalid, refused (centralSection.Replace("https://fides.test", "https://fides.test/oauth2")))
    Assert.Equal(invalid, refused (centralSection.Replace("{", """{"clientSecret":"s3cret",""")))
    Assert.Equal(invalid, refused (centralSection.Replace("\"chrona\"", "\"\"")))

[<Fact>]
let ``a person signs in through the central authority, and no GitHub credential reaches the page`` () =
    let _, aegis = collector ()
    let clock = ref start
    let browser = Browser(clock)
    browser.Configuration <- configured centralSection

    let first = envFor clock
    let opened = pump aegis first browser AppState.initial (initialize "")
    Assert.True(viewFlag "screenSignIn" opened)
    Assert.Equal(Some "https://fides.test/arca", first.Identity.ApiBase())
    let chosen = pump aegis first browser opened.State (event "signInRetention" "tab")
    pump aegis first browser chosen.State (event "signIn" "") |> ignore

    // The page leaves for the authority, not for GitHub, as the registered client.
    let authorize = Uri(Seq.exactlyOne browser.Left)
    Assert.Equal("https://fides.test/oauth2/authorize", authorize.GetLeftPart UriPartial.Path)
    let query = AppProtocol.queryPairs authorize.Query |> Map.ofList
    Assert.Equal("chrona", query["client_id"])
    Assert.Equal("code", query["response_type"])
    Assert.Equal("S256", query["code_challenge_method"])
    Assert.Equal("http://127.0.0.1:4321/web/index.html", query["redirect_uri"])

    let second = envFor clock
    let state = Uri.EscapeDataString query["state"]
    let page = pump aegis second browser AppState.initial (initialize $"?code=good-code&state={state}&iss=https%%3A%%2F%%2Ffides.test")

    Assert.True(viewFlag "shellVisible" page)
    Assert.Equal("octocat", viewText "accountLogin" page)
    // The same actor as through the exchange: GitHub's stable id.
    Assert.Equal("github:583231", page.State.Model.Value.Session.ActorId)
    // One form-encoded exchange at the authority, carrying the PKCE verifier.
    let url, body = Seq.exactlyOne browser.Posts
    Assert.Equal("https://fides.test/oauth2/token", url)
    Assert.Contains("code_verifier=", body)
    Assert.Contains("client_id=chrona", body)

    // Arca is given Fides' token and the gateway, never a GitHub token.
    Assert.Equal(Some "https://fides.test/arca", second.Identity.ApiBase())

    match second.Identity.TokenProvider() with
    | Some provider ->
        match provider () |> Async.RunSynchronously with
        | Ok token -> Assert.Equal(("Authorization", $"Bearer {centralAccessToken}"), Arca.AccessToken.authorization token)
        | Error reason -> failwith $"{reason}"
    | None -> failwith "no token provider"

    let kept = String.Join("\n", Seq.append browser.Tab.Values browser.Device.Values)
    Assert.DoesNotMatch("gh[oura]_", kept)
    // Nothing the page asked of the browser held one either.
    Assert.DoesNotMatch("gh[oura]_", String.Join("\n", page.Replies))

[<Fact>]
let ``the authority refusing the code is a notice, and nobody is signed in`` () =
    let _, aegis = collector ()
    let clock = ref start
    let browser = Browser(clock)
    browser.Configuration <- configured centralSection
    let first = envFor clock
    let opened = pump aegis first browser AppState.initial (initialize "")
    pump aegis first browser opened.State (event "signIn" "") |> ignore
    let query = AppProtocol.queryPairs (Uri(Seq.exactlyOne browser.Left)).Query |> Map.ofList
    let state = Uri.EscapeDataString query["state"]
    let page = pump aegis (envFor clock) browser AppState.initial (initialize $"?code=bad-code&state={state}&iss=https%%3A%%2F%%2Ffides.test")
    Assert.True(viewFlag "screenSignIn" page)
    Assert.False(viewFlag "shellVisible" page)
