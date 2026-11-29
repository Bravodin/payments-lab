targetScope = 'subscription'

@description('Ambiente de destino.')
@allowed([
  'dev'
  'qa'
  'prod'
])
param environment string

@description('Região dos recursos.')
param location string = 'brazilsouth'

@description('Nome da carga de trabalho, usado nos nomes dos recursos.')
@minLength(3)
@maxLength(12)
param workload string = 'payments'

@description('Espaço de endereços da VNet do ambiente.')
param addressPrefix string

@description('Subnet dos nós do AKS.')
param aksSubnetPrefix string

@description('Subnet dos private endpoints.')
param privateEndpointsSubnetPrefix string

@description('Nome do administrador Microsoft Entra do SQL (usuário ou grupo).')
param sqlEntraAdminLogin string

@description('Object ID do administrador Microsoft Entra do SQL.')
param sqlEntraAdminObjectId string

@description('Tipo do administrador do SQL: User ou Group.')
@allowed([
  'User'
  'Group'
])
param sqlEntraAdminType string = 'User'

@description('vCores máximos do banco serverless.')
param sqlMaxVCores int = 1

@description('Minutos sem uso até o banco pausar.')
param sqlAutoPauseDelayMinutes int = 60

var namePrefix = '${workload}-${environment}'
var tags = {
  workload: workload
  environment: environment
  managedBy: 'bicep'
}

resource resourceGroup 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: 'rg-${namePrefix}'
  location: location
  tags: tags
}

module workloadResources 'modules/workload.bicep' = {
  name: 'workload-${environment}'
  scope: resourceGroup
  params: {
    location: location
    namePrefix: namePrefix
    tags: tags
    addressPrefix: addressPrefix
    aksSubnetPrefix: aksSubnetPrefix
    privateEndpointsSubnetPrefix: privateEndpointsSubnetPrefix
    sqlEntraAdminLogin: sqlEntraAdminLogin
    sqlEntraAdminObjectId: sqlEntraAdminObjectId
    sqlEntraAdminType: sqlEntraAdminType
    sqlMaxVCores: sqlMaxVCores
    sqlAutoPauseDelayMinutes: sqlAutoPauseDelayMinutes
  }
}

output resourceGroupName string = resourceGroup.name
output vnetName string = workloadResources.outputs.vnetName
output sqlServerFqdn string = workloadResources.outputs.sqlServerFqdn
output sqlDatabaseName string = workloadResources.outputs.sqlDatabaseName
