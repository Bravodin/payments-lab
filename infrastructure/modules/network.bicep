@description('Região dos recursos.')
param location string

@description('Prefixo usado nos nomes (ex.: payments-dev).')
param namePrefix string

@description('Espaço de endereços da VNet (um por ambiente, sem sobreposição).')
param addressPrefix string

@description('Subnet dos nós do AKS.')
param aksSubnetPrefix string

@description('Subnet dos private endpoints (SQL, depois Key Vault e Service Bus).')
param privateEndpointsSubnetPrefix string

param tags object

resource vnet 'Microsoft.Network/virtualNetworks@2024-05-01' = {
  name: 'vnet-${namePrefix}'
  location: location
  tags: tags
  properties: {
    addressSpace: {
      addressPrefixes: [
        addressPrefix
      ]
    }
    subnets: [
      {
        name: 'snet-aks'
        properties: {
          addressPrefix: aksSubnetPrefix
        }
      }
      {
        name: 'snet-private-endpoints'
        properties: {
          addressPrefix: privateEndpointsSubnetPrefix
          // Necessário para private endpoints respeitarem NSG/rotas.
          privateEndpointNetworkPolicies: 'Enabled'
        }
      }
    ]
  }
}

output vnetId string = vnet.id
output vnetName string = vnet.name
output aksSubnetId string = vnet.properties.subnets[0].id
output privateEndpointsSubnetId string = vnet.properties.subnets[1].id
