using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using DriveMate.Api;
using DriveMate.Data;

namespace DriveMate.Tests;

/// <summary>These run the real web server on a real port, and call it the way a script would.</summary>
public sealed class LocalApiTests : IAsyncLifetime
{
    private static readonly DeviceIdentity Device = new("type.a", "Device A", "127.0.0.1:1502");
    private static readonly DateTime T0 = new(2026, 11, 4, 10, 0, 0, DateTimeKind.Utc);

    private readonly string _folder = Directory.CreateTempSubdirectory("drivemate-api-").FullName;
    private readonly HttpClient _http = new();
    private SqliteHistoryStore _store = null!;
    private LocalApiServer _server = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _store = new SqliteHistoryStore(Path.Combine(_folder, "history.db"));
        _server = await LocalApiServer.StartAsync(_store, port: 0);
        _http.BaseAddress = new Uri(_server.Address);
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _server.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    private async Task<JsonElement> GetJsonAsync(string path)
    {
        HttpResponseMessage response = await _http.GetAsync(path, Cancel);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Cancel);
    }

    [Fact]
    public void It_listens_only_on_this_pc()
    {
        Assert.StartsWith("http://127.0.0.1:", _server.Address);
    }

    [Fact]
    public async Task Listing_explains_what_is_available()
    {
        JsonElement root = await GetJsonAsync("/api");

        Assert.Contains("Read-only", root.GetProperty("description").GetString());
        Assert.Equal(4, root.GetProperty("endpoints").GetArrayLength());
    }

    [Fact]
    public async Task Faults_come_back_as_json_with_utc_times()
    {
        long id = _store.OpenFault(Device, 4, "F004 Overcurrent", T0);
        _store.CloseFault(id, T0.AddSeconds(5));

        JsonElement fault = (await GetJsonAsync("/api/faults"))[0];

        Assert.Equal(4, fault.GetProperty("faultCode").GetInt32());
        Assert.Equal("F004 Overcurrent", fault.GetProperty("faultLabel").GetString());
        Assert.Equal("Device A", fault.GetProperty("deviceName").GetString());
        Assert.Equal("2026-11-04T10:00:00Z", fault.GetProperty("raisedAtUtc").GetString());
        Assert.Equal("2026-11-04T10:00:05Z", fault.GetProperty("clearedAtUtc").GetString());
    }

    [Fact]
    public async Task Fault_filters_work()
    {
        _store.CloseFault(_store.OpenFault(Device, 4, "closed", T0), T0.AddSeconds(1));
        _store.OpenFault(Device, 2, "open", T0.AddMinutes(1));
        _store.OpenFault(new DeviceIdentity("type.b", "B", "x"), 1, "other", T0.AddMinutes(2));

        Assert.Equal(3, (await GetJsonAsync("/api/faults")).GetArrayLength());
        Assert.Equal(2, (await GetJsonAsync("/api/faults?device=type.a")).GetArrayLength());
        Assert.Equal(2, (await GetJsonAsync("/api/faults?activeOnly=true")).GetArrayLength());
        Assert.Equal(1, (await GetJsonAsync("/api/faults?device=type.a&activeOnly=true")).GetArrayLength());
        Assert.Equal(1, (await GetJsonAsync("/api/faults?limit=1")).GetArrayLength());
        Assert.Equal(0, (await GetJsonAsync("/api/faults?device=nothing")).GetArrayLength());
    }

    [Theory]
    [InlineData("/api/faults?limit=0")]
    [InlineData("/api/faults?limit=1001")]
    [InlineData("/api/faults?limit=abc")]
    [InlineData("/api/faults?activeOnly=maybe")]
    [InlineData("/api/setups?limit=-1")]
    public async Task Bad_input_gets_a_400_rather_than_a_guess(string path)
    {
        HttpResponseMessage response = await _http.GetAsync(path, Cancel);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Summary_totals_come_back()
    {
        _store.CloseFault(_store.OpenFault(Device, 4, "F004", T0), T0.AddSeconds(10));
        _store.OpenFault(Device, 4, "F004", T0.AddMinutes(1));

        JsonElement row = (await GetJsonAsync("/api/faults/summary"))[0];

        Assert.Equal(2, row.GetProperty("count").GetInt32());
        Assert.Equal(10, row.GetProperty("totalClearedSeconds").GetDouble(), precision: 1);
    }

    [Fact]
    public async Task Setups_and_their_details_come_back()
    {
        long id = _store.RecordSetup(Device, SetupAction.PartlyApplied, "s.json", T0, [new SetupValue("limit", "Limit", 15, 7.5, "A")]);

        JsonElement listed = (await GetJsonAsync("/api/setups"))[0];
        Assert.Equal("partlyApplied", listed.GetProperty("action").GetString());
        Assert.Equal(1, listed.GetProperty("valueCount").GetInt32());

        JsonElement detail = await GetJsonAsync($"/api/setups/{id}");
        Assert.Equal("s.json", detail.GetProperty("event").GetProperty("fileName").GetString());
        Assert.Equal(7.5, detail.GetProperty("values")[0].GetProperty("newValue").GetDouble());
    }

    [Fact]
    public async Task Unknown_setup_gets_a_404()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/api/setups/999", Cancel)).StatusCode);
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task Nothing_can_be_changed_through_it(string method)
    {
        foreach (string path in new[] { "/api/faults", "/api/setups", "/api/setups/1" })
        {
            var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = new StringContent("{}") };

            HttpResponseMessage response = await _http.SendAsync(request, Cancel);

            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("evil.example")]
    [InlineData("127.0.0.1.evil.example")]
    public async Task Requests_addressed_to_another_name_are_refused(string host)
    {
        // This is what a DNS rebinding attack looks like when it arrives.
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/faults");
        request.Headers.Host = host;

        HttpResponseMessage response = await _http.SendAsync(request, Cancel);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Requests_addressed_to_localhost_work()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/faults");
        request.Headers.Host = "localhost";

        HttpResponseMessage response = await _http.SendAsync(request, Cancel);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Database_failure_is_an_error_not_an_empty_list()
    {
        await using LocalApiServer server = await LocalApiServer.StartAsync(new BrokenStore(), port: 0);
        using var http = new HttpClient { BaseAddress = new Uri(server.Address) };

        HttpResponseMessage response = await http.GetAsync("/api/faults", Cancel);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("broken on purpose", await response.Content.ReadAsStringAsync(Cancel));
    }

    [Fact]
    public async Task Port_already_in_use_gives_an_error()
    {
        int port = new Uri(_server.Address).Port;

        await Assert.ThrowsAsync<IOException>(() => LocalApiServer.StartAsync(_store, port));
    }

    private sealed class BrokenStore : IHistoryStore
    {
        private static HistoryException Broken() => new("The database is broken on purpose.");

        public long OpenFault(DeviceIdentity device, int faultCode, string faultLabel, DateTime raisedAtUtc) => throw Broken();

        public void CloseFault(long faultId, DateTime clearedAtUtc) => throw Broken();

        public FaultRecord? GetOpenFault(string deviceType, string endpoint) => throw Broken();

        public IReadOnlyList<FaultRecord> GetFaults(string? deviceType, bool activeOnly, int limit) => throw Broken();

        public IReadOnlyList<FaultSummary> GetFaultSummary(string? deviceType) => throw Broken();

        public long RecordSetup(DeviceIdentity device, SetupAction action, string fileName, DateTime occurredAtUtc, IReadOnlyList<SetupValue> values) => throw Broken();

        public IReadOnlyList<SetupEvent> GetSetups(string? deviceType, int limit) => throw Broken();

        public SetupEventDetail? GetSetup(long eventId) => throw Broken();
    }
}
