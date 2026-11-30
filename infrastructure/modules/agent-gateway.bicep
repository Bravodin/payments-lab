// Gateway dos agentes no API Management: contrato próprio para as tools da fábrica de agentes.
// - /agents/orders/{id} -> /orders/{id} no ingress (somente leitura: só GET existe aqui).
// - 404 vira 200 {"found": false}: a tool OpenAPI do Foundry trata 4xx como falha e encerra a
//   conversa; com isso o agente consegue responder "não encontrei" ao cliente.
// - customerId sai da resposta: o agente só recebe o que precisa (minimização de dados).

@description('Nome do API Management existente (criado pelo módulo edge).')
param apimName string

@description('URL do ingress do AKS (ex.: http://1.2.3.4).')
param backendUrl string

resource apim 'Microsoft.ApiManagement/service@2023-05-01-preview' existing = {
  name: apimName
}

resource agentsApi 'Microsoft.ApiManagement/service/apis@2023-05-01-preview' = {
  parent: apim
  name: 'agents'
  properties: {
    displayName: 'Payments Lab - tools dos agentes'
    path: 'agents'
    protocols: [
      'https'
    ]
    serviceUrl: backendUrl
    subscriptionRequired: false
  }
}

resource getOrder 'Microsoft.ApiManagement/service/apis/operations@2023-05-01-preview' = {
  parent: agentsApi
  name: 'get-order'
  properties: {
    displayName: 'Consultar pedido (agentes)'
    method: 'GET'
    urlTemplate: '/orders/{id}'
    templateParameters: [
      {
        name: 'id'
        type: 'string'
        required: true
      }
    ]
  }
}

resource getOrderPolicy 'Microsoft.ApiManagement/service/apis/operations/policies@2023-05-01-preview' = {
  parent: getOrder
  name: 'policy'
  properties: {
    format: 'rawxml'
    value: loadTextContent('agent-gateway-get-order.xml')
  }
}

output agentsApiUrl string = '${apim.properties.gatewayUrl}/agents'
