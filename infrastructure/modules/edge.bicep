// Borda pública da plataforma:
// - Static Web App: a lojinha (HTML + JavaScript), em HTTPS.
// - API Management (Consumption): HTTPS e CORS na frente do ingress do AKS
//   (a lojinha em https não pode chamar uma API em http: o navegador bloqueia).

@description('Prefixo usado nos nomes (ex.: payments-dev).')
param namePrefix string

@description('Região do API Management.')
param location string

@description('URL do ingress do AKS (ex.: http://1.2.3.4). Vazio = cria só a lojinha.')
param backendUrl string

@description('Domínio próprio da lojinha (ex.: lojinha.exemplo.com.br). Vazio = só o endereço do Azure.')
param storefrontCustomDomain string = ''

@description('E-mail do publicador do API Management (obrigatório pelo Azure; só recebe avisos do serviço).')
param publisherEmail string

param tags object

var suffix = take(uniqueString(resourceGroup().id), 6)
var customDomainOrigin = empty(storefrontCustomDomain) ? '' : '<origin>https://${storefrontCustomDomain}</origin>'

resource storefront 'Microsoft.Web/staticSites@2023-12-01' = {
  name: 'swa-${namePrefix}-storefront'
  // Static Web Apps não existe em brazilsouth; o conteúdo é servido por CDN global.
  location: 'eastus2'
  tags: tags
  sku: {
    name: 'Free'
    tier: 'Free'
  }
  properties: {}
}

resource apim 'Microsoft.ApiManagement/service@2023-05-01-preview' = if (!empty(backendUrl)) {
  name: 'apim-${namePrefix}-${suffix}'
  location: location
  tags: tags
  // Identidade gerenciada: o APIM fala com o Foundry (chat de suporte) sem chave.
  identity: {
    type: 'SystemAssigned'
  }
  sku: {
    // Consumption: paga por chamada (o primeiro milhão por mês é grátis), sobe em minutos.
    name: 'Consumption'
    capacity: 0
  }
  properties: {
    publisherEmail: publisherEmail
    publisherName: 'Payments Lab'
  }
}

resource api 'Microsoft.ApiManagement/service/apis@2023-05-01-preview' = if (!empty(backendUrl)) {
  parent: apim
  name: 'platform'
  properties: {
    displayName: 'Payments Lab'
    path: 'api'
    protocols: [
      'https'
    ]
    serviceUrl: backendUrl
    // Demonstração pública: sem chave de assinatura (a lojinha roda no navegador).
    subscriptionRequired: false
  }
}

// Repassa qualquer rota para o ingress: /api/orders -> /orders, /api/payments -> /payments.
var operations = [
  { name: 'get-all', method: 'GET' }
  { name: 'post-all', method: 'POST' }
  { name: 'options-all', method: 'OPTIONS' }
]

resource apiOperations 'Microsoft.ApiManagement/service/apis/operations@2023-05-01-preview' = [for op in operations: if (!empty(backendUrl)) {
  parent: api
  name: op.name
  properties: {
    displayName: '${op.method} /*'
    method: op.method
    urlTemplate: '/*'
  }
}]

resource apiPolicy 'Microsoft.ApiManagement/service/apis/policies@2023-05-01-preview' = if (!empty(backendUrl)) {
  parent: api
  name: 'policy'
  properties: {
    format: 'rawxml'
    // CORS só para a lojinha; Idempotency-Key precisa estar liberado no preflight.
    // X-Client-IP: IP real de quem chamou (sobrescreve o que vier do navegador). As APIs limitam
    // requisições por esse IP (ClientRateLimit), já que o Consumption não tem rate-limit-by-key.
    value: '<policies><inbound><base /><set-header name="X-Client-IP" exists-action="override"><value>@(context.Request.IpAddress)</value></set-header><cors allow-credentials="false"><allowed-origins><origin>https://${storefront.properties.defaultHostname}</origin>${customDomainOrigin}</allowed-origins><allowed-methods><method>GET</method><method>POST</method></allowed-methods><allowed-headers><header>Content-Type</header><header>Idempotency-Key</header></allowed-headers><expose-headers><header>Location</header></expose-headers></cors></inbound><backend><base /></backend><outbound><base /></outbound><on-error><base /></on-error></policies>'
  }
  dependsOn: [
    apiOperations
  ]
}

output apimName string = empty(backendUrl) ? '' : apim.name
output apimPrincipalId string = empty(backendUrl) ? '' : apim!.identity.principalId
output storefrontName string = storefront.name
output storefrontUrl string = 'https://${storefront.properties.defaultHostname}'
output apiUrl string = empty(backendUrl) ? '' : '${apim!.properties.gatewayUrl}/api'
