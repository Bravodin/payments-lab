// Lojinha do Payments Lab: cliente externo que só conhece o contrato HTTP das APIs.
"use strict";

const API = (window.PAYMENTS_LAB_CONFIG?.apiBaseUrl || "").replace(/\/$/, "");

// ---------- idioma (PT/EN) ----------

// Escolha lembrada no navegador; o padrão é português.
let LANG = localStorage.getItem("lang") === "en" ? "en" : "pt";
const tr = (pt, en) => (LANG === "en" ? en : pt);
const locale = () => tr("pt-BR", "en-US");

const PRODUCTS = [
  { sku: "CAMISETA-P", name: ["Camiseta", "T-shirt"], emoji: "👕", price: 59.90 },
  { sku: "BONE", name: ["Boné", "Cap"], emoji: "🧢", price: 39.90 },
  { sku: "CANECA", name: ["Caneca", "Mug"], emoji: "☕", price: 29.90 },
  { sku: "ADESIVOS", name: ["Adesivos", "Stickers"], emoji: "✨", price: 9.90 }
];
const productName = (product) => tr(...product.name);

const cart = new Map(); // sku -> quantidade

// Cliente fixo por navegador (a API exige um customerId).
const customerId = localStorage.getItem("customerId") || crypto.randomUUID();
localStorage.setItem("customerId", customerId);

const $ = (id) => document.getElementById(id);
// A API trabalha em reais (BRL); só o formato muda com o idioma.
const brl = (value) => value.toLocaleString(locale(), { style: "currency", currency: "BRL" });
const cents = (value) => Math.round(value * 100);

// Troca os textos estáticos: data-en (texto), data-en-placeholder e os blocos lang="pt"/"en" (CSS).
function applyLanguage() {
  document.documentElement.classList.toggle("en", LANG === "en");
  document.documentElement.lang = tr("pt-BR", "en");
  document.title = tr("Lojinha · Payments Lab", "Store · Payments Lab");
  for (const el of document.querySelectorAll("[data-en]")) {
    if (el.dataset.pt === undefined) el.dataset.pt = el.textContent.trim();
    el.textContent = tr(el.dataset.pt, el.dataset.en);
  }
  for (const el of document.querySelectorAll("[data-en-placeholder]")) {
    if (el.dataset.ptPlaceholder === undefined) el.dataset.ptPlaceholder = el.placeholder;
    el.placeholder = tr(el.dataset.ptPlaceholder, el.dataset.enPlaceholder);
  }
  for (const button of document.querySelectorAll("[data-set-lang]")) {
    const active = button.dataset.setLang === LANG;
    button.classList.toggle("active", active);
    button.setAttribute("aria-pressed", String(active));
  }
  renderProducts();
  renderCart();
  updateToggleAllLabel();
  renderApiStatus();
}

function setLanguage(lang) {
  LANG = lang === "en" ? "en" : "pt";
  localStorage.setItem("lang", LANG);
  applyLanguage();
}

// ---------- vitrine e carrinho ----------

function renderProducts() {
  $("products").innerHTML = "";
  for (const product of PRODUCTS) {
    const card = document.createElement("div");
    card.className = "product";
    card.innerHTML = `
      <div class="emoji">${product.emoji}</div>
      <div class="name">${productName(product)}</div>
      <div class="price">${brl(product.price)}</div>`;
    const add = document.createElement("button");
    add.className = "btn small";
    add.textContent = tr("Adicionar", "Add to cart");
    add.onclick = () => { cart.set(product.sku, (cart.get(product.sku) || 0) + 1); renderCart(); };
    card.appendChild(add);
    $("products").appendChild(card);
  }
}

function cartItems() {
  return [...cart.entries()].map(([sku, quantity]) => {
    const product = PRODUCTS.find((p) => p.sku === sku);
    return { sku, quantity, unitPrice: product.price, name: productName(product) };
  });
}

