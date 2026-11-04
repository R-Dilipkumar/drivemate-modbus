using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using DriveMate.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DriveMate.Api;

/// <summary>
/// A small web service that lets scripts and dashboards on this PC read the history. It's deliberately
/// limited: read-only, reachable only from this PC, and it can't touch a device, because Modbus has no
/// security of its own to fall back on.
/// </summary>
public sealed class LocalApiServer : IAsyncDisposable
{
    private const int DefaultLimit = 100;
    private const int MaxLimit = 1000;

    private readonly WebApplication _app;

    private LocalApiServer(WebApplication app, string address)
    {
        _app = app;
        Address = address;
    }

    /// <summary>The address it's listening on, such as http://127.0.0.1:5780.</summary>
    public string Address { get; }

    /// <param name="port">Port to listen on. 0 lets Windows pick a free one, which tests use.</param>
    /// <exception cref="IOException">The port is already in use.</exception>
    public static async Task<LocalApiServer> StartAsync(IHistoryStore store, int port)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();

        // Only this PC's own network address, so other computers can't reach it at all.
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, port));

        // Refuses requests addressed to any other name, which blocks DNS rebinding: a trick where
        // a malicious website points its own name at 127.0.0.1 to read services on your PC.
        builder.Services.AddHostFiltering(options => options.AllowedHosts = ["localhost", "127.0.0.1"]);

        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));

        WebApplication app = builder.Build();
        app.UseHostFiltering();
        MapEndpoints(app, store);

        await app.StartAsync();

        return new LocalApiServer(app, app.Urls.First());
    }

    private static void MapEndpoints(WebApplication app, IHistoryStore store)
    {
        app.MapGet("/api", () => new
        {
            description = "DriveMate history. Read-only. Simulated devices only.",
            endpoints = new[]
            {
                "/api/faults?device=&activeOnly=false&limit=100",
                "/api/faults/summary?device=",
                "/api/setups?device=&limit=100",
                "/api/setups/{id}",
            },
        });

        app.MapGet("/api/faults", (string? device, bool? activeOnly, int? limit) =>
            WithLimit(limit, l => Query(() => Results.Ok(store.GetFaults(device, activeOnly ?? false, l)))));

        app.MapGet("/api/faults/summary", (string? device) =>
            Query(() => Results.Ok(store.GetFaultSummary(device))));

        app.MapGet("/api/setups", (string? device, int? limit) =>
            WithLimit(limit, l => Query(() => Results.Ok(store.GetSetups(device, l)))));

        app.MapGet("/api/setups/{id:long}", (long id) =>
            Query(() => store.GetSetup(id) is { } setup ? Results.Ok(setup) : Results.NotFound()));
    }

    private static IResult WithLimit(int? limit, Func<int, IResult> query)
    {
        int value = limit ?? DefaultLimit;
        return value is < 1 or > MaxLimit
            ? Results.BadRequest(new { error = $"limit must be from 1 to {MaxLimit}." })
            : query(value);
    }

    /// <summary>A database failure becomes a clear error response, not an empty list that looks like "no faults".</summary>
    private static IResult Query(Func<IResult> query)
    {
        try
        {
            return query();
        }
        catch (HistoryException ex)
        {
            return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
