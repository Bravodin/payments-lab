targetScope = 'subscription'

@description('Ambiente de destino.')
@allowed([
  'dev'
  'qa'
  'prod'
])
param environment string

@description('Região dos recursos.')
param location string = 'brazilsouth'

@description('Nome da carga de trabalho, usado nos nomes dos recursos.')
@minLength(3)
@maxLength(12)
param workload string = 'payments'

@description('Espaço de endereços da VNet do ambiente.')
param addressPrefix string

@description('Subnet dos nós do AKS.')
param aksSubnetPrefix string

@description('Subnet dos private endpoints.')
param privateEndpointsSubnetPrefix string

@description('Nome do administrador Microsoft Entra do SQL (usuário ou grupo).')
param sqlEntraAdminLogin string

@description('Object ID do administrador Microsoft Entra do SQL.')
param sqlEntraAdminObjectId string

@description('Tipo do administrador do SQL: User ou Group.')
@allowed([
  'User'
  'Group'
])
param sqlEntraAdminType string = 'User'

@description('vCores máximos do banco serverless.')
param sqlMaxVCores int = 1

@description('Minutos sem uso até o banco pausar.')
param sqlAutoPauseDelayMinutes int = 60

@description('URL do ingress do AKS para o API Management (vazio = sem API Management).')
param apiBackendUrl string = ''

@description('Domínio próprio da lojinha (vazio = só o endereço do Azure).')
param storefrontCustomDomain string = ''

@description('E-mail do publicador do API Management (só avisos do serviço).')
param apimPublisherEmail string = 'admin@example.com'

@description('E-mail que recebe os alertas (vazio = sem alertas).')
param alertEmail string = ''

@description('Tamanho das VMs dos nós do AKS. O AKS só aceita família D nesta assinatura/região.')
param aksNodeVmSize string = 'Standard_D2as_v4'

@description('Quantidade de nós do AKS. Com 2 vCPUs por nó, os componentes do AKS e os add-ons de monitoramento (Container Insights, Managed Prometheus, instrumentação automática) ocupam ~1,5 vCPU além do sistema: com 4 nós sobra folga para 2 réplicas por API e os Jobs de migrations.')
param aksNodeCount int = 4

@description('Object ID da identidade do pipeline (service connection), com acesso aos agentes.')
param pipelineObjectId string = ''

@description('Cria a fábrica de agentes (Microsoft Foundry) num resource group próprio, para ligar e desligar sem mexer nas APIs.')
param deployAi bool = false

var namePrefix = '${workload}-${environment}'
var tags = {
  workload: workload
  environment: environment
  managedBy: 'bicep'
}

resource resourceGroup 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: 'rg-${namePrefix}'
  location: location
  tags: tags
}

resource aiResourceGroup 'Microsoft.Resources/resourceGroups@2024-03-01' = if (deployAi) {
  name: 'rg-${workload}-ai-${environment}'
  location: location
  tags: tags
}

module foundry 'modules/foundry.bicep' = if (deployAi) {
  name: 'foundry-${environment}'
  scope: aiResourceGroup
  params: {
    location: location
    namePrefix: namePrefix
    tags: tags
    developersObjectId: sqlEntraAdminObjectId
    developersPrincipalType: sqlEntraAdminType == 'Group' ? 'Group' : 'User'
    automationObjectId: pipelineObjectId
    chatGatewayObjectId: workloadResources.outputs.apimPrincipalId
  }
}

module workloadResources 'modules/workload.bicep' = {
  name: 'workload-${environment}'
  scope: resourceGroup
  params: {
    location: location
    namePrefix: namePrefix
    environment: environment
    workload: workload
    tags: tags
    addressPrefix: addressPrefix
    aksSubnetPrefix: aksSubnetPrefix
    privateEndpointsSubnetPrefix: privateEndpointsSubnetPrefix
    sqlEntraAdminLogin: sqlEntraAdminLogin
    sqlEntraAdminObjectId: sqlEntraAdminObjectId
    sqlEntraAdminType: sqlEntraAdminType
    sqlMaxVCores: sqlMaxVCores
    sqlAutoPauseDelayMinutes: sqlAutoPauseDelayMinutes
    aksNodeVmSize: aksNodeVmSize
    aksNodeCount: aksNodeCount
    acrName: 'acr${workload}${uniqueString(subscription().id)}'
    alertEmail: alertEmail
    apiBackendUrl: apiBackendUrl
    apimPublisherEmail: apimPublisherEmail
    storefrontCustomDomain: storefrontCustomDomain
  }
}

// Gateway da fábrica de agentes no API Management: tools dos agentes (/agents) e chat da lojinha
// (/support/chat). Fica aqui porque precisa do APIM (workload) e do projeto do Foundry.
module agentGateway 'modules/agent-gateway.bicep' = if (!empty(apiBackendUrl)) {
  name: 'agent-gateway-${environment}'
  scope: resourceGroup
  params: {
    apimName: workloadResources.outputs.apimName
    backendUrl: apiBackendUrl
    projectEndpoint: deployAi ? foundry!.outputs.projectEndpoint : ''
    allowedOrigins: concat([workloadResources.outputs.storefrontUrl], empty(storefrontCustomDomain) ? [] : ['https://${storefrontCustomDomain}'])
  }
}

output resourceGroupName string = resourceGroup.name
output vnetName string = workloadResources.outputs.vnetName
output sqlServerFqdn string = workloadResources.outputs.sqlServerFqdn
output sqlDatabaseName string = workloadResources.outputs.sqlDatabaseName
output aksName string = workloadResources.outputs.aksName
output apiIdentityName string = workloadResources.outputs.apiIdentityName
output apiClientId string = workloadResources.outputs.apiClientId
output migratorClientId string = workloadResources.outputs.migratorClientId
output keyVaultName string = workloadResources.outputs.keyVaultName
output keyVaultUri string = workloadResources.outputs.keyVaultUri
output appInsightsName string = workloadResources.outputs.appInsightsName
output serviceBusName string = workloadResources.outputs.serviceBusName
output serviceBusNamespace string = workloadResources.outputs.serviceBusNamespace
output storefrontName string = workloadResources.outputs.storefrontName
output storefrontUrl string = workloadResources.outputs.storefrontUrl
output apiUrl string = workloadResources.outputs.apiUrl

output foundryProjectEndpoint string = deployAi ? foundry!.outputs.projectEndpoint : ''
output foundryModelDeployments array = deployAi ? foundry!.outputs.modelDeploymentNames : []