function cartTotal() {
  // Soma em centavos para não errar o total por arredondamento (a API confere o total).
  return cartItems().reduce((sum, item) => sum + cents(item.unitPrice) * item.quantity, 0) / 100;
}

function renderCart() {
  const items = cartItems();
  $("cart-items").innerHTML = items.length
    ? items.map((i) => `<li><span>${i.quantity}× ${i.name}</span><span>${brl(i.unitPrice * i.quantity)}</span></li>`).join("")
    : `<li class="empty">${tr("Carrinho vazio", "Your cart is empty")}</li>`;
  $("cart-total").textContent = brl(cartTotal());
  const empty = items.length === 0;
  for (const id of ["buy", "demo-double", "demo-no-key"]) $(id).disabled = empty;
}

function orderBody() {
  return {
    customerId,
    items: cartItems().map(({ sku, quantity, unitPrice }) => ({ sku, quantity, unitPrice })),
    total: cartTotal(),
    currency: "BRL"
  };
}

// ---------- chamadas HTTP (todas aparecem no painel) ----------

async function call(method, path, { body, key } = {}) {
  const started = performance.now();
  const headers = { "Content-Type": "application/json" };
  if (key) headers["Idempotency-Key"] = key;

  let status = 0;
  let data = null;
  let responseText = "";
  try {
    const response = await fetch(`${API}${path}`, { method, headers, body: body ? JSON.stringify(body) : undefined });
    status = response.status;
    responseText = await response.text();
    data = responseText ? JSON.parse(responseText) : null;
    if (status === 429 && !data?.detail) {
      data = { detail: tr("Muitas requisições em pouco tempo. Aguarde um minuto e tente de novo.",
        "Too many requests in a short time. Wait a minute and try again.") };
    }
  } catch (error) {
    data = { detail: `${tr("Falha de rede", "Network error")}: ${error.message}` };
    responseText = data.detail;
  }

  log({ method, path, key, status, orderId: data?.id, ms: Math.round(performance.now() - started), request: body, response: responseText });
  return { status, data };
}

// JSON legível; se não for JSON, devolve o texto como veio.
function pretty(value) {
  if (value === undefined || value === null || value === "") return "—";
  try {
    return JSON.stringify(typeof value === "string" ? JSON.parse(value) : value, null, 2);
  } catch {
    return String(value);
  }
}

// Linha principal (Hora, Chamada, Status, ms) + sub-linha de detalhe que abre no clique.
// Conteúdo vindo da API entra só como texto (textContent), nunca como HTML.
function log({ method, path, key, status, orderId, ms, request, response }) {
  const cell = (text, className) => {
    const td = document.createElement("td");
    td.textContent = text;
    if (className) td.className = className;
    return td;
  };

  const row = document.createElement("tr");
  row.className = "entry";
  row.title = tr("Clique para ver os detalhes", "Click to see the details");
  row.append(
    cell(`▸ ${new Date().toLocaleTimeString(locale())}`, "time"),
    cell(`${method} ${path}`, "mono call"),
    cell(status ? String(status) : tr("erro", "error"), `s${String(status)[0]}`),
    cell(String(ms)));

  const detail = document.createElement("tr");
  detail.className = "detail";
  detail.hidden = true;
  const td = document.createElement("td");
  td.colSpan = 4;

  const field = (label, value) => {
    const box = document.createElement("div");
    box.className = "field";
    const title = document.createElement("div");
    title.className = "label";
    title.textContent = label;
    const content = document.createElement("div");
    content.className = "mono value";
    content.textContent = value || "—";
    box.append(title, content);
    return box;
  };

  const block = (label, value) => {
    const box = document.createElement("div");
    box.className = "payload";
    const title = document.createElement("div");
    title.className = "label";
    title.textContent = label;
    const pre = document.createElement("pre");
    pre.textContent = pretty(value);
    box.append(title, pre);
    return box;
  };

  const ids = document.createElement("div");
  ids.className = "ids";
  ids.append(field("Idempotency-Key", key), field(tr("Pedido", "Order"), orderId));

  const payloads = document.createElement("div");
  payloads.className = "payloads";
  payloads.append(block("Request", request), block(`Response (${status || tr("erro", "error")})`, response));

  td.append(ids, payloads);
  detail.appendChild(td);

  row.onclick = () => setDetailOpen(row, detail.hidden);

  $("log").prepend(detail);
  $("log").prepend(row);
  updateToggleAllLabel();
}

