using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OT.Assessment.App;
using OT.Assessment.Shared;
using Xunit;

namespace OT.Assessment.Tests;

public class PlayerApiTests
{
    private static readonly Guid AccountId = Guid.Parse("5ac75fec-23e9-27d1-b660-179eee70003d");
    private static readonly Guid WagerId = Guid.Parse("aa6700eb-1a06-483e-9739-d293dc7a9383");

    private static object ValidPayload() => new
    {
        wagerId = WagerId,
        accountId = AccountId,
        Username = "Jay.Bernhard67",
        gameName = "Game",
        provider = "Provider",
        amount = 38273.974454660885m,
        createdDateTime = "2024-05-04T02:25:05.9906387+02:00",
        sessionData = "ignored"
    };

    [Fact]
    public async Task SwaggerUiAndOpenApiDocumentAreAvailable()
    {
        using var app = new TestApi();
        using var client = app.CreateClient();

        using var ui = await client.GetAsync("/swagger/index.html");
        Assert.Equal(HttpStatusCode.OK, ui.StatusCode);
        Assert.Contains("Swagger UI", await ui.Content.ReadAsStringAsync());

        using var document = await client.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, document.StatusCode);
        using var json = JsonDocument.Parse(await document.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("paths").TryGetProperty("/api/player/casinowager", out _));
    }

    [Fact]
    public async Task ValidWagerIsPublishedAndAccepted()
    {
        using var app = new TestApi();
        using var client = app.CreateClient();

        var response = await client.PostAsJsonAsync("/api/player/casinowager", ValidPayload());

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var wager = Assert.Single(app.Publisher.Published);
        Assert.Equal(WagerId, wager.WagerId);
        Assert.Equal(AccountId, wager.AccountId);
        Assert.Equal("Jay.Bernhard67", wager.Username);
        Assert.Equal(38273.974454660885m, wager.Amount);
    }

    [Fact]
    public async Task InvalidWagerIsRejectedWithoutPublishing()
    {
        using var app = new TestApi();
        using var client = app.CreateClient();

        var response = await client.PostAsJsonAsync("/api/player/casinowager", new
        {
            wagerId = WagerId,
            accountId = AccountId,
            username = " ",
            gameName = "Game",
            provider = "Provider",
            amount = 10,
            createdDateTime = "2024-05-04T02:25:05Z"
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(app.Publisher.Published);
    }

    [Fact]
    public async Task MalformedJsonIsRejectedWithoutPublishing()
    {
        using var app = new TestApi();
        using var client = app.CreateClient();
        using var body = new StringContent("{", Encoding.UTF8, "application/json");

        var response = await client.PostAsync("/api/player/casinowager", body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(app.Publisher.Published);
    }

    [Fact]
    public async Task PublishingFailureDoesNotReturnAcceptance()
    {
        using var app = new TestApi();
        app.Publisher.Fail = true;
        using var client = app.CreateClient();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.PostAsJsonAsync("/api/player/casinowager", ValidPayload()));

        Assert.Equal("Simulated publishing failure.", exception.Message);
        Assert.Empty(app.Publisher.Published);
    }

    [Fact]
    public async Task BrokerUnavailableReturnsRetryAfterWithoutAcceptance()
    {
        using var app = new TestApi();
        app.Publisher.Unavailable = true;
        using var client = app.CreateClient();

        using var response = await client.PostAsJsonAsync("/api/player/casinowager", ValidPayload());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(WagerPublisher.RetryAfterSeconds), response.Headers.RetryAfter?.Delta);
        Assert.Contains("same wagerId", await response.Content.ReadAsStringAsync());
        Assert.Empty(app.Publisher.Published);
    }

    [Fact]
    public async Task PlayerWagersReturnExpectedPageAndJsonShape()
    {
        using var app = new TestApi();
        var date = DateTimeOffset.Parse("2024-05-04T02:25:05+02:00");
        app.Queries.Page = new WagerPage([new WagerSummary(WagerId, "Game", "Provider", 12.5m, date)], 2, 1, 3, 3);
        using var client = app.CreateClient();

        var response = await client.GetAsync($"/api/player/{AccountId}/casino?page=2&pageSize=1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((AccountId, 2, 1), app.Queries.LastPageRequest);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        Assert.Equal(2, root.GetProperty("page").GetInt32());
        Assert.Equal(1, root.GetProperty("pageSize").GetInt32());
        Assert.Equal(3, root.GetProperty("total").GetInt64());
        Assert.Equal(3, root.GetProperty("totalPages").GetInt64());
        var wager = Assert.Single(root.GetProperty("data").EnumerateArray());
        Assert.Equal(WagerId, wager.GetProperty("wagerId").GetGuid());
        Assert.Equal("Game", wager.GetProperty("game").GetString());
        Assert.Equal("Provider", wager.GetProperty("provider").GetString());
        Assert.Equal(12.5m, wager.GetProperty("amount").GetDecimal());
        Assert.Equal(date, wager.GetProperty("createdDate").GetDateTimeOffset());
    }

    [Fact]
    public async Task PlayerWagersUseDefaultsAndReturnEmptyPage()
    {
        using var app = new TestApi();
        using var client = app.CreateClient();

        var response = await client.GetAsync($"/api/player/{AccountId}/casino");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((AccountId, 1, 10), app.Queries.LastPageRequest);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Empty(json.RootElement.GetProperty("data").EnumerateArray());
        Assert.Equal(0, json.RootElement.GetProperty("totalPages").GetInt64());
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("page=-1")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=1001")]
    [InlineData("page=not-a-number")]
    public async Task InvalidPagingIsRejectedWithoutQuerying(string query)
    {
        using var app = new TestApi();
        using var client = app.CreateClient();

        var response = await client.GetAsync($"/api/player/{AccountId}/casino?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(app.Queries.LastPageRequest);
    }

    [Fact]
    public async Task NonGuidPlayerIdDoesNotMatchTheRoute()
    {
        using var app = new TestApi();
        using var client = app.CreateClient();

        var response = await client.GetAsync("/api/player/not-a-guid/casino");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(app.Queries.LastPageRequest);
    }

    [Fact]
    public async Task MaximumPageSizeIsAccepted()
    {
        using var app = new TestApi();
        using var client = app.CreateClient();

        var response = await client.GetAsync($"/api/player/{AccountId}/casino?pageSize=1000");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((AccountId, 1, 1000), app.Queries.LastPageRequest);
    }

    [Fact]
    public async Task TopSpendersReturnExpectedJsonAndRequestedCount()
    {
        using var app = new TestApi();
        app.Queries.TopSpenders = [new TopSpender(AccountId, "player", 150m),
            new TopSpender(WagerId, "other", 100m)];
        using var client = app.CreateClient();

        var response = await client.GetAsync("/api/player/topSpenders?count=2");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, app.Queries.LastTopCount);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var players = json.RootElement.EnumerateArray().ToArray();
        Assert.Equal(2, players.Length);
        Assert.Equal(AccountId, players[0].GetProperty("accountId").GetGuid());
        Assert.Equal("player", players[0].GetProperty("username").GetString());
        Assert.Equal(150m, players[0].GetProperty("totalAmountSpend").GetDecimal());
        Assert.Equal(100m, players[1].GetProperty("totalAmountSpend").GetDecimal());
    }

    [Fact]
    public async Task TopSpendersUseDefaultCount()
    {
        using var app = new TestApi();
        using var client = app.CreateClient();

        var response = await client.GetAsync("/api/player/topSpenders");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(10, app.Queries.LastTopCount);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Empty(json.RootElement.EnumerateArray());
    }

    [Fact]
    public async Task MaximumTopCountIsAccepted()
    {
        using var app = new TestApi();
        using var client = app.CreateClient();

        var response = await client.GetAsync("/api/player/topSpenders?count=1000");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1000, app.Queries.LastTopCount);
    }

    [Fact]
    public async Task QueryFailureIsNotReportedAsAnEmptyResult()
    {
        using var app = new TestApi();
        app.Queries.Fail = true;
        using var client = app.CreateClient();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.GetAsync("/api/player/topSpenders"));

        Assert.Equal("Simulated query failure.", exception.Message);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1001")]
    [InlineData("not-a-number")]
    public async Task InvalidTopCountIsRejectedWithoutQuerying(string count)
    {
        using var app = new TestApi();
        using var client = app.CreateClient();

        var response = await client.GetAsync($"/api/player/topSpenders?count={count}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(app.Queries.LastTopCount);
    }

    private sealed class TestApi : WebApplicationFactory<Program>
    {
        public FakePublisher Publisher { get; } = new();
        public FakeQueries Queries { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IWagerPublisher>();
                services.RemoveAll<IPlayerQueries>();
                services.AddSingleton<IWagerPublisher>(Publisher);
                services.AddSingleton<IPlayerQueries>(Queries);
            });
        }
    }

    private sealed class FakePublisher : IWagerPublisher
    {
        public List<CasinoWager> Published { get; } = [];
        public bool Fail { get; set; }
        public bool Unavailable { get; set; }

        public Task PublishAsync(CasinoWager wager, CancellationToken cancellationToken)
        {
            if (Fail) throw new InvalidOperationException("Simulated publishing failure.");
            if (Unavailable) throw new BrokerUnavailableException("Simulated broker outage.");
            Published.Add(wager);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeQueries : IPlayerQueries
    {
        public WagerPage Page { get; set; } = new([], 1, 10, 0, 0);
        public IReadOnlyList<TopSpender> TopSpenders { get; set; } = [];
        public bool Fail { get; set; }
        public (Guid PlayerId, int Page, int PageSize)? LastPageRequest { get; private set; }
        public int? LastTopCount { get; private set; }

        public Task<WagerPage> GetWagersAsync(Guid playerId, int page, int pageSize, CancellationToken cancellationToken)
        {
            LastPageRequest = (playerId, page, pageSize);
            return Task.FromResult(Page);
        }

        public Task<IReadOnlyList<TopSpender>> GetTopSpendersAsync(int count, CancellationToken cancellationToken)
        {
            if (Fail) throw new InvalidOperationException("Simulated query failure.");
            LastTopCount = count;
            return Task.FromResult(TopSpenders);
        }
    }
}
