@description('Região dos recursos.')
param location string

@description('Prefixo usado nos nomes (ex.: payments-dev).')
param namePrefix string

@description('Principal ID da identidade da Payments.Api.')
param paymentsPrincipalId string

@description('Principal ID da identidade da Sales.Api.')
param salesPrincipalId string

param tags object

var senderRoleId = '69a216fc-b8fb-44d8-bc22-1f3c2cd27a39'   // Azure Service Bus Data Sender
var receiverRoleId = '4f6d3b9b-027b-4f4c-9142-0e5a2a2247e0' // Azure Service Bus Data Receiver

resource namespace 'Microsoft.ServiceBus/namespaces@2022-10-01-preview' = {
  // Nome global único: vira <nome>.servicebus.windows.net.
  name: 'sb-${namePrefix}-${take(uniqueString(resourceGroup().id), 6)}'
  location: location
  tags: tags
  sku: {
    // Basic: filas com dead-letter, custo por operação (centavos no volume do lab).
    // Private endpoint exigiria Premium (~US$ 670/mês): aqui o acesso é público,
    // mas SÓ com identidade do Entra (sem chave) e papéis por fila.
    name: 'Basic'
    tier: 'Basic'
  }
  properties: {
    disableLocalAuth: true
    minimumTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
  }
}

var queueProperties = {
  lockDuration: 'PT1M'
  maxDeliveryCount: 10
  defaultMessageTimeToLive: 'P7D'
  deadLetteringOnMessageExpiration: true
}

// Sales -> Payments: pedido de pagamento.
resource paymentRequests 'Microsoft.ServiceBus/namespaces/queues@2022-10-01-preview' = {
  parent: namespace
  name: 'payment-requests'
  properties: queueProperties
}

// Payments -> Sales: resultado do pagamento.
resource paymentResults 'Microsoft.ServiceBus/namespaces/queues@2022-10-01-preview' = {
  parent: namespace
  name: 'payment-results'
  properties: queueProperties
}

// Cada API só envia/recebe nas filas que usa (menor privilégio).
resource salesSendsRequests 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(paymentRequests.id, salesPrincipalId, senderRoleId)
  scope: paymentRequests
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', senderRoleId)
    principalId: salesPrincipalId
    principalType: 'ServicePrincipal'
  }
}

resource paymentsReceivesRequests 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(paymentRequests.id, paymentsPrincipalId, receiverRoleId)
  scope: paymentRequests
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', receiverRoleId)
    principalId: paymentsPrincipalId
    principalType: 'ServicePrincipal'
  }
}

resource paymentsSendsResults 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(paymentResults.id, paymentsPrincipalId, senderRoleId)
  scope: paymentResults
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', senderRoleId)
    principalId: paymentsPrincipalId
    principalType: 'ServicePrincipal'
  }
}

resource salesReceivesResults 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(paymentResults.id, salesPrincipalId, receiverRoleId)
  scope: paymentResults
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', receiverRoleId)
    principalId: salesPrincipalId
    principalType: 'ServicePrincipal'
  }
}

output name string = namespace.name
output fullyQualifiedNamespace string = '${namespace.name}.servicebus.windows.net'
