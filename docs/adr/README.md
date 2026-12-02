# Architecture Decision Records (ADR)

Cada decisão de arquitetura importante fica registrada aqui: o contexto, o que foi decidido,
as alternativas e as consequências. Decisões não são apagadas: quando mudam, um ADR novo
**substitui** o anterior.

| ADR | Decisão | Status |
|---|---|---|
| [0001](0001-vertical-slices-e-um-projeto-por-api.md) | Vertical slices e um projeto por API | Aceita |
| [0002](0002-idempotencia-por-indice-unico.md) | Idempotência garantida por índice único no banco | Aceita |
| [0003](0003-estado-unknown-e-reconciliacao.md) | Estado Unknown e reconciliação com o provedor | Aceita |
| [0004](0004-outbox-transacional.md) | Outbox transacional para publicar mensagens | Aceita |
| [0005](0005-consumidores-idempotentes-e-dead-letter.md) | Consumidores idempotentes e dead-letter | Aceita |
| [0006](0006-sem-segredos-workload-identity.md) | Sem segredos: Workload Identity e Microsoft Entra | Aceita |
| [0007](0007-dados-so-pela-rede-privada.md) | Dados só pela rede privada | Aceita |
| [0008](0008-migrations-por-job-no-cluster.md) | Migrations por Job no cluster, antes da API | Aceita |
| [0009](0009-um-banco-por-servico.md) | Um banco por serviço | Aceita |
| [0010](0010-infra-com-bicep-e-ambientes-descartaveis.md) | Infraestrutura com Bicep e ambientes descartáveis | Aceita |
| [0011](0011-testes-com-dependencias-reais.md) | Testes com dependências reais (Testcontainers) | Aceita |
| [0012](0012-observabilidade-com-opentelemetry.md) | Observabilidade com OpenTelemetry e Application Insights | Aceita |
| [0013](0013-service-bus-basic-com-acesso-so-por-identidade.md) | Service Bus Basic com acesso só por identidade | Aceita |
| [0014](0014-lojinha-estatica-com-api-management.md) | Lojinha estática no Static Web Apps, atrás do API Management | Aceita |
| [0015](0015-fabrica-de-agentes-no-foundry.md) | Fábrica de agentes no Microsoft Foundry | Aceita |
| [0016](0016-avaliacao-de-agentes-como-portao.md) | Avaliação automática como portão dos agentes | Aceita |
| [0017](0017-analytics-star-schema-e-carga-incremental.md) | Analytics: star schema próprio, alimentado por carga incremental (ELT) | Aceita |
| [0018](0018-agente-analista-llm-explica-banco-calcula.md) | Agente analista: o LLM explica, o banco calcula | Aceita |
| [0019](0019-dois-chatbots-cliente-e-gestor.md) | Dois chatbots, cliente e gestor: como os LLMs leem o banco e entendem os gráficos | Aceita |

Para uma decisão nova, copie [`0000-template.md`](0000-template.md) com o próximo número.
