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

var tags = {
  workload: workload
  environment: environment
  managedBy: 'bicep'
}

resource resourceGroup 'Microsoft.Resources/resourceGroups@2024-03-01' = {
  name: 'rg-${workload}-${environment}'
  location: location
  tags: tags
}

output resourceGroupName string = resourceGroup.name
