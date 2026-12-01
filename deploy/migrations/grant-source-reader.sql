-- Leitura de uma fonte pela carga do Analytics (ADR 0017): só SELECT, e só nas tabelas que
-- a carga lê. Sem db_datareader: a identidade não vê o outbox nem nada que surgir depois.
-- Mesmo mecanismo do grant-api-user.sql (WITH SID + TYPE = E, sem consultar o Graph).
-- $(Tables): lista separada por vírgula, ex.: dbo.Orders,dbo.OrderItems

IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'$(ApiUser)')
BEGIN
    DECLARE @sid varbinary(16) = CAST(CAST(N'$(ApiClientId)' AS uniqueidentifier) AS varbinary(16));
    DECLARE @create nvarchar(max) =
        N'CREATE USER ' + QUOTENAME(N'$(ApiUser)') + N' WITH SID = ' + CONVERT(nvarchar(64), @sid, 1) + N', TYPE = E;';
    EXEC (@create);
    PRINT N'Usuário $(ApiUser) criado.';
END

DECLARE @grants nvarchar(max) = N'';
SELECT @grants += N'GRANT SELECT ON ' + QUOTENAME(PARSENAME(TRIM(value), 2)) + N'.' + QUOTENAME(PARSENAME(TRIM(value), 1))
    + N' TO ' + QUOTENAME(N'$(ApiUser)') + N';'
FROM STRING_SPLIT(N'$(Tables)', N',');
EXEC (@grants);
PRINT N'SELECT concedido a $(ApiUser) em: $(Tables)';
GO
