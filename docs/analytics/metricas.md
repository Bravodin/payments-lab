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

## Exportar para Excel

`GET /analytics/dashboard.xlsx?days=N&synthetic=true|false&lang=pt|en` (botão **Exportar Excel**
no dashboard) devolve a mesma consulta do `GET /analytics/dashboard` em planilha, sem cálculo
próprio além das variações (feitas como na tela): os números do Excel são sempre os da tela.

| Aba | Conteúdo |
|---|---|
| Resumo | período, data de geração (horário de Brasília), se inclui o histórico sintético e cada indicador: atual, anterior e variação (% para valores, p.p. para taxas) |
| Vendas por dia | pedidos, pedidos pagos, TPV e aprovação de cada dia |
| Funil | criados → com pagamento pedido → pagos, com % dos criados |
| Produtos | top 5 por receita: unidades e receita |
| Dia da semana | média de pedidos e de TPV por dia da semana |
| Qualidade dos dados | cada checagem (OK e valor), frescor e contagens de cada fonte |
| Dados | uma linha por **item de pedido** do período (tabela do Excel com filtros): data, semana (segunda), dia da semana, produto, SKU, status, quantidade, preço, valor, **receita paga** (valor só de pedido pago; a soma é o TPV) e origem (real/sintético). Nenhum id de pedido ou cliente |
| Dinâmica produto × semana | tabela dinâmica: receita paga por produto e semana, filtro de origem |
| Dinâmica dia da semana | tabela dinâmica: itens por dia da semana e status do pedido, filtro de origem |

As tabelas dinâmicas usam a aba Dados como fonte e são montadas pelo Excel ao abrir o arquivo (`refreshOnLoad`); o gestor arrasta os campos para outras visões. Os números da aba Dados vêm de `dw.FactOrderLine` com o mesmo período e filtro de sintéticos da tela (AB#67).

### Abrir no Excel Online (AB#68)

`POST /analytics/dashboard.xlsx/online?days=N&synthetic=…&lang=…` (botão **Abrir no Excel Online**) gera a
mesma planilha e a grava no SharePoint do tenant (`ExcelOnline:Site`, pasta `Relatorios`) pelo Microsoft
Graph, com a identidade da carga (workload identity) e permissão de aplicativo **Sites.ReadWrite.All**. Um arquivo
por visão (`dashboard-30d-com-sintetico-pt.xlsx`), sobrescrito a cada clique. Devolve um link de **edição para
qualquer pessoa com o link, válido por 24 h** (escolha de demonstração: os dados já são públicos no dashboard;
em produção seria link só da organização). **Permissão:** o certo é **Sites.Selected** (escrita só neste site,
concedida por `POST /sites/{id}/permissions`); no tenant do laboratório essa concessão falhou no Graph Explorer
(`UnknownError` sem mensagem), então a demonstração usa Sites.ReadWrite.All, que alcança todos os sites do tenant.
Sem `ExcelOnline:Site`, responde 503; falha no Graph, 502.

### Enviar por e-mail (AB#69)

`POST /analytics/dashboard.xlsx/email?days=N&synthetic=…&lang=…` com `{ "email": "..." }` (botão **Enviar por
e-mail**, no lugar do download) gera a mesma planilha e a envia anexada pelo **Azure Communication Services**, com
domínio gerenciado pelo Azure (`DoNotReply@…azurecomm.net`) e a identidade da carga (papel de envio só nesse
recurso, sem connection string). Não passa por IA. Como o dashboard é público: o endereço é validado no navegador e
de novo na API (mesma regex), o envio tem **limite por hora** (`Email:MaxPerHour`, 20 por réplica; acima disso, 429),
o texto é fixo e o endereço nunca vai para o log. Sem `Email:Endpoint`, responde 503.

Nome do arquivo: `dashboard-<dia de negócio>-<N>d.xlsx`. Gerado com ClosedXML (MIT).

## Direcionadores de vendas (`GET /analytics/sales-drivers`)

Responde "por que as vendas subiram ou caíram?" com números **já calculados** (AB#66): o agente
analista só lê e explica. Mesmo período, período anterior e chave de sintéticos do dashboard.

| Campo | Definição |
|---|---|
| `direction` | `up`, `down` ou `flat`: sinal da variação do TPV |
| `tpv` | atual, anterior, diferença (R$) e diferença em % (`null` sem base anterior) |
| `decomposition` | TPV = pedidos criados × conversão × ticket médio. A variação se divide em **efeito volume** = (pedidos atuais − anteriores) × conversão anterior × ticket anterior; **efeito conversão** = pedidos atuais × (conversão atual − anterior) × ticket anterior; **efeito ticket** = o restante (= pedidos pagos atuais × variação do ticket). Os três somam exatamente a variação do TPV. Sem pedido pago no período anterior, os efeitos são `null`. |
| `products` | receita de cada produto (pedidos pagos) nos dois períodos, ordenada pela maior mudança; `shareOfTpvChangePercent` = quanto da variação do TPV veio dele |
| `customers` | **novos** (primeira compra paga no período) × **recorrentes** (já tinham compra paga antes do início do período): clientes, pedidos pagos e TPV |
| `notes` | avisos: `previous-period-has-no-paid-orders`, `current-period-has-no-orders` |
