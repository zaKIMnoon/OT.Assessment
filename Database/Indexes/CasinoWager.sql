IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE object_id = OBJECT_ID(N'dbo.CasinoWager')
      AND name = N'IX_CasinoWager_Account_Date'
)
BEGIN
    CREATE CLUSTERED INDEX IX_CasinoWager_Account_Date
        ON dbo.CasinoWager (AccountId, CreatedDateTime DESC, WagerId DESC);
END;
GO
