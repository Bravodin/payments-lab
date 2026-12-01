// Identidades das cargas no cluster:
// - API: identidade própria, no resource group do ambiente (só lê/escreve dados no SQL).
// - Job de migrations: identidade do resource group compartilhado (admin do SQL via grupo).

param location string
param namePrefix string
param environment string
param workload string
param oidcIssuerUrl string
param namespace string
param tags object

resource apiIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-${namePrefix}-api'
  location: location
  tags: tags
}

module apiCredential 'federated-credential.bicep' = {
  name: 'fic-api'
  params: {
    identityName: apiIdentity.name
    name: 'aks-${namePrefix}'
    issuerUrl: oidcIssuerUrl
    namespace: namespace
    serviceAccount: 'payments-api'
  }
}

resource salesIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-${namePrefix}-sales'
  location: location
  tags: tags
}

module salesCredential 'federated-credential.bicep' = {
  name: 'fic-sales'
  params: {
    identityName: salesIdentity.name
    name: 'aks-${namePrefix}'
    issuerUrl: oidcIssuerUrl
    namespace: namespace
    serviceAccount: 'sales-api'
  }
}

// Analytics.Api: escreve no banco Analytics e só lê (SELECT) as tabelas de origem.
resource analyticsIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-${namePrefix}-analytics'
  location: location
  tags: tags
}

module analyticsCredential 'federated-credential.bicep' = {
  name: 'fic-analytics'
  params: {
    identityName: analyticsIdentity.name
    name: 'aks-${namePrefix}'
    issuerUrl: oidcIssuerUrl
    namespace: namespace
    serviceAccount: 'analytics-api'
  }
  dependsOn: [
    salesCredential
  ]
}

var migratorIdentityName = 'id-${workload}-sql-migrator-${environment}'

module migratorCredential 'federated-credential.bicep' = {
  name: 'fic-migrator-${environment}'
  scope: resourceGroup('rg-${workload}-shared')
  params: {
    identityName: migratorIdentityName
    name: 'aks-${namePrefix}'
    issuerUrl: oidcIssuerUrl
    namespace: namespace
    serviceAccount: 'payments-migrator'
  }
}

resource migratorIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' existing = {
  name: migratorIdentityName
  scope: resourceGroup('rg-${workload}-shared')
}

output apiIdentityName string = apiIdentity.name
output apiClientId string = apiIdentity.properties.clientId
output apiPrincipalId string = apiIdentity.properties.principalId
output migratorClientId string = migratorIdentity.properties.clientId
output salesIdentityName string = salesIdentity.name
output salesClientId string = salesIdentity.properties.clientId
output salesPrincipalId string = salesIdentity.properties.principalId
output analyticsIdentityName string = analyticsIdentity.name
output analyticsClientId string = analyticsIdentity.properties.clientId
output analyticsPrincipalId string = analyticsIdentity.properties.principalId

