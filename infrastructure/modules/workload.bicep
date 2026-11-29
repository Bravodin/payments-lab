// Recursos de um ambiente, dentro do resource group dele.

param location string
param namePrefix string
param tags object

param addressPrefix string
param aksSubnetPrefix string
param privateEndpointsSubnetPrefix string

param sqlEntraAdminLogin string
param sqlEntraAdminObjectId string
param sqlEntraAdminType string
param sqlMaxVCores int
param sqlAutoPauseDelayMinutes int

module network 'network.bicep' = {
  name: 'network'
  params: {
    location: location
    namePrefix: namePrefix
    addressPrefix: addressPrefix
    aksSubnetPrefix: aksSubnetPrefix
    privateEndpointsSubnetPrefix: privateEndpointsSubnetPrefix
    tags: tags
  }
}

module sql 'sql.bicep' = {
  name: 'sql'
  params: {
    location: location
    namePrefix: namePrefix
    entraAdminLogin: sqlEntraAdminLogin
    entraAdminObjectId: sqlEntraAdminObjectId
    entraAdminType: sqlEntraAdminType
    privateEndpointsSubnetId: network.outputs.privateEndpointsSubnetId
    vnetId: network.outputs.vnetId
    maxVCores: sqlMaxVCores
    autoPauseDelayMinutes: sqlAutoPauseDelayMinutes
    tags: tags
  }
}

output vnetName string = network.outputs.vnetName
output sqlServerFqdn string = sql.outputs.serverFqdn
output sqlDatabaseName string = sql.outputs.databaseName
