// Recursos compartilhados entre os ambientes (dev, qa e prod).
// A mesma imagem é promovida de um ambiente para o outro, então o registry é um só.
targetScope = 'subscription'

@description('Região dos recursos.')
param location string = 'brazilsouth'

@description('Nome da carga de trabalho, usado nos nomes dos recursos.')
@minLength(3)
@maxLength(12)
param workload string = 'payments'

var tags = {
  workload: workload
  environment: 'shared'
  managedBy: 'bicep'
}

resource resourceGroup 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: 'rg-${workload}-shared'
  location: location
  tags: tags
}

module acr 'modules/acr.bicep' = {
  name: 'acr'
  scope: resourceGroup
  params: {
    location: location
    // Nome global único e estável: depende só da assinatura.
    name: 'acr${workload}${uniqueString(subscription().id)}'
    tags: tags
  }
}

output resourceGroupName string = resourceGroup.name
output acrName string = acr.outputs.name
output acrLoginServer string = acr.outputs.loginServer
