-- Usuário do banco para a identidade gerenciada da API.
-- WITH SID (client ID da identidade) + TYPE = E: cria o usuário sem o SQL
-- precisar consultar o Microsoft Graph.
-- A API só lê e escreve dados: não altera o schema (isso é papel das migrations).

IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'$(ApiUser)')
BEGIN
    DECLARE @sid varbinary(16) = CAST(CAST(N'$(ApiClientId)' AS uniqueidentifier) AS varbinary(16));
    DECLARE @sql nvarchar(max) =
        N'CREATE USER ' + QUOTENAME(N'$(ApiUser)') + N' WITH SID = ' + CONVERT(nvarchar(64), @sid, 1) + N', TYPE = E;';
    EXEC (@sql);
    PRINT N'Usuário $(ApiUser) criado.';
END
ELSE
    PRINT N'Usuário $(ApiUser) já existe.';

IF IS_ROLEMEMBER(N'db_datareader', N'$(ApiUser)') = 0
    ALTER ROLE db_datareader ADD MEMBER [$(ApiUser)];

IF IS_ROLEMEMBER(N'db_datawriter', N'$(ApiUser)') = 0
    ALTER ROLE db_datawriter ADD MEMBER [$(ApiUser)];
GO
