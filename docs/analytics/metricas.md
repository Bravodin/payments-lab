# Métricas do dashboard executivo

Definições usadas pelo `GET /analytics/dashboard` (`DashboardQuery.cs`) e mostradas na tela.
Arquitetura e decisões: [ADR 0017](../adr/0017-analytics-star-schema-e-carga-incremental.md).

## Convenções

| Termo | Definição |
|---|---|
| Período | Os últimos N dias de negócio, de 00:00 do primeiro dia até agora. |
| Período anterior | Os N dias logo antes do período. As variações comparam com ele: **%** para valores, **p.p.** (pontos percentuais) para taxas. |
| Dia de negócio | Dia no horário de Brasília (UTC−3; sem horário de verão desde 2019). |
| Data de referência | Pedidos pela data de **criação** do pedido; pagamentos pela data de criação do pagamento. |
| Histórico sintético | Linhas com `IsSynthetic = 1`, geradas para a demonstração. Entram nos KPIs só com a chave ligada; nunca nas checagens de qualidade. |

## Indicadores

| Métrica | Fórmula | Tabela |
|---|---|---|
| **TPV** (volume pago) | soma de `Total` dos pedidos com status `Paid` | `dw.FactOrder` |
| **Pedidos pagos** | pedidos com status `Paid` | `dw.FactOrder` |
| **Ticket médio** | TPV ÷ pedidos pagos | `dw.FactOrder` |
| **Conversão** | pedidos pagos ÷ pedidos criados (recusados e cancelados contam no denominador) | `dw.FactOrder` |
| **Aprovação** | pagamentos `Paid` ÷ pagamentos decididos (`Paid` + `Failed`); em andamento ficam de fora | `dw.FactPayment` |
| **Tempo até pagar** | `PaidAt − CreatedAt` dos pedidos pagos; mediana (p50) e p95 (`PERCENTILE_CONT`) | `dw.FactOrder` |
| **Clientes únicos** | `COUNT(DISTINCT CustomerId)` dos pedidos criados | `dw.FactOrder` |
| **Cancelamento** | pedidos `Cancelled` ÷ pedidos criados | `dw.FactOrder` |
| **Unknown vistos / resolvidos** | pagamentos com `WasUnknown = 1`; resolvidos = os que já estão `Paid` ou `Failed` | `dw.FactPayment` |
| **Funil** | criados → com pagamento pedido (existe `FactPayment`) → pagos | as duas |
| **Produtos** | receita (`LineTotal`) e unidades das linhas de pedidos pagos, top 5 | `dw.FactOrderLine` |
| **Dia da semana** | pedidos e TPV do dia ÷ número de dias daquele dia da semana no período | `dw.DimDate` |

## Qualidade dos dados (só dados reais)

| Checagem | Passa quando |
|---|---|
| Frescor | a última carga de cada fonte tem no máximo 3 ciclos (180 s) |
| Completude | warehouse ≥ contagem da origem medida na última carga |
| Pedido pago tem pagamento aprovado | nenhum pedido `Paid` (há mais de 5 min) sem `FactPayment` `Paid` |
| Pagamento aprovado tem pedido pago | nenhum `FactPayment` `Paid` (há mais de 5 min) com pedido não pago |
| Pagamento tem pedido | nenhum pagamento (há mais de 5 min) sem pedido no warehouse |
| Sem Unknown parado | nenhum pagamento `Unknown` há mais de 1 h |
| Cargas | nenhuma carga com falha nas últimas 24 h |

Os 5 minutos de tolerância cobrem o fluxo assíncrono (outbox → fila → consumidor): logo depois
de pago, o pedido e o pagamento podem estar em cargas diferentes.
