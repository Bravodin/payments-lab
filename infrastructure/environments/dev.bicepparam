using '../main.bicep'

param environment = 'dev'
param location = 'brazilsouth'

// Uma faixa por ambiente, sem sobreposição (permite peering no futuro).
param addressPrefix = '10.10.0.0/16'
param aksSubnetPrefix = '10.10.0.0/22'
param privateEndpointsSubnetPrefix = '10.10.4.0/24'

// Administrador do SQL: vem de variáveis de ambiente, para não versionar IDs.
// Localmente: veja o README. No pipeline: variáveis do pipeline.
param sqlEntraAdminLogin = readEnvironmentVariable('SQL_ADMIN_LOGIN')
param sqlEntraAdminObjectId = readEnvironmentVariable('SQL_ADMIN_OBJECT_ID')
param sqlEntraAdminType = readEnvironmentVariable('SQL_ADMIN_TYPE', 'User')

// Alertas: e-mail vem de variável de ambiente (não versionado). Vazio = sem alertas.
param alertEmail = readEnvironmentVariable('ALERT_EMAIL', '')
