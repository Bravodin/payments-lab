// E-mail transacional (AB#69): Azure Communication Services com domínio gerenciado pelo Azure
// (DoNotReply@<guid>.azurecomm.net). A Analytics.Api envia com a própria identidade (Entra ID),
// sem connection string: só ela recebe o papel de envio neste recurso.

param namePrefix string
param tags object

@description('Principal (object id) da identidade da Analytics.Api, que envia os e-mails.')
param senderPrincipalId string

@description('Onde o Communication Services guarda os dados (em repouso).')
param dataLocation string = 'Brazil'

resource emailService 'Microsoft.Communication/emailServices@2023-04-01' = {
  name: 'ecs-${namePrefix}'
  location: 'global'
  tags: tags
  properties: {
    dataLocation: dataLocation
  }
}

resource domain 'Microsoft.Communication/emailServices/domains@2023-04-01' = {
  parent: emailService
  name: 'AzureManagedDomain'
  location: 'global'
  tags: tags
  properties: {
    domainManagement: 'AzureManaged'
    userEngagementTracking: 'Disabled'
  }
}

resource communication 'Microsoft.Communication/communicationServices@2023-04-01' = {
  name: 'acs-${namePrefix}-${uniqueString(resourceGroup().id)}'
  location: 'global'
  tags: tags
  properties: {
    dataLocation: dataLocation
    linkedDomains: [
      domain.id
    ]
  }
}

// Communication and Email Service Owner: permite enviar pelo Entra ID (sem chave de acesso).
var emailSenderRole = '09976791-48a7-449e-bb21-39d1a415f350'

resource senderRole 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: communication
  name: guid(communication.id, senderPrincipalId, emailSenderRole)
  properties: {
    principalId: senderPrincipalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', emailSenderRole)
  }
}

output endpoint string = 'https://${communication.properties.hostName}'
output sender string = 'DoNotReply@${domain.properties.mailFromSenderDomain}'
