// Microsoft Foundry: recurso (AIServices) + projeto + deploy dos modelos.
// Base da "fábrica de agentes": cada agente novo nasce dentro deste projeto,
// usando os mesmos modelos, a mesma identidade e a mesma observabilidade.

@description('Região. Brazil South tem os modelos GPT em GlobalStandard.')
param location string

@description('Prefixo dos nomes, ex.: payments-dev.')
param namePrefix string

param tags object

@description('''Modelos (formato OpenAI). Só modelos com cota já liberada em Brazil South (o gpt-5.4-mini tem cota zero).
- gpt-4.1-mini: agentes. Escolhido pela avaliação: chamou a tool 10/10 vezes; o gpt-5-mini parava em "vou verificar" sem chamar a tool em 37% a 50% das vezes (3 a 4 de 8).
- gpt-5-mini: juiz da avaliação (modelo diferente do avaliado).
capacity = milhares de tokens por minuto; só se paga o que for usado.''')
param models array = [
  { name: 'gpt-4.1-mini', version: '2025-04-14', capacity: 50 }
  { name: 'gpt-5-mini', version: '2025-08-07', capacity: 50 }
]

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

// Uma operação por vez no recurso (batchSize 1, depois do projeto): em paralelo, o Azure recusa
// com "Another operation is in progress".
@batchSize(1)
resource modelDeployments 'Microsoft.CognitiveServices/accounts/deployments@2025-06-01' = [for m in models: {
  parent: account
  name: m.name
  dependsOn: [
    project
  ]
  sku: {
    name: 'GlobalStandard'
    capacity: m.capacity
  }
  properties: {
    model: {
      format: 'OpenAI'
      name: m.name
      version: m.version
    }
    versionUpgradeOption: 'OnceNewDefaultVersionAvailable'
  }
}]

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

@description('Object ID da identidade do pipeline (service connection): avalia e publica agentes. Vazio = sem acesso.')
param automationObjectId string = ''

resource automationAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(automationObjectId)) {
  scope: account
  name: guid(account.id, automationObjectId, foundryUserRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', foundryUserRoleId)
    principalId: automationObjectId
    principalType: 'ServicePrincipal'
  }
}

@description('Object ID da identidade do API Management: o chat da lojinha conversa com os agentes por ela. Vazio = sem acesso.')
param chatGatewayObjectId string = ''

resource chatGatewayAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(chatGatewayObjectId)) {
  scope: account
  name: guid(account.id, chatGatewayObjectId, foundryUserRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', foundryUserRoleId)
    principalId: chatGatewayObjectId
    principalType: 'ServicePrincipal'
  }
}

output accountName string = account.name
output projectName string = project.name
output projectEndpoint string = 'https://${accountName}.services.ai.azure.com/api/projects/${project.name}'
output modelDeploymentNames array = [for (m, i) in models: modelDeployments[i].name]
