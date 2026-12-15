using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;
using OT.Assessment.Shared;

namespace OT.Assessment.Consumer;

public sealed class WagerStore(IConfiguration configuration, ILogger<WagerStore> logger)
{
    public async Task SaveAsync(CasinoWager wager, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(configuration.GetConnectionString("Database"));
        await connection.OpenAsync(cancellationToken);
        var parameters = new DynamicParameters();
        parameters.Add("WagerId", wager.WagerId, DbType.Guid);
        parameters.Add("AccountId", wager.AccountId, DbType.Guid);
        parameters.Add("Username", wager.Username, DbType.String, size: 200);
        parameters.Add("GameName", wager.GameName, DbType.String, size: 200);
        parameters.Add("Provider", wager.Provider, DbType.String, size: 200);
        parameters.Add("Amount", wager.Amount, DbType.Decimal, precision: 29, scale: 16);
        parameters.Add("CreatedDateTime", wager.CreatedDateTime, DbType.DateTimeOffset);
        var command = new CommandDefinition("dbo.InsertCasinoWager", parameters,
            commandType: CommandType.StoredProcedure, cancellationToken: cancellationToken);
        try
        {
            await connection.ExecuteAsync(command);
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            logger.LogWarning("Wager {WagerId} was already saved; acknowledging redelivery.", wager.WagerId);
        }
    }
}
