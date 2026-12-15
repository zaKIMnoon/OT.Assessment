using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OT.Assessment.App;
using OT.Assessment.Consumer;
using OT.Assessment.Shared;
using Xunit;

namespace OT.Assessment.Tests;

public sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OT_ASSESSMENT_SQL_TEST_CONNECTION")))
            Skip = "Run test\\sql-get-tests.ps1 to use an isolated SQL Server database.";
    }
}

public class SqlIntegrationTests
{
    [SqlServerFact]
    public async Task StoredProceduresPreservePrecisionOrderingAndDuplicateHandling()
    {
        var connectionString = Environment.GetEnvironmentVariable("OT_ASSESSMENT_SQL_TEST_CONNECTION")!;
        var database = new SqlConnectionStringBuilder(connectionString).InitialCatalog;
        if (!database.StartsWith("OT_Assessment_Test_", StringComparison.Ordinal))
            throw new InvalidOperationException("SQL integration tests require an isolated OT_Assessment_Test_ database.");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Database"] = connectionString
        }).Build();
        var store = new WagerStore(configuration, NullLogger<WagerStore>.Instance);
        var queries = new PlayerQueries(configuration);
        var accountId = Guid.NewGuid();
        var first = new CasinoWager(Guid.NewGuid(), accountId, "older", "game 1", "provider",
            123456789012.1234567890123456m, DateTimeOffset.Parse("2025-01-01T10:00:00+02:00"));
        var second = new CasinoWager(Guid.NewGuid(), accountId, "newer", "game 2", "provider",
            0.0000000000000001m, DateTimeOffset.Parse("2025-01-02T10:00:00+02:00"));
        var invalid = second with { WagerId = Guid.NewGuid(), Amount = -1m };

        await store.SaveAsync(first, default);
        await store.SaveAsync(second, default);
        await store.SaveAsync(first with { Username = "duplicate" }, default);
        await Assert.ThrowsAsync<SqlException>(() => store.SaveAsync(invalid, default));

        var page = await queries.GetWagersAsync(accountId, 1, 1, default);
        Assert.Equal(2, page.Total);
        Assert.Equal(2, page.TotalPages);
        var newest = Assert.Single(page.Data);
        Assert.Equal(second.WagerId, newest.WagerId);
        Assert.Equal(second.Amount, newest.Amount);
        Assert.Equal(second.CreatedDateTime, newest.CreatedDate);

        var older = Assert.Single((await queries.GetWagersAsync(accountId, 2, 1, default)).Data);
        Assert.Equal(first.WagerId, older.WagerId);
        Assert.Equal(first.Amount, older.Amount);
        Assert.Equal(first.GameName, older.Game);
        Assert.Equal(first.CreatedDateTime, older.CreatedDate);

        var spender = Assert.Single(await queries.GetTopSpendersAsync(1000, default),
            player => player.AccountId == accountId);
        Assert.Equal("newer", spender.Username);
        Assert.Equal(first.Amount + second.Amount, spender.TotalAmountSpend);
    }
}
