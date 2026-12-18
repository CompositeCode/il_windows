using System.Text;
using System.Text.Json;
using InterlinedList.Core.Json;
using InterlinedList.FakeServer.Endpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace InterlinedList.FakeServer;

/// <summary>
/// An in-process InterlinedList API for end-to-end tests: real HTTP on 127.0.0.1, the
/// contract's shapes, and a fake AppSync realtime socket.
/// </summary>
public sealed class FakeServerHost : IAsyncDisposable
{
    private WebApplication? _app;

    public FakeState State { get; } = new();
    public FakeRealtime Realtime { get; }
    public Uri BaseUrl { get; private set; } = new("http://127.0.0.1");

    public FakeServerHost()
    {
        Realtime = new FakeRealtime(State);
    }

    /// <summary>The seeded person most tests sign in as.</summary>
    public FakeUser Ada { get; private set; } = null!;
    public FakeUser Grace { get; private set; } = null!;
    public FakeUser Mfa { get; private set; } = null!;

    public const string AdaPassword = "correct horse battery";

    public static async Task<FakeServerHost> StartAsync(int port = 0)
    {
        var host = new FakeServerHost();
        await host.RunAsync(port);
        return host;
    }

    private async Task RunAsync(int port)
    {
        Ada = State.AddUser("ada@example.com", AdaPassword, "ada", "Ada Lovelace");
        Grace = State.AddUser("grace@example.com", AdaPassword, "grace", "Grace Hopper");
        Mfa = State.AddUser("mfa@example.com", AdaPassword, "secure", "Two Factor", mfaCode: "123456");

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(o => o.Listen(System.Net.IPAddress.Loopback, port));
        builder.Services.AddSingleton(State);
        builder.Services.AddSingleton(Realtime);
        var app = builder.Build();
        app.UseWebSockets();
        app.Use(ErrorsAsync); // outermost, so injected faults get the error envelope too
        app.Use(RecordAndFaultAsync);

        app.Map("/event/realtime", (HttpContext ctx) => Realtime.HandleAsync(ctx));
        CoreEndpoints.Map(app, this);
        MessagesEndpoints.Map(app, this);
        DocumentsEndpoints.Map(app, this);
        ListsEndpoints.Map(app, this);
        SettingsEndpoints.Map(app, this);
        SocialEndpoints.Map(app, this);

        await app.StartAsync();
        _app = app;
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        BaseUrl = new Uri(address.Replace("[::]", "127.0.0.1"));
    }

    private async Task RecordAndFaultAsync(HttpContext ctx, RequestDelegate next)
    {
        string? body = null;
        if (ctx.Request.ContentLength is > 0 && ctx.Request.ContentType?.Contains("json") == true)
        {
            ctx.Request.EnableBuffering();
            using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8, leaveOpen: true);
            body = await reader.ReadToEndAsync();
            ctx.Request.Body.Position = 0;
        }
        var headers = ctx.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase);
        var user = CoreEndpoints.TryUser(ctx, this);
        State.Requests.Enqueue(new RecordedRequest(ctx.Request.Method, ctx.Request.Path, ctx.Request.QueryString.Value ?? "", body, headers, user?.Id));

        if (State.Faults.TryPeek(out var fault) && fault.Method == ctx.Request.Method && ctx.Request.Path.Value == fault.Path)
        {
            State.Faults.TryDequeue(out _);
            throw new FakeHttpException(fault.Status, fault.Code, fault.Message, null, fault.RetryAfterSeconds);
        }
        await next(ctx);
    }

    private static async Task ErrorsAsync(HttpContext ctx, RequestDelegate next)
    {
        try
        {
            await next(ctx);
        }
        catch (FakeHttpException e)
        {
            ctx.Response.Clear();
            ctx.Response.StatusCode = e.Status;
            ctx.Response.ContentType = "application/json";
            if (e.RetryAfter is { } ra) ctx.Response.Headers.RetryAfter = ra.ToString();
            ctx.Response.Headers["X-Request-Id"] = Guid.NewGuid().ToString("N");
            await JsonSerializer.SerializeAsync(ctx.Response.Body,
                new { error = new { code = e.Code, message = e.Message, details = e.Details ?? new { } } }, IlJson.Options);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            Realtime.DropAll();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
