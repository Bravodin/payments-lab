# 0017. Analytics: star schema próprio, alimentado por carga incremental (ELT)

- **Status:** Aceita
- **Data:** 2026-12-01
- **Work item:** AB#63

## Contexto

A plataforma precisa de um painel executivo: volume pago (TPV), conversão, aprovação,
tempo até o pagamento, reconciliação. Os números vêm de dois serviços com bancos próprios
([0009](0009-um-banco-por-servico.md)): pedidos no `Sales`, pagamentos no `Payments`.

Consultar os bancos transacionais direto do painel tem três problemas:

- **Carga:** agregações de 90 dias competem com o fluxo de pagamento, que é o que importa.
- **Cruzamento:** conversão e consistência pedem pedidos e pagamentos juntos, e um banco não
  enxerga o outro.
- **História:** a origem só guarda o **estado atual**. Um pagamento que passou por `Unknown`
  e foi resolvido pela reconciliação ([0003](0003-estado-unknown-e-reconciliacao.md)) não
  deixa rastro: o `Unknown` some.

## Decisão

- Um serviço novo, **Analytics.Api**, com banco próprio (`Analytics`, serverless) em
  **star schema**:
  - `dw.FactOrder` (grão: pedido), `dw.FactOrderLine` (grão: item), `dw.FactPayment`
    (grão: pagamento), `dw.DimDate` (dia de negócio em horário de Brasília);
  - `etl.Watermark` (até onde cada fonte foi lida) e `etl.Run` (histórico das cargas).
- **Carga incremental (ELT)** a cada 60 s, num `BackgroundService`:
  - **marca d'água = `rowversion`** da origem: toda escrita gera um valor novo e maior, então
    a carga lê só o que mudou, sem depender de relógio (`UpdatedAt` pode empatar ou voltar);
  - **limite de cima = `MIN_ACTIVE_ROWVERSION()`**: só lê linhas já confirmadas. Sem isso, uma
    transação mais antiga que confirma depois de uma mais nova seria pulada para sempre;
  - **`MERGE` idempotente**, gravado na mesma transação que avança a marca. Se a carga cair no
    meio, nada avança e o lote é relido; o `MERGE` só aplica versões mais novas, então reler
    não muda o resultado;
  - **uma carga por vez**, mesmo com várias réplicas: `sp_getapplock` no próprio SQL.
- O warehouse **guarda o que a origem esquece**: `WasUnknown` fica `1` para sempre se a carga
  viu o pagamento em `Unknown`; `PaidAt` e `SettledAt` registram quando chegou ao estado final.
- **Mínimo privilégio:** a identidade do Analytics tem leitura e escrita só no `Analytics`; nas
  fontes, só `SELECT` em `dbo.Orders`, `dbo.OrderItems` e `dbo.Payments` (sem `db_datareader`:
  não vê o outbox nem tabelas futuras). As permissões são dadas pelo Job de migrations.
- **Qualidade de dados** visível no painel, só sobre os dados reais:
  - frescor (última carga de cada fonte) e completude (contagem da origem × warehouse);
  - consistência entre fontes (pedido pago sem pagamento aprovado e o contrário, pagamento
    sem pedido), depois de 5 min para o fluxo assíncrono terminar;
  - `Unknown` parado há mais de 1 h (a reconciliação deveria ter resolvido) e cargas com falha.
- **Histórico sintético** de 90 dias para a demonstração: gerado com semente fixa, gravado
  **só no warehouse** e marcado com `IsSynthetic`. O painel mostra quantos são e permite
  desligá-los; as checagens de qualidade nunca os usam.
- O painel lê `GET /analytics/dashboard` (uma ida ao banco, várias consultas agregadas) pelo
  API Management, como o resto da lojinha. As definições das métricas estão em
  [`docs/analytics/metricas.md`](../analytics/metricas.md) e na própria tela.

## Alternativas consideradas

- **Consultar os bancos transacionais direto:** sem banco novo, mas carrega o caminho crítico,
  não cruza as fontes e não guarda história.
- **Eventos pelo Service Bus (um consumidor a mais das filas):** seria o caminho "event-driven",
  mas o Service Bus Basic ([0013](0013-service-bus-basic-com-acesso-so-por-identidade.md)) não
  tem tópicos: um terceiro consumidor roubaria mensagens das APIs. Exigiria o Standard (custo) e
  só veria o que vira mensagem.
- **CDC / Change Tracking do SQL:** guarda cada mudança (inclusive os estados intermediários),
  mas precisa de configuração em cada banco de origem e de um processo para ler as tabelas de
  mudança. É o próximo passo natural se o `rowversion` (último estado) não bastar.
- **Microsoft Fabric / Synapse + Power BI:** o padrão de mercado para escala, mas caro para um
  laboratório e difícil com os bancos só na rede privada ([0007](0007-dados-so-pela-rede-privada.md)).
- **Data do relógio (`UpdatedAt`) como marca d'água:** empates e relógios diferentes entre pods
  fazem perder linhas; o `rowversion` é monotônico e gerado pelo próprio banco.

## Consequências

- O painel tem atraso de até um ciclo (60 s), mostrado na tela.
- O schema das fontes vira um contrato: os testes do Analytics aplicam as migrations reais de
  Sales e Payments e quebram se uma mudança afetar a carga.
- O warehouse vê o **último estado de cada carga**, não toda transição: um `Unknown` resolvido
  entre duas cargas não é contado. Para isso, CDC (acima).
- Mais um serviço, uma imagem e um Job de migrations no deploy; o Analytics depende de as
  tabelas das fontes existirem, por isso o Job dele roda por último.