// Abre/fecha a sub-linha de detalhe de uma linha (a seta acompanha).
function setDetailOpen(row, open) {
  const detail = row.nextElementSibling;
  detail.hidden = !open;
  row.firstChild.textContent = row.firstChild.textContent.replace(/^[▸▾]/, open ? "▾" : "▸");
  updateToggleAllLabel();
}

function logRows() {
  return [...$("log").querySelectorAll("tr.entry")];
}

// "Expandir tudo" enquanto houver alguma linha fechada; senão, "Colapsar tudo".
function updateToggleAllLabel() {
  const rows = logRows();
  const anyClosed = rows.some((row) => row.nextElementSibling.hidden);
  $("toggle-all").textContent = rows.length && !anyClosed ? tr("Colapsar tudo", "Collapse all") : tr("Expandir tudo", "Expand all");
  $("toggle-all").disabled = rows.length === 0;
  $("clear-log").disabled = rows.length === 0;
}

function toggleAll() {
  const rows = logRows();
  const open = rows.some((row) => row.nextElementSibling.hidden);
  rows.forEach((row) => setDetailOpen(row, open));
}

function showResult(html, bad = false) {
  $("result").hidden = false;
  $("result").className = bad ? "result bad" : "result";
  $("result").innerHTML = html;
}

// ---------- fluxo de compra ----------

function renderSteps(status) {
  const failed = status === "PaymentFailed";
  const created = tr("Pedido criado (Sales) e pagamento solicitado pelo Service Bus",
    "Order created (Sales) and payment requested through Service Bus");
  const paid = tr("Pagamento aprovado (Payments) e pedido atualizado pela fila de resultados",
    "Payment approved (Payments) and order updated from the results queue");
  return `<ul class="steps">
    <li class="done">✔ ${created}</li>
    <li class="${status === "Paid" ? "done" : failed ? "" : "now"}">
      ${status === "Paid" ? "✔" : failed ? "✖" : "⏳"} ${failed ? tr("Pagamento recusado", "Payment declined") : paid}
    </li>
  </ul>`;
}

// Acompanha o pedido até sair de PendingPayment. O intervalo cresce (2 s, 3 s, 4,5 s... até 8 s)
// e desiste depois de ~60 s: poucas chamadas por compra, sem martelar a API.
const POLL_FIRST_MS = 2000;
const POLL_MAX_MS = 8000;
const POLL_GIVE_UP_MS = 60_000;

async function followOrder(orderId, header) {
  let delay = POLL_FIRST_MS;
  for (let waited = 0; waited < POLL_GIVE_UP_MS; waited += delay, delay = Math.min(delay * 1.5, POLL_MAX_MS)) {
    const { status: http, data } = await call("GET", `/orders/${orderId}`);
    // 429 (limite de requisições): mantém o último status na tela e só espera mais.
    if (http !== 429) {
      const status = data?.status ?? "?";
      showResult(`${header}<div>Status: <strong>${status}</strong></div>${renderSteps(status)}`);
      if (status !== "PendingPayment") return status;
    }
    await new Promise((resolve) => setTimeout(resolve, delay));
  }
  return "PendingPayment";
}

// Compra normal: uma chave por tentativa de compra. Se a rede falhar e o cliente
// tentar de novo, reutiliza a MESMA chave (não gera outra compra).
let pendingKey = null;

let lastOrderId = null;

