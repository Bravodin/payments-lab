@description('Região dos recursos.')
param location string

@description('Prefixo usado nos nomes (ex.: payments-dev).')
param namePrefix string

@description('Nome de exibição do administrador Microsoft Entra do SQL (usuário ou grupo).')
param entraAdminLogin string

@description('Object ID do administrador Microsoft Entra do SQL.')
param entraAdminObjectId string

@description('Tipo do administrador: User ou Group.')
@allowed([
  'User'
  'Group'
])
param entraAdminType string = 'User'

@description('Subnet onde fica o private endpoint do SQL.')
param privateEndpointsSubnetId string

@description('VNet ligada à zona de DNS privada.')
param vnetId string

@description('vCores máximos do banco serverless.')
param maxVCores int = 1

@description('Minutos sem uso até o banco pausar (0 = nunca pausa).')
param autoPauseDelayMinutes int = 60

param tags object

// Nome global único: o SQL vira <nome>.database.windows.net.
var serverName = toLower('sql-${namePrefix}-${uniqueString(resourceGroup().id)}')
var privateDnsZoneName = 'privatelink${environment().suffixes.sqlServerHostname}'

resource sqlServer 'Microsoft.Sql/servers@2023-08-01-preview' = {
  name: serverName
  location: location
  tags: tags
  properties: {
    // Sem acesso pela internet: só pelo private endpoint, dentro da VNet.
    publicNetworkAccess: 'Disabled'
    minimalTlsVersion: '1.2'
    administrators: {
      administratorType: 'ActiveDirectory'
      login: entraAdminLogin
      sid: entraAdminObjectId
      principalType: entraAdminType
      tenantId: subscription().tenantId
      // Sem usuário e senha SQL: só identidades do Microsoft Entra.
      azureADOnlyAuthentication: true
    }
  }
}

// A propriedade "administrators" do servidor só vale na criação.
// Estes recursos filhos mantêm o administrador e o "só Entra" em dia depois disso.
resource entraAdmin 'Microsoft.Sql/servers/administrators@2023-08-01-preview' = {
  parent: sqlServer
  name: 'ActiveDirectory'
  properties: {
    administratorType: 'ActiveDirectory'
    login: entraAdminLogin
    sid: entraAdminObjectId
    tenantId: subscription().tenantId
  }
}

resource entraOnlyAuth 'Microsoft.Sql/servers/azureADOnlyAuthentications@2023-08-01-preview' = {
  parent: sqlServer
  name: 'Default'
  properties: {
    azureADOnlyAuthentication: true
  }
  dependsOn: [
    entraAdmin
  ]
}

resource database 'Microsoft.Sql/servers/databases@2023-08-01-preview' = {
  parent: sqlServer
  name: 'Payments'
  location: location
  tags: tags
  sku: {
    // Serverless: cobra por segundo de uso e pausa sozinho quando ocioso.
    name: 'GP_S_Gen5'
    tier: 'GeneralPurpose'
    family: 'Gen5'
    capacity: maxVCores
  }
  properties: {
    autoPauseDelay: autoPauseDelayMinutes
    minCapacity: json('0.5')
    maxSizeBytes: 34359738368 // 32 GB
    zoneRedundant: false
    requestedBackupStorageRedundancy: 'Local'
  }
}

// Banco próprio da Sales.Api (nada compartilhado com o banco da Payments).
resource salesDatabase 'Microsoft.Sql/servers/databases@2023-08-01-preview' = {
  parent: sqlServer
  name: 'Sales'
  location: location
  tags: tags
  sku: {
    name: 'GP_S_Gen5'
    tier: 'GeneralPurpose'
    family: 'Gen5'
    capacity: maxVCores
  }
  properties: {
    autoPauseDelay: autoPauseDelayMinutes
    minCapacity: json('0.5')
    maxSizeBytes: 34359738368 // 32 GB
    zoneRedundant: false
    requestedBackupStorageRedundancy: 'Local'
  }
}

// Warehouse do Analytics (ADR 0017): banco próprio, alimentado pela carga a partir de
// Sales e Payments. Mesmo SKU serverless: pausa sozinho quando ninguém consulta.
resource analyticsDatabase 'Microsoft.Sql/servers/databases@2023-08-01-preview' = {
  parent: sqlServer
  name: 'Analytics'
  location: location
  tags: tags
  sku: {
    name: 'GP_S_Gen5'
    tier: 'GeneralPurpose'
    family: 'Gen5'
    capacity: maxVCores
  }
  properties: {
    autoPauseDelay: autoPauseDelayMinutes
    minCapacity: json('0.5')
    maxSizeBytes: 34359738368 // 32 GB
    zoneRedundant: false
    requestedBackupStorageRedundancy: 'Local'
  }
}

resource privateDnsZone 'Microsoft.Network/privateDnsZones@2024-06-01' = {
  name: privateDnsZoneName
  location: 'global'
  tags: tags
}

// Dentro da VNet, <servidor>.database.windows.net resolve para o IP privado.
resource dnsVnetLink 'Microsoft.Network/privateDnsZones/virtualNetworkLinks@2024-06-01' = {
  parent: privateDnsZone
  name: 'link-${namePrefix}'
  location: 'global'
  tags: tags
  properties: {
    registrationEnabled: false
    virtualNetwork: {
      id: vnetId
    }
  }
}

resource privateEndpoint 'Microsoft.Network/privateEndpoints@2024-05-01' = {
  name: 'pe-${serverName}'
  location: location
  tags: tags
  properties: {
    subnet: {
      id: privateEndpointsSubnetId
    }
    privateLinkServiceConnections: [
      {
        name: 'sql'
        properties: {
          privateLinkServiceId: sqlServer.id
          groupIds: [
            'sqlServer'
          ]
        }
      }
    ]
  }
}

resource privateDnsZoneGroup 'Microsoft.Network/privateEndpoints/privateDnsZoneGroups@2024-05-01' = {
  parent: privateEndpoint
  name: 'default'
  properties: {
    privateDnsZoneConfigs: [
      {
        name: 'sql'
        properties: {
          privateDnsZoneId: privateDnsZone.id
        }
      }
    ]
  }
}

output serverName string = sqlServer.name
output serverFqdn string = sqlServer.properties.fullyQualifiedDomainName
output databaseName string = database.name
output salesDatabaseName string = salesDatabase.name
output analyticsDatabaseName string = analyticsDatabase.name
