# 0001. Vertical slices e um projeto por API

- **Status:** Aceita
- **Data:** 2026-11-29
- **Work item:** AB#37

## Contexto

Duas APIs pequenas (Sales e Payments), com poucas funcionalidades cada. Estruturas em camadas
(Domain, Application, Infrastructure, Api) espalham uma mesma funcionalidade por vários
projetos e multiplicam arquivos sem ganho real nesse tamanho.

## Decisão

Um projeto por API, organizado por funcionalidade (`Features/Payments`, `Features/Orders`):
endpoint, handler, domínio e persistência da funcionalidade ficam juntos. As APIs **não
compartilham código**: contratos de mensagens são duplicados de propósito em cada lado.

## Alternativas consideradas

- **Clean Architecture em 4 projetos:** mais cerimônia do que o problema pede.
- **Biblioteca compartilhada de contratos:** acopla o deploy das duas APIs; uma mudança
  obrigaria a atualizar as duas ao mesmo tempo.

## Consequências

- Mudar uma funcionalidade mexe em uma pasta só.
- Código de infraestrutura repetido entre as APIs (outbox, consumidor do Service Bus).
  Aceitável enquanto forem duas; se surgir uma terceira, reavaliar.
- O contrato entre serviços é o JSON da mensagem: mudanças precisam ser compatíveis.
