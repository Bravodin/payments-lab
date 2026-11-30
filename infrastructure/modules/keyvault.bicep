@description('Região dos recursos.')
param location string

@description('Nome da carga de trabalho (ex.: payments).')
param workload string

@description('Ambiente (dev, qa, prod).')
param environment string

@description('Subnet onde fica o private endpoint do cofre.')
param privateEndpointsSubnetId string

@description('VNet ligada à zona de DNS privada.')
param vnetId string

@description('Principal ID da identidade da API (recebe só leitura de segredos).')
param apiPrincipalId string

@description('Valor de demonstração da chave do provedor de pagamento. Gerado a cada deploy.')
@secure()
param demoPaymentProviderApiKey string = newGuid()

param tags object

// Nome com no máximo 24 caracteres, único no Azure e estável por resource group.
var vaultName = 'kv${workload}${environment}${take(uniqueString(resourceGroup().id), 6)}'
var privateDnsZoneName = 'privatelink.vaultcore.azure.net'
var secretsUserRoleId = '4633458b-17de-408a-b874-0445c86b69e6' // Key Vault Secrets User

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: vaultName
  location: location
  tags: tags
  properties: {
    tenantId: subscription().tenantId
    sku: {
      family: 'A'
      name: 'standard'
    }
    // Permissões pelo Azure RBAC (sem access policies).
    enableRbacAuthorization: true
    // Sem acesso pela internet: só pelo private endpoint, dentro da VNet.
    publicNetworkAccess: 'Disabled'
    networkAcls: {
      defaultAction: 'Deny'
      bypass: 'None'
    }
    // Lab: retenção mínima e sem purge protection, para o destroy/deploy
    // conseguir recriar o cofre (o pipeline faz purge no destroy).
    enableSoftDelete: true
    softDeleteRetentionInDays: 7
  }
}

// Escrita via Azure Resource Manager (plano de controle): funciona mesmo com o
// acesso público desligado. Valor de demonstração, só para provar o fluxo.
resource paymentProviderApiKey 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  // "--" vira ":" na configuração do .NET: PaymentProvider:ApiKey.
  name: 'PaymentProvider--ApiKey'
  properties: {
    value: demoPaymentProviderApiKey
    contentType: 'text/plain'
  }
}

resource apiSecretsUser 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(vault.id, apiPrincipalId, secretsUserRoleId)
  scope: vault
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', secretsUserRoleId)
    principalId: apiPrincipalId
    principalType: 'ServicePrincipal'
  }
}

resource privateDnsZone 'Microsoft.Network/privateDnsZones@2024-06-01' = {
  name: privateDnsZoneName
  location: 'global'
  tags: tags
}

resource dnsVnetLink 'Microsoft.Network/privateDnsZones/virtualNetworkLinks@2024-06-01' = {
  parent: privateDnsZone
  name: 'link-${workload}-${environment}'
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
  name: 'pe-${vaultName}'
  location: location
  tags: tags
  properties: {
    subnet: {
      id: privateEndpointsSubnetId
    }
    privateLinkServiceConnections: [
      {
        name: 'vault'
        properties: {
          privateLinkServiceId: vault.id
          groupIds: [
            'vault'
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
        name: 'vault'
        properties: {
          privateDnsZoneId: privateDnsZone.id
        }
      }
    ]
  }
}

output name string = vault.name
output uri string = vault.properties.vaultUri