async function buy() {
  $("buy").disabled = true;
  pendingKey = pendingKey || crypto.randomUUID();
  const { status, data } = await call("POST", "/orders", { body: orderBody(), key: pendingKey });

  if (status === 201 || status === 200) {
    pendingKey = null;
    lastOrderId = data.id;
    const header = `<div>${tr("Pedido", "Order")} <span class="mono">${data.id}</span> · ${brl(data.total)}</div>`;
    cart.clear();
    renderCart();
    await followOrder(data.id, header);
  } else {
    showResult(`<strong>${tr("Erro", "Error")} ${status}</strong><div>${data?.detail ?? tr("Tente de novo.", "Please try again.")}</div>`, true);
    $("buy").disabled = false;
  }
}

// Demonstração: 5 envios simultâneos do mesmo carrinho.
async function burst(sameKey) {
  const body = orderBody();
  const key = crypto.randomUUID();
  const keys = Array.from({ length: 5 }, () => (sameKey ? key : crypto.randomUUID()));

  showResult(tr("Enviando 5 requisições ao mesmo tempo…", "Sending 5 requests at the same time…"));
  const results = await Promise.all(keys.map((k) => call("POST", "/orders", { body, key: k })));

  const ids = [...new Set(results.map((r) => r.data?.id).filter(Boolean))];
  const codes = results.map((r) => r.status).join(", ");
  const title = sameKey
    ? tr("Duplo clique com a MESMA Idempotency-Key", "Double click with the SAME Idempotency-Key")
    : tr("Sem idempotência: uma chave diferente por clique", "No idempotency: a different key per click");
  const verdict = ids.length === 1
    ? tr(`<strong class="good">1 pedido</strong> criado (as outras 4 respostas devolvem o mesmo pedido)`,
      `<strong class="good">1 order</strong> created (the other 4 responses return the same order)`)
    : tr(`<strong class="bad-text">${ids.length} pedidos</strong> criados para o mesmo carrinho: o cliente seria cobrado ${ids.length} vezes`,
      `<strong class="bad-text">${ids.length} orders</strong> created for the same cart: the customer would be charged ${ids.length} times`);

  showResult(`<div><strong>${title}</strong></div>
    <div>${tr("Respostas", "Responses")}: <span class="mono">${codes}</span></div>
    <div>${verdict}</div>
    <div class="hint">${tr("Pedidos", "Orders")}: ${ids.map((id) => `<span class="mono">${id.slice(0, 8)}…</span>`).join(" ")}</div>`, ids.length > 1);
}

// ---------- chat de suporte (agente no Foundry, via API Management) ----------

// /api -> /support/chat no mesmo API Management.
const CHAT_URL = API ? `${API.replace(/\/api$/, "")}/support/chat` : "";
let previousResponseId = null;

function chatMessage(text, who) {
  const bubble = document.createElement("div");
  bubble.className = `chat-bubble ${who}`;
  bubble.textContent = text; // texto puro: nada vindo da IA vira HTML
  $("chat-messages").append(bubble);
  $("chat-messages").scrollTop = $("chat-messages").scrollHeight;
  return bubble;
}

async function sendChat(text) {
  text = text.trim();
  if (!text) return;
  chatMessage(text, "me");
  $("chat-input").value = "";
  $("chat-send").disabled = true;
  const typing = chatMessage(tr("digitando…", "typing…"), "bot typing");
  try {
    // lang: as mensagens fixas do API Management (erro, filtro) vêm no idioma da página.
    // O agente responde no idioma em que o cliente escreveu.
    const body = { message: text, lang: LANG };
    if (previousResponseId) body.previousResponseId = previousResponseId;
    const response = await fetch(CHAT_URL, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
      signal: AbortSignal.timeout(60000),
    });
    const data = await response.json();
    if (data.responseId) previousResponseId = data.responseId;
    typing.remove();
    chatMessage(data.reply || tr("Não consegui responder agora.", "I couldn't answer right now."), "bot");
  } catch {
    typing.remove();
    chatMessage(tr("O atendimento virtual está indisponível agora. Tente de novo em instantes.",
      "The virtual assistant is unavailable right now. Please try again shortly."), "bot error");
  } finally {
    $("chat-send").disabled = false;
    $("chat-input").focus();
  }
}

