CREATE OR ALTER PROCEDURE dbo.GetPlayerWagers
    @AccountId uniqueidentifier,
    @Offset bigint,
    @PageSize int
AS
BEGIN
    SET NOCOUNT ON;

    SELECT COUNT_BIG(*) 
    FROM dbo.CasinoWager WHERE AccountId = @AccountId;
    
    SELECT WagerId, GameName AS Game, Provider, Amount, CreatedDateTime AS CreatedDate
    FROM dbo.CasinoWager WHERE AccountId = @AccountId
    ORDER BY CreatedDateTime DESC, WagerId DESC
    OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY;
END;
GO
