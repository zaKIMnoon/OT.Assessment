IF OBJECT_ID(N'dbo.CasinoWager', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.CasinoWager (
        WagerId uniqueidentifier NOT NULL CONSTRAINT PK_CasinoWager PRIMARY KEY NONCLUSTERED,
        AccountId uniqueidentifier NOT NULL,
        Username nvarchar(200) NOT NULL,
        GameName nvarchar(200) NOT NULL,
        Provider nvarchar(200) NOT NULL,
        Amount decimal(29, 16) NOT NULL CONSTRAINT CK_CasinoWager_Amount CHECK (Amount >= 0),
        CreatedDateTime datetimeoffset(7) NOT NULL
    );
END;
GO
