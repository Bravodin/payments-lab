# 0012. Observabilidade com OpenTelemetry e Application Insights

- **Status:** Aceita
- **Data:** 2026-11-30
- **Work item:** AB#51

## Contexto

Um pedido atravessa duas APIs, dois bancos, dois outboxes e duas filas. Sem rastreamento
distribuído, investigar "por que este pedido não chegou a Paid?" exige juntar logs de
vários lugares à mão. O outbox ainda quebra a cadeia: a mensagem é publicada depois, por
um worker, fora da requisição que a criou.

## Decisão

- **OpenTelemetry** nas duas APIs (distro `Azure.Monitor.OpenTelemetry.AspNetCore`):
  requisições HTTP, SQL, Service Bus (SDK do Azure) e spans próprios.
- Exportação para **Application Insights** baseado em workspace (Log Analytics), com
  **autenticação local desligada**: só aceita telemetria autenticada pelo Microsoft Entra
  (Workload Identity no AKS, `az login` localmente). Sem chave.
- **Trace através do outbox:** a mensagem guarda o `traceparent` de quem a criou; o
  publicador abre um span `Producer` filho desse contexto, e o SDK do Service Bus leva o
  contexto na mensagem (`Diagnostic-Id`) até o consumidor. Um pedido vira **um único trace**
  de `POST /orders` até o pedido `Paid`.
- **Métricas de negócio:** pagamentos e pedidos por status, mensagens publicadas, falhas de
  publicação, dead-letters e pagamentos parados (quantidade e idade do mais antigo).
- **Painel** (Workbook) e **alerta** de pagamento parado em Processing/Unknown além de 1 h,
  ambos no Bicep.
- **Custo controlado:** teto diário de ingestão de 0,5 GB e retenção de 30 dias.

## Alternativas consideradas

- **SDK clássico do Application Insights:** em modo de manutenção; OpenTelemetry é o padrão
  aberto e não prende a aplicação a um fornecedor.
- **Prometheus + Grafana + Jaeger no cluster:** mais peças para operar e não funciona com as
  APIs rodando fora do cluster.
- **Só logs:** não mostram a jornada de uma requisição entre serviços.

## Consequências

- Um trace mostra a jornada inteira entre serviços, inclusive pela mensageria.
- As APIs rodando localmente podem mandar telemetria para o mesmo Application Insights
  (útil para comparar local e nuvem).
- Telemetria desligada quando `APPLICATIONINSIGHTS_CONNECTION_STRING` não está configurada
  (testes e quem não quiser).
- O teto diário pode cortar telemetria num pico; aceitável para o lab.
