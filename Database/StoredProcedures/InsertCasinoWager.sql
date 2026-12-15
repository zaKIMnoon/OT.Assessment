CREATE OR ALTER PROCEDURE dbo.InsertCasinoWager
    @WagerId uniqueidentifier,
    @AccountId uniqueidentifier,
    @Username nvarchar(200),
    @GameName nvarchar(200),
    @Provider nvarchar(200),
    @Amount decimal(29, 16),
    @CreatedDateTime datetimeoffset(7)
AS
BEGIN
    SET NOCOUNT ON;

    INSERT INTO dbo.CasinoWager
        (WagerId, AccountId, Username, GameName, Provider, Amount, CreatedDateTime)
    VALUES
        (@WagerId, @AccountId, @Username, @GameName, @Provider, @Amount, @CreatedDateTime);
END;
GO
