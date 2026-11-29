// Identidades dos Jobs de migrations, uma por ambiente.
// Ficam no resource group compartilhado porque precisam ser membros do grupo
// de administradores do SQL (feito uma vez, fora do Bicep): se morassem no
// resource group do ambiente, cada destroy/deploy exigiria readicioná-las.

param location string
param workload string
param environments array
param tags object

resource identities 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = [for env in environments: {
  name: 'id-${workload}-sql-migrator-${env}'
  location: location
  tags: union(tags, { environment: env })
}]

output identities array = [for (env, i) in environments: {
  environment: env
  name: identities[i].name
  principalId: identities[i].properties.principalId
}]