function openSupport() {
  if (!$("chat-messages").childElementCount) {
    chatMessage(tr("Olá! Sou o atendente virtual da lojinha. Me diga o número do pedido que eu consulto o status.",
      "Hi! I'm the store's virtual assistant. Tell me your order number and I'll look up its status."), "bot");
  }
  $("chat-last-order").hidden = !lastOrderId;
  $("support").showModal();
  $("chat-input").focus();
}

// ---------- inicialização ----------

// Página de "ambiente desligado": com o cluster parado (para economizar), a API não responde.
function setEnvironmentOnline(online) {
  $("sorry").hidden = online;
  $("store").hidden = !online;
  $("log-section").hidden = !online;
  $("open-support").hidden = !online || !CHAT_URL;
}

// Estado da API guardado à parte, para o selo poder ser redesenhado ao trocar de idioma.
let apiState = { kind: "checking" };

function renderApiStatus() {
  const { kind, detail } = apiState;
  const text = {
    checking: tr("verificando API…", "checking API…"),
    unconfigured: tr("API não configurada (config.js)", "API not configured (config.js)"),
    ok: `API online: ${detail}`,
    problem: `${tr("API com problema", "API has a problem")}: ${detail}`,
    down: tr("API indisponível", "API unavailable"),
  }[kind];
  $("api-status").textContent = text;
  $("api-status").className = kind === "checking" ? "api" : kind === "ok" ? "api ok" : "api bad";
}

function setApiState(state) {
  apiState = state;
  renderApiStatus();
}

async function checkApi() {
  setApiState({ kind: "checking" });

  if (!API) {
    setApiState({ kind: "unconfigured" });
    setEnvironmentOnline(false);
    return;
  }

  try {
    // Sem resposta em 8 s = ambiente desligado (o gateway demoraria até desistir).
    const response = await fetch(`${API}/health/ready`, { signal: AbortSignal.timeout(8000) });
    const text = await response.text();
    setApiState({ kind: response.ok ? "ok" : "problem", detail: text });
    setEnvironmentOnline(response.ok);
  } catch {
    setApiState({ kind: "down" });
    setEnvironmentOnline(false);
  }
}

// Diálogos: abrir, fechar e fechar com clique fora da janela.
for (const [open, dialog, close] of [
  ["open-architecture", "architecture", "close-architecture"],
  ["open-workflow", "workflow", "close-workflow"],
  ["open-assistant", "assistant", "close-assistant"],
  [null, "support", "close-support"],
]) {
  if (open) $(open).onclick = () => $(dialog).showModal();
  $(close).onclick = () => $(dialog).close();
  $(dialog).onclick = (event) => { if (event.target === $(dialog)) $(dialog).close(); };
}

$("retry").onclick = checkApi;
$("buy").onclick = buy;
$("demo-double").onclick = () => burst(true);
$("demo-no-key").onclick = () => burst(false);
$("clear-log").onclick = () => { $("log").innerHTML = ""; updateToggleAllLabel(); };
$("toggle-all").onclick = toggleAll;
$("open-support").onclick = openSupport;
$("chat-form").onsubmit = (event) => { event.preventDefault(); sendChat($("chat-input").value); };
$("chat-last-order").onclick = () => sendChat(tr(`Cadê meu pedido ${lastOrderId}?`, `Where is my order ${lastOrderId}?`));
for (const button of document.querySelectorAll("[data-set-lang]")) {
  button.onclick = () => setLanguage(button.dataset.setLang);
}

applyLanguage();
checkApi();
