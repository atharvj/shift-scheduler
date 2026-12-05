using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using ShiftScheduler.Api.Endpoints;

namespace ShiftScheduler.Api.Tests;

public sealed class AccountTests
{
    [Fact]
    public async Task BrowserSessionUsesIdentityAndRequiresAntiforgeryForWrites()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host(worker: false, environment: "Production");
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });
        var token = TestContext.Current.CancellationToken;
        var credentials = new Credentials("test-organizer", "test-password-long-enough");

        using var noToken = await client.PostAsJsonAsync("/api/AUTH/Register/", credentials, token);
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);

        await RegisterAsync(client, credentials);
        using var session = await client.GetAsync("/api/auth/session", token);
        Assert.Equal(credentials.Username, (await TestRequests.Read<AccountSession>(session)).Username);
        using var unverified = await client.PostAsJsonAsync("/api/organizations", new NameRequest("Test workspace"), token);
        Assert.Equal(HttpStatusCode.BadRequest, unverified.StatusCode);

        using var created = await PostVerifiedAsync(client, "/api/organizations", new NameRequest("Test workspace"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var logout = await PostVerifiedAsync(client, "/api/auth/logout", new { });
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using var afterLogout = await client.GetAsync("/api/auth/session", token);
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);
        using var login = await PostVerifiedAsync(client, "/api/auth/login", credentials);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var organizations = await client.GetAsync("/api/organizations", token);
        Assert.Single(await TestRequests.Read<OrganizationResponse[]>(organizations));
    }

    [Fact]
    public async Task GuestDemoEndpointsAreUnavailableInProductionEvenWhenConfigured()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host(worker: false, environment: "Production");
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        using var status = await client.GetAsync("/api/auth/demo", TestContext.Current.CancellationToken);
        using var create = await PostVerifiedAsync(client, "/api/auth/demo", new { });
        Assert.Equal(HttpStatusCode.NotFound, status.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, create.StatusCode);
    }

    internal static async Task RegisterAsync(HttpClient client, Credentials credentials)
    {
        using var registered = await PostVerifiedAsync(client, "/api/auth/register", credentials);
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
    }

    internal static Task<HttpResponseMessage> PostVerifiedAsync<T>(HttpClient client, string path, T body) =>
        SendVerifiedAsync(client, HttpMethod.Post, path, body);

    internal static async Task<HttpResponseMessage> SendVerifiedAsync<T>(
        HttpClient client, HttpMethod method, string path, T body, string? revision = null)
    {
        var token = TestContext.Current.CancellationToken;
        var csrf = await client.GetFromJsonAsync<CsrfResponse>("/api/auth/csrf", token);
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-XSRF-TOKEN", csrf!.Token);
        if (revision is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", revision);
        }
        return await client.SendAsync(request, token);
    }

    private sealed record CsrfResponse(string Token);
}
