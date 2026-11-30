// Microsoft Foundry: recurso (AIServices) + projeto + deploy do modelo.
// Base da "fábrica de agentes": cada agente novo nasce dentro deste projeto,
// usando o mesmo modelo, a mesma identidade e a mesma observabilidade.

@description('Região. Brazil South tem os modelos GPT em GlobalStandard.')
param location string

@description('Prefixo dos nomes, ex.: payments-dev.')
param namePrefix string

param tags object

@description('Modelo do agente (formato OpenAI). Só modelos com cota já liberada em Brazil South: gpt-5-mini ou gpt-4.1-mini (o gpt-5.4-mini tem cota zero nesta assinatura).')
param modelName string = 'gpt-5-mini'

@description('Versão do modelo.')
param modelVersion string = '2025-08-07'

@description('Capacidade em milhares de tokens por minuto. Só se paga o que for usado.')
param modelCapacity int = 50

@description('Object ID de quem pode usar os agentes e o modelo (grupo de administradores do ambiente).')
param developersObjectId string

@description('Tipo do principal acima.')
@allowed([
  'User'
  'Group'
])
param developersPrincipalType string = 'Group'

// Nome global (vira subdomínio): sufixo determinístico para não colidir.
var accountName = 'ais-${namePrefix}-${take(uniqueString(resourceGroup().id), 6)}'

resource account 'Microsoft.CognitiveServices/accounts@2025-06-01' = {
  name: accountName
  location: location
  tags: tags
  kind: 'AIServices'
  sku: {
    name: 'S0'
  }
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    customSubDomainName: accountName
    // Só Entra ID: nenhuma chave de API para vazar (mesma regra do SQL e do App Insights).
    disableLocalAuth: true
    allowProjectManagement: true
    publicNetworkAccess: 'Enabled'
  }
}

resource project 'Microsoft.CognitiveServices/accounts/projects@2025-06-01' = {
  parent: account
  name: 'proj-${namePrefix}-agents'
  location: location
  tags: tags
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    displayName: 'Payments Lab: fábrica de agentes'
    description: 'Agentes do Payments Lab (suporte, operações).'
  }
}

resource model 'Microsoft.CognitiveServices/accounts/deployments@2025-06-01' = {
  parent: account
  name: modelName
  // Uma operação por vez no recurso: em paralelo com o projeto, o Azure recusa ("Another operation is in progress").
  dependsOn: [
    project
  ]
  sku: {
    name: 'GlobalStandard'
    capacity: modelCapacity
  }
  properties: {
    model: {
      format: 'OpenAI'
      name: modelName
      version: modelVersion
    }
    versionUpgradeOption: 'OnceNewDefaultVersionAvailable'
  }
}

// Foundry User (antigo Azure AI User): criar e executar agentes e chamar o modelo, sem administrar o recurso.
var foundryUserRoleId = '53ca6127-db72-4b80-b1b0-d745d6d5456d'

resource developersAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: account
  name: guid(account.id, developersObjectId, foundryUserRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', foundryUserRoleId)
    principalId: developersObjectId
    principalType: developersPrincipalType
  }
}

output accountName string = account.name
output projectName string = project.name
output projectEndpoint string = 'https://${accountName}.services.ai.azure.com/api/projects/${project.name}'
output modelDeploymentName string = model.name
