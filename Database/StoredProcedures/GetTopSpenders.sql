CREATE OR ALTER PROCEDURE dbo.GetTopSpenders
    @Count int
AS
BEGIN
    SET NOCOUNT ON;

    WITH Totals AS (
        SELECT AccountId, SUM(Amount) AS TotalAmountSpend
        FROM dbo.CasinoWager GROUP BY AccountId
    )
    SELECT TOP (@Count) totals.AccountId, latest.Username, totals.TotalAmountSpend
    FROM Totals AS totals
    CROSS APPLY (
        SELECT TOP (1) Username FROM dbo.CasinoWager AS wager
        WHERE wager.AccountId = totals.AccountId
        ORDER BY CreatedDateTime DESC, WagerId DESC
    ) AS latest
    ORDER BY totals.TotalAmountSpend DESC, totals.AccountId;
END;
GO
