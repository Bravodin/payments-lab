# 0006. Sem segredos: Workload Identity e Microsoft Entra

- **Status:** Aceita
- **Data:** 2026-11-29
- **Work items:** AB#42, AB#44, AB#46, AB#47

## Contexto

Senhas e chaves em código, configuração, pipeline ou cluster vazam e precisam de rotação.

## Decisão

- **Azure:** cada carga no AKS tem uma identidade gerenciada (Workload Identity). SQL e
  Key Vault aceitam só login do Microsoft Entra; o SQL não tem usuário e senha.
- Administrador do SQL é um **grupo** do Entra (`sg-payments-sql-admins`), não uma pessoa.
- Pipeline acessa o Azure por Workload Identity federation (service connection sem segredo),
  com permissão de atribuir só os papéis que a plataforma usa.
- Segredos de terceiros (chave do provedor) ficam no Key Vault.
- **Local:** `dotnet user-secrets` e `.env` (fora do Git). A única chave versionada é a do
  emulador do Service Bus, fixa e pública.

## Alternativas consideradas

- **Connection strings com senha em Kubernetes Secrets:** o segredo continua existindo e
  precisa de rotação; ficaria em base64 no cluster.
- **Key Vault para a senha do SQL:** melhor que nada, mas ainda há senha.

## Consequências

- Não há credencial para vazar ou rotacionar.
- Configuração inicial mais trabalhosa (identidades, federated credentials, papéis, grupo).
- Desenvolvedores acessam os dados do Azure via grupo; acesso só de dentro da VNet ([0007](0007-dados-so-pela-rede-privada.md)).
