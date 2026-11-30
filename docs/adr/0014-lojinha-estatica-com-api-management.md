# 0014. Lojinha estática no Static Web Apps, atrás do API Management

- **Status:** Aceita
- **Data:** 2026-11-30
- **Work item:** Lojinha (Static Web Apps) e API Management

## Contexto

A apresentação precisa de uma forma visual de mostrar as garantias da plataforma
(idempotência, fluxo assíncrono até `Paid`) para quem não vai abrir o Postman. A lojinha
é um **cliente externo**: não pode conhecer o código das APIs, só o contrato HTTP.
Ela precisa ser barata, sem servidor para manter, e funcionar com o ambiente desligado
(mostrando um aviso em vez de quebrar).

## Decisão

- **HTML + JavaScript puros**, sem framework nem build (`storefront/`). Fica no mesmo
  repositório, em pasta própria, **sem referência** a nenhum projeto .NET.
- Hospedagem no **Azure Static Web Apps (Free)**: arquivos servidos por CDN global, HTTPS e
  certificado gerenciado, sem VM. Domínio próprio `lojinha.manuelbravo.com.br` (CNAME no
  Cloudflare, em modo só DNS).
- A lojinha chama as APIs pelo **Azure API Management (Consumption)**:
  - dá **HTTPS** (uma página em https não pode chamar uma API em http: o navegador bloqueia);
  - **CORS** liberado só para as origens da lojinha;
  - é o ponto natural para limites de requisição e chaves de assinatura no futuro.
- **Publicação sem segredo guardado:** `deploy/storefront/publish.sh` lê do Azure, na hora,
  o endereço da API e o token de deploy, e grava o `config.js` só na cópia publicada.
- **CSP** restritiva (só scripts e estilos do próprio site; chamadas só para `*.azure-api.net`).
- **Ambiente desligado:** sem resposta da API em 8 s, a lojinha mostra
  "Ambiente da lojinha de pagamentos desligado" em vez da vitrine.

## Alternativas consideradas

- **Blazor WebAssembly:** tudo em .NET, mas com build e um pacote maior; HTML + JS é mais
  rápido de fazer e de entender na apresentação.
- **App Service ou container no AKS:** servidor para manter (e pagar) só para entregar
  arquivos estáticos.
- **Storage Account (site estático):** também barato, mas habilitar o site estático e
  publicar sem chave de conta é mais trabalhoso que o Static Web Apps.
- **Chamar o IP do ingress direto:** bloqueado pelo navegador (conteúdo misto) e sem CORS.
- **Application Gateway com WAF:** proteção maior, a partir de ~R$ 1.000/mês.

## Consequências

- Custo praticamente zero: Static Web Apps Free e API Management por chamada.
- A API fica exposta publicamente pelo gateway, sem autenticação (aceitável para a
  demonstração; o próximo passo seria chave de assinatura ou login).
- O simulador de caos poderá usar o mesmo gateway (e, no futuro, testar os limites dele).
