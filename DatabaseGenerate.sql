IF DB_ID(N'OT_Assessment_DB') IS NULL
    CREATE DATABASE OT_Assessment_DB;
GO

USE OT_Assessment_DB;
GO

:r Database/Tables/CasinoWager.sql
:r Database/Indexes/CasinoWager.sql
:r Database/StoredProcedures/GetPlayerWagers.sql
:r Database/StoredProcedures/GetTopSpenders.sql
:r Database/StoredProcedures/InsertCasinoWager.sql
