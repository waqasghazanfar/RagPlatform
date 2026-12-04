-- Prepares the AdventureWorks2022 sample database as LocalRag's ingestion and SQL-tool test source.
-- Run by scripts/005-start-adventureworks.ps1 through sqlcmd as sa; safe to run again.
-- sqlcmd variables (read from environment variables): BackupPath, ReaderPassword.
:on error exit
SET NOCOUNT ON;
GO

IF DB_ID(N'AdventureWorks2022') IS NULL
BEGIN
    PRINT 'Restoring AdventureWorks2022...';
    RESTORE DATABASE AdventureWorks2022 FROM DISK = N'$(BackupPath)'
    WITH MOVE N'AdventureWorks2022' TO N'/var/opt/mssql/data/AdventureWorks2022.mdf',
         MOVE N'AdventureWorks2022_log' TO N'/var/opt/mssql/data/AdventureWorks2022_log.ldf',
         RECOVERY, STATS = 25;
END
GO

-- The target environment is SQL Server 2012: test with its query behaviour.
ALTER DATABASE AdventureWorks2022 SET COMPATIBILITY_LEVEL = 110;
GO

IF NOT EXISTS (SELECT 1 FROM sys.change_tracking_databases WHERE database_id = DB_ID(N'AdventureWorks2022'))
    ALTER DATABASE AdventureWorks2022 SET CHANGE_TRACKING = ON (CHANGE_RETENTION = 7 DAYS, AUTO_CLEANUP = ON);
GO

USE AdventureWorks2022;
GO

-- Tables mapped in src/LocalRag.Ingestion.Worker/appsettings.AdventureWorks.json.
IF NOT EXISTS (SELECT 1 FROM sys.change_tracking_tables WHERE object_id = OBJECT_ID(N'Production.ProductDescription'))
    ALTER TABLE Production.ProductDescription ENABLE CHANGE_TRACKING;
IF NOT EXISTS (SELECT 1 FROM sys.change_tracking_tables WHERE object_id = OBJECT_ID(N'Production.ProductReview'))
    ALTER TABLE Production.ProductReview ENABLE CHANGE_TRACKING;
IF NOT EXISTS (SELECT 1 FROM sys.change_tracking_tables WHERE object_id = OBJECT_ID(N'Production.ProductModel'))
    ALTER TABLE Production.ProductModel ENABLE CHANGE_TRACKING;
IF NOT EXISTS (SELECT 1 FROM sys.change_tracking_tables WHERE object_id = OBJECT_ID(N'HumanResources.JobCandidate'))
    ALTER TABLE HumanResources.JobCandidate ENABLE CHANGE_TRACKING;
GO

-- Read-only login shared by ingestion and the SQL tools in this test setup; production uses one
-- least-privilege login per process.
IF SUSER_ID(N'localrag_reader') IS NULL
    CREATE LOGIN localrag_reader WITH PASSWORD = N'$(ReaderPassword)', CHECK_POLICY = ON, DEFAULT_DATABASE = AdventureWorks2022;
ELSE
    ALTER LOGIN localrag_reader WITH PASSWORD = N'$(ReaderPassword)';
GO

IF USER_ID(N'localrag_reader') IS NULL
    CREATE USER localrag_reader FOR LOGIN localrag_reader;
ALTER ROLE db_datareader ADD MEMBER localrag_reader;
GRANT VIEW CHANGE TRACKING ON OBJECT::Production.ProductDescription TO localrag_reader;
GRANT VIEW CHANGE TRACKING ON OBJECT::Production.ProductReview TO localrag_reader;
GRANT VIEW CHANGE TRACKING ON OBJECT::Production.ProductModel TO localrag_reader;
GRANT VIEW CHANGE TRACKING ON OBJECT::HumanResources.JobCandidate TO localrag_reader;
GO

PRINT 'AdventureWorks2022 is ready for LocalRag.';
GO
