@description('Região dos recursos.')
param location string

@description('Prefixo usado nos nomes (ex.: payments-dev).')
param namePrefix string

@description('Principal ID da identidade da API (publica telemetria).')
param apiPrincipalId string

@description('Principal ID da identidade da Sales.Api (publica telemetria).')
param salesPrincipalId string

@description('Principal ID da identidade da Analytics.Api (publica telemetria).')
param analyticsPrincipalId string

@description('E-mail que recebe os alertas. Vazio = sem alertas.')
param alertEmail string = ''

@description('Teto diário de ingestão em GB (controle de custo).')
param dailyCapGb string = '0.5'

@description('Idade máxima, em minutos, de um pagamento parado em Processing/Unknown antes do alerta.')
param stalePaymentAlertMinutes int = 60

param tags object

var monitoringMetricsPublisherRoleId = '3913510d-42f4-4e42-8a64-420c390055eb'

resource workspace 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'log-${namePrefix}'
  location: location
  tags: tags
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
    // Acima disso a ingestão para até o dia seguinte: o custo nunca dispara.
    workspaceCapping: {
      dailyQuotaGb: json(dailyCapGb)
    }
  }
}

resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: 'appi-${namePrefix}'
  location: location
  tags: tags
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: workspace.id
    IngestionMode: 'LogAnalytics'
    // Sem chave: só aceita telemetria autenticada pelo Microsoft Entra.
    DisableLocalAuth: true
  }
}

resource apiPublisher 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(appInsights.id, apiPrincipalId, monitoringMetricsPublisherRoleId)
  scope: appInsights
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', monitoringMetricsPublisherRoleId)
    principalId: apiPrincipalId
    principalType: 'ServicePrincipal'
  }
}

resource salesPublisher 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(appInsights.id, salesPrincipalId, monitoringMetricsPublisherRoleId)
  scope: appInsights
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', monitoringMetricsPublisherRoleId)
    principalId: salesPrincipalId
    principalType: 'ServicePrincipal'
  }
}

resource analyticsPublisher 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(appInsights.id, analyticsPrincipalId, monitoringMetricsPublisherRoleId)
  scope: appInsights
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', monitoringMetricsPublisherRoleId)
    principalId: analyticsPrincipalId
    principalType: 'ServicePrincipal'
  }
}

resource actionGroup 'Microsoft.Insights/actionGroups@2023-01-01' = if (!empty(alertEmail)) {
  name: 'ag-${namePrefix}'
  location: 'global'
  tags: tags
  properties: {
    groupShortName: take('pay-${namePrefix}', 12)
    enabled: true
    emailReceivers: [
      {
        name: 'owner'
        emailAddress: alertEmail
        useCommonAlertSchema: true
      }
    ]
  }
}

// Pagamento parado sem resultado final: a reconciliação não está conseguindo resolver.
resource stalePaymentsAlert 'Microsoft.Insights/scheduledQueryRules@2023-03-15-preview' = if (!empty(alertEmail)) {
  name: 'alert-${namePrefix}-stale-payments'
  location: location
  tags: tags
  properties: {
    displayName: 'Pagamentos parados em Processing/Unknown (${namePrefix})'
    description: 'Há pagamento sem resultado final há mais de ${stalePaymentAlertMinutes} minutos.'
    severity: 2
    enabled: true
    scopes: [
      workspace.id
    ]
    evaluationFrequency: 'PT15M'
    windowSize: 'PT15M'
    criteria: {
      allOf: [
        {
          query: 'AppMetrics | where Name == "payments.stale.oldest_age" | summarize OldestMinutes = max(Max) / 60.0'
          timeAggregation: 'Maximum'
          metricMeasureColumn: 'OldestMinutes'
          operator: 'GreaterThan'
          threshold: stalePaymentAlertMinutes
          failingPeriods: {
            numberOfEvaluationPeriods: 1
            minFailingPeriodsToAlert: 1
          }
        }
      ]
    }
    actions: {
      actionGroups: [
        actionGroup.id
      ]
    }
  }
}

var workbookContent = {
  version: 'Notebook/1.0'
  items: [
    {
      type: 1
      name: 'title'
      content: {
        json: '## Payments lab (${namePrefix})\nPagamentos, pedidos e mensageria. Fonte: Application Insights (OpenTelemetry).'
      }
    }
    {
      type: 3
      name: 'payments-by-status'
      content: {
        version: 'KqlItem/1.0'
        title: 'Pagamentos por status (por hora)'
        query: 'AppMetrics | where Name == "payments.status_changes" | extend Status = tostring(Properties["status"]) | summarize Total = sum(Sum) by Status, bin(TimeGenerated, 1h) | render timechart'
        queryType: 0
        resourceType: 'microsoft.operationalinsights/workspaces'
        visualization: 'timechart'
      }
    }
    {
      type: 3
      name: 'stale-payments'
      content: {
        version: 'KqlItem/1.0'
        title: 'Pagamentos parados (Processing/Unknown): quantidade e idade do mais antigo (min)'
        query: 'AppMetrics | where Name in ("payments.stale.count", "payments.stale.oldest_age") | extend Value = iff(Name == "payments.stale.oldest_age", Max / 60.0, Max) | summarize Value = max(Value) by Name, bin(TimeGenerated, 15m) | render timechart'
        queryType: 0
        resourceType: 'microsoft.operationalinsights/workspaces'
        visualization: 'timechart'
      }
    }
    {
      type: 3
      name: 'messaging'
      content: {
        version: 'KqlItem/1.0'
        title: 'Mensageria: publicadas, falhas de publicação e dead-letter'
        query: 'AppMetrics | where Name in ("messaging.outbox.published", "messaging.outbox.publish_failures", "messaging.dead_lettered") | summarize Total = sum(Sum) by Name, bin(TimeGenerated, 1h) | render timechart'
        queryType: 0
        resourceType: 'microsoft.operationalinsights/workspaces'
        visualization: 'timechart'
      }
    }
    {
      type: 3
      name: 'requests'
      content: {
        version: 'KqlItem/1.0'
        title: 'Requisições HTTP por API (taxa de erro e p95)'
        query: 'AppRequests | summarize Requests = count(), Errors = countif(Success == false), P95ms = percentile(DurationMs, 95) by AppRoleName, Name | order by Requests desc'
        queryType: 0
        resourceType: 'microsoft.operationalinsights/workspaces'
        visualization: 'table'
      }
    }
  ]
  fallbackResourceIds: [
    workspace.id
  ]
}

resource workbook 'Microsoft.Insights/workbooks@2023-06-01' = {
  name: guid(resourceGroup().id, 'payments-workbook')
  location: location
  tags: tags
  kind: 'shared'
  properties: {
    displayName: 'Payments lab (${namePrefix})'
    category: 'workbook'
    sourceId: workspace.id
    serializedData: string(workbookContent)
  }
}

output appInsightsName string = appInsights.name
output appInsightsConnectionString string = appInsights.properties.ConnectionString
output workspaceName string = workspace.name
