@description('Região dos recursos.')
param location string

@description('Prefixo usado nos nomes (ex.: payments-dev).')
param namePrefix string

@description('Subnet dos nós (snet-aks).')
param aksSubnetId string

@description('Tamanho das VMs dos nós.')
param nodeVmSize string

@description('Quantidade de nós.')
@minValue(1)
param nodeCount int

param tags object

// Identidade do plano de controle, criada antes do cluster para receber
// Network Contributor na subnet antes de o AKS precisar dela.
resource controlPlaneIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-aks-${namePrefix}'
  location: location
  tags: tags
}

resource vnet 'Microsoft.Network/virtualNetworks@2024-05-01' existing = {
  name: split(aksSubnetId, '/')[8]
}

resource aksSubnet 'Microsoft.Network/virtualNetworks/subnets@2024-05-01' existing = {
  parent: vnet
  name: last(split(aksSubnetId, '/'))
}

var networkContributorRoleId = '4d97b98b-1d4f-4787-a291-c67834d212e7'

resource subnetNetworkContributor 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(aksSubnet.id, controlPlaneIdentity.id, networkContributorRoleId)
  scope: aksSubnet
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', networkContributorRoleId)
    principalId: controlPlaneIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource aks 'Microsoft.ContainerService/managedClusters@2024-09-01' = {
  name: 'aks-${namePrefix}'
  location: location
  tags: tags
  sku: {
    name: 'Base'
    // Free: sem SLA do plano de controle, sem custo por ele. Suficiente para o lab.
    tier: 'Free'
  }
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${controlPlaneIdentity.id}': {}
    }
  }
  properties: {
    dnsPrefix: 'aks-${namePrefix}'
    nodeResourceGroup: 'rg-${namePrefix}-aks-nodes'
    agentPoolProfiles: [
      {
        name: 'system'
        mode: 'System'
        count: nodeCount
        vmSize: nodeVmSize
        osType: 'Linux'
        osSKU: 'AzureLinux'
        osDiskSizeGB: 64
        vnetSubnetID: aksSubnetId
        type: 'VirtualMachineScaleSets'
      }
    ]
    networkProfile: {
      // CNI Overlay: nós usam IPs da subnet; pods usam uma faixa privada à parte.
      networkPlugin: 'azure'
      networkPluginMode: 'overlay'
      podCidr: '192.168.0.0/16'
      serviceCidr: '172.16.0.0/16'
      dnsServiceIP: '172.16.0.10'
      loadBalancerSku: 'standard'
      outboundType: 'loadBalancer'
    }
    // Workload Identity: pods trocam o token do Kubernetes por um token do Entra.
    oidcIssuerProfile: {
      enabled: true
    }
    securityProfile: {
      workloadIdentity: {
        enabled: true
      }
    }
    // Ingress NGINX gerenciado pelo Azure (add-on App Routing).
    ingressProfile: {
      webAppRouting: {
        enabled: true
      }
    }
    autoUpgradeProfile: {
      upgradeChannel: 'patch'
      nodeOSUpgradeChannel: 'NodeImage'
    }
  }
  dependsOn: [
    subnetNetworkContributor
  ]
}

output name string = aks.name
output oidcIssuerUrl string = aks.properties.oidcIssuerProfile.issuerURL
output kubeletObjectId string = aks.properties.identityProfile.kubeletidentity.objectId
