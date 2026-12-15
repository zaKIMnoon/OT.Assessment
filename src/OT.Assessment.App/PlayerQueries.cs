using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;

namespace OT.Assessment.App;

public record WagerSummary(Guid WagerId, string Game, string Provider, decimal Amount, DateTimeOffset CreatedDate);
public record WagerPage(IReadOnlyList<WagerSummary> Data, int Page, int PageSize, long Total, long TotalPages);
public record TopSpender(Guid AccountId, string Username, decimal TotalAmountSpend);

public interface IPlayerQueries
{
    Task<WagerPage> GetWagersAsync(Guid playerId, int page, int pageSize, CancellationToken cancellationToken);
    Task<IReadOnlyList<TopSpender>> GetTopSpendersAsync(int count, CancellationToken cancellationToken);
}

public sealed class PlayerQueries(IConfiguration configuration) : IPlayerQueries
{
    public async Task<WagerPage> GetWagersAsync(Guid playerId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var offset = ((long)page - 1) * pageSize;
        await using var connection = new SqlConnection(configuration.GetConnectionString("Database"));
        await connection.OpenAsync(cancellationToken);
        var command = new CommandDefinition("dbo.GetPlayerWagers",
            new { AccountId = playerId, Offset = offset, PageSize = pageSize },
            commandType: CommandType.StoredProcedure, cancellationToken: cancellationToken);
        using var results = await connection.QueryMultipleAsync(command);
        var total = await results.ReadSingleAsync<long>();
        var data = (await results.ReadAsync<WagerSummary>()).AsList();

        return new WagerPage(data, page, pageSize, total, (total + pageSize - 1) / pageSize);
    }

    public async Task<IReadOnlyList<TopSpender>> GetTopSpendersAsync(int count, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(configuration.GetConnectionString("Database"));
        await connection.OpenAsync(cancellationToken);
        var command = new CommandDefinition("dbo.GetTopSpenders", new { Count = count },
            commandType: CommandType.StoredProcedure, cancellationToken: cancellationToken);
        return (await connection.QueryAsync<TopSpender>(command)).AsList();
    }
}
