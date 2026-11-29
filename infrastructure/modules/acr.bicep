@description('Região do registry.')
param location string

@description('Nome do registry (só letras e números, único no Azure).')
@minLength(5)
@maxLength(50)
param name string

param tags object

resource registry 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: name
  location: location
  tags: tags
  sku: {
    // Basic: suficiente para o lab (10 GB). Private endpoint exigiria Premium.
    name: 'Basic'
  }
  properties: {
    // Sem usuário/senha do registry: acesso só por identidade (pipeline e AKS).
    adminUserEnabled: false
    publicNetworkAccess: 'Enabled'
  }
}

output name string = registry.name
output loginServer string = registry.properties.loginServer
output id string = registry.id
