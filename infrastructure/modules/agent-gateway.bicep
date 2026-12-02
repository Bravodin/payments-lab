// Gateway dos agentes no API Management: contrato próprio para as tools da fábrica de agentes.
// - /agents/orders/{id} -> /orders/{id} no ingress (somente leitura: só GET existe aqui).
// - /agents/analytics/dashboard e /agents/analytics/sales-drivers -> Analytics (agente analista).
// - POST /agents/analytics/dashboard.xlsx/email -> envio do relatório (ação, só com confirmação).
// - 404 vira 200 {"found": false}: a tool OpenAPI do Foundry trata 4xx como falha e encerra a
//   conversa; com isso o agente consegue responder "não encontrei" ao cliente.
// - customerId sai da resposta: o agente só recebe o que precisa (minimização de dados).

@description('Nome do API Management existente (criado pelo módulo edge).')
param apimName string

@description('URL do ingress do AKS (ex.: http://1.2.3.4).')
param backendUrl string

@description('Endpoint do projeto do Foundry. Vazio = sem chat de suporte.')
param projectEndpoint string = ''

@description('Origens da lojinha liberadas no CORS do chat.')
param allowedOrigins array = []

@description('Agente que atende o chat da lojinha.')
param supportAgentName string = 'payments-support'

@description('Agente que atende o chat do dashboard executivo.')
param analystAgentName string = 'payments-analyst'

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

// Tools do agente analista (AB#66): só leitura, só dados agregados (nenhum dado de cliente).
// /agents/analytics/* -> /analytics/* no ingress; days e synthetic seguem na query string.
var analyticsQuery = [
  {
    name: 'days'
    type: 'integer'
    required: false
  }
  {
    name: 'synthetic'
    type: 'boolean'
    required: false
  }
]

resource getDashboard 'Microsoft.ApiManagement/service/apis/operations@2023-05-01-preview' = {
  parent: agentsApi
  name: 'get-dashboard'
  properties: {
    displayName: 'Dashboard executivo (agentes)'
    method: 'GET'
    urlTemplate: '/analytics/dashboard'
    request: {
      queryParameters: analyticsQuery
    }
  }
}

resource getSalesDrivers 'Microsoft.ApiManagement/service/apis/operations@2023-05-01-preview' = {
  parent: agentsApi
  name: 'get-sales-drivers'
  properties: {
    displayName: 'Direcionadores de vendas (agentes)'
    method: 'GET'
    urlTemplate: '/analytics/sales-drivers'
    request: {
      queryParameters: analyticsQuery
    }
  }
}

// Ação do agente analista (AB#71): enviar o relatório por e-mail. O agente só chama depois da
// confirmação do gestor (instruções + avaliação); a Analytics.Api valida o endereço e limita por hora.
resource sendReport 'Microsoft.ApiManagement/service/apis/operations@2023-05-01-preview' = {
  parent: agentsApi
  name: 'send-report'
  properties: {
    displayName: 'Enviar o relatório por e-mail (agentes)'
    method: 'POST'
    urlTemplate: '/analytics/dashboard.xlsx/email'
    request: {
      queryParameters: concat(analyticsQuery, [
        {
          name: 'lang'
          type: 'string'
          required: false
        }
      ])
    }
  }
}

resource sendReportPolicy 'Microsoft.ApiManagement/service/apis/operations/policies@2023-05-01-preview' = {
  parent: sendReport
  name: 'policy'
  properties: {
    format: 'rawxml'
    value: loadTextContent('agent-gateway-send-report.xml')
  }
}

// Chat de suporte da lojinha: navegador -> APIM -> agente no Foundry, com a identidade
// gerenciada do APIM (nenhum token no navegador). Ver support-chat-policy.xml.
resource supportApi 'Microsoft.ApiManagement/service/apis@2023-05-01-preview' = if (!empty(projectEndpoint)) {
  parent: apim
  name: 'support'
  properties: {
    displayName: 'Payments Lab - chat de suporte'
    path: 'support'
    protocols: [
      'https'
    ]
    serviceUrl: projectEndpoint
    subscriptionRequired: false
  }
}

resource chatOperation 'Microsoft.ApiManagement/service/apis/operations@2023-05-01-preview' = if (!empty(projectEndpoint)) {
  parent: supportApi
  name: 'chat'
  properties: {
    displayName: 'Conversar com o suporte'
    method: 'POST'
    urlTemplate: '/chat'
  }
}

var origins = join(map(allowedOrigins, o => '<origin>${o}</origin>'), '')

resource chatPolicy 'Microsoft.ApiManagement/service/apis/operations/policies@2023-05-01-preview' = if (!empty(projectEndpoint)) {
  parent: chatOperation
  name: 'policy'
  properties: {
    format: 'rawxml'
    value: replace(replace(replace(loadTextContent('support-chat-policy.xml'), '__ORIGINS__', origins), '__PROJECT_ENDPOINT__', projectEndpoint), '__AGENT_NAME__', supportAgentName)
  }
}

// Chat do agente analista no dashboard executivo (AB#66): mesmo desenho do chat de suporte,
// com o contexto do painel (período e histórico sintético) validado na política.
resource analystApi 'Microsoft.ApiManagement/service/apis@2023-05-01-preview' = if (!empty(projectEndpoint)) {
  parent: apim
  name: 'analyst'
  properties: {
    displayName: 'Payments Lab - agente analista'
    path: 'analyst'
    protocols: [
      'https'
    ]
    serviceUrl: projectEndpoint
    subscriptionRequired: false
  }
}

resource analystChatOperation 'Microsoft.ApiManagement/service/apis/operations@2023-05-01-preview' = if (!empty(projectEndpoint)) {
  parent: analystApi
  name: 'chat'
  properties: {
    displayName: 'Conversar com o analista'
    method: 'POST'
    urlTemplate: '/chat'
  }
}

resource analystChatPolicy 'Microsoft.ApiManagement/service/apis/operations/policies@2023-05-01-preview' = if (!empty(projectEndpoint)) {
  parent: analystChatOperation
  name: 'policy'
  properties: {
    format: 'rawxml'
    value: replace(replace(replace(loadTextContent('analyst-chat-policy.xml'), '__ORIGINS__', origins), '__PROJECT_ENDPOINT__', projectEndpoint), '__AGENT_NAME__', analystAgentName)
  }
}

output agentsApiUrl string = '${apim.properties.gatewayUrl}/agents'
