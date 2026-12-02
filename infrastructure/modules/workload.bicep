// Recursos de um ambiente, dentro do resource group dele.

param location string
param namePrefix string
param environment string
param workload string
param tags object

param addressPrefix string
param aksSubnetPrefix string
param privateEndpointsSubnetPrefix string

param sqlEntraAdminLogin string
param sqlEntraAdminObjectId string
param sqlEntraAdminType string
param sqlMaxVCores int
param sqlAutoPauseDelayMinutes int

param aksNodeVmSize string
param aksNodeCount int

@description('Registry compartilhado (rg-<workload>-shared).')
param acrName string

@description('E-mail dos alertas. Vazio = sem alertas.')
param alertEmail string = ''

@description('URL do ingress (ex.: http://1.2.3.4) para o API Management. Vazio = sem API Management.')
param apiBackendUrl string = ''

@description('Domínio próprio da lojinha (vazio = só o endereço do Azure).')
param storefrontCustomDomain string = ''

@description('E-mail do publicador do API Management.')
param apimPublisherEmail string = 'admin@example.com'

@description('Namespace do Kubernetes onde rodam as APIs.')
param kubernetesNamespace string = 'payments'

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

module aks 'aks.bicep' = {
  name: 'aks'
  params: {
    location: location
    namePrefix: namePrefix
    aksSubnetId: network.outputs.aksSubnetId
    nodeVmSize: aksNodeVmSize
    nodeCount: aksNodeCount
    tags: tags
  }
}

module acrPull 'acr-pull.bicep' = {
  name: 'acr-pull-${environment}'
  scope: resourceGroup('rg-${workload}-shared')
  params: {
    acrName: acrName
    principalId: aks.outputs.kubeletObjectId
  }
}

module identities 'workload-identities.bicep' = {
  name: 'workload-identities'
  params: {
    location: location
    namePrefix: namePrefix
    environment: environment
    workload: workload
    oidcIssuerUrl: aks.outputs.oidcIssuerUrl
    namespace: kubernetesNamespace
    tags: tags
  }
}


module keyVault 'keyvault.bicep' = {
  name: 'keyvault'
  params: {
    location: location
    workload: workload
    environment: environment
    privateEndpointsSubnetId: network.outputs.privateEndpointsSubnetId
    vnetId: network.outputs.vnetId
    apiPrincipalId: identities.outputs.apiPrincipalId
    tags: tags
  }
}


module monitoring 'monitoring.bicep' = {
  name: 'monitoring'
  params: {
    location: location
    namePrefix: namePrefix
    apiPrincipalId: identities.outputs.apiPrincipalId
    salesPrincipalId: identities.outputs.salesPrincipalId
    analyticsPrincipalId: identities.outputs.analyticsPrincipalId
    alertEmail: alertEmail
    tags: tags
  }
}


module serviceBus 'servicebus.bicep' = {
  name: 'servicebus'
  params: {
    location: location
    namePrefix: namePrefix
    paymentsPrincipalId: identities.outputs.apiPrincipalId
    salesPrincipalId: identities.outputs.salesPrincipalId
    tags: tags
  }
}


module email 'email.bicep' = {
  name: 'email'
  params: {
    namePrefix: namePrefix
    senderPrincipalId: identities.outputs.analyticsPrincipalId
    tags: tags
  }
}


module edge 'edge.bicep' = {
  name: 'edge'
  params: {
    namePrefix: namePrefix
    location: location
    backendUrl: apiBackendUrl
    publisherEmail: apimPublisherEmail
    storefrontCustomDomain: storefrontCustomDomain
    tags: tags
  }
}


output vnetName string = network.outputs.vnetName
output sqlServerFqdn string = sql.outputs.serverFqdn
output sqlDatabaseName string = sql.outputs.databaseName
output aksName string = aks.outputs.name
output apiIdentityName string = identities.outputs.apiIdentityName
output apiClientId string = identities.outputs.apiClientId
output migratorClientId string = identities.outputs.migratorClientId
output keyVaultName string = keyVault.outputs.name
output keyVaultUri string = keyVault.outputs.uri
output appInsightsName string = monitoring.outputs.appInsightsName
output serviceBusName string = serviceBus.outputs.name
output serviceBusNamespace string = serviceBus.outputs.fullyQualifiedNamespace
output salesClientId string = identities.outputs.salesClientId
output analyticsClientId string = identities.outputs.analyticsClientId
output analyticsDatabaseName string = sql.outputs.analyticsDatabaseName
output storefrontName string = edge.outputs.storefrontName
output storefrontUrl string = edge.outputs.storefrontUrl
output apiUrl string = edge.outputs.apiUrl
output apimName string = edge.outputs.apimName
output apimPrincipalId string = edge.outputs.apimPrincipalId
output emailEndpoint string = email.outputs.endpoint
output emailSender string = email.outputs.sender
