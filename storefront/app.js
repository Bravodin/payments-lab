// Lojinha do Payments Lab: cliente externo que só conhece o contrato HTTP das APIs.
"use strict";

const API = (window.PAYMENTS_LAB_CONFIG?.apiBaseUrl || "").replace(/\/$/, "");

const PRODUCTS = [
  { sku: "CAMISETA-P", name: "Camiseta", emoji: "👕", price: 59.90 },
  { sku: "BONE", name: "Boné", emoji: "🧢", price: 39.90 },
  { sku: "CANECA", name: "Caneca", emoji: "☕", price: 29.90 },
  { sku: "ADESIVOS", name: "Adesivos", emoji: "✨", price: 9.90 }
];

const cart = new Map(); // sku -> quantidade

// Cliente fixo por navegador (a API exige um customerId).
const customerId = localStorage.getItem("customerId") || crypto.randomUUID();
localStorage.setItem("customerId", customerId);

const $ = (id) => document.getElementById(id);
const brl = (value) => value.toLocaleString("pt-BR", { style: "currency", currency: "BRL" });
const cents = (value) => Math.round(value * 100);

// ---------- vitrine e carrinho ----------

function renderProducts() {
  $("products").innerHTML = "";
  for (const product of PRODUCTS) {
    const card = document.createElement("div");
    card.className = "product";
    card.innerHTML = `
      <div class="emoji">${product.emoji}</div>
      <div class="name">${product.name}</div>
      <div class="price">${brl(product.price)}</div>`;
    const add = document.createElement("button");
    add.className = "btn small";
    add.textContent = "Adicionar";
    add.onclick = () => { cart.set(product.sku, (cart.get(product.sku) || 0) + 1); renderCart(); };
    card.appendChild(add);
    $("products").appendChild(card);
  }
}

function cartItems() {
  return [...cart.entries()].map(([sku, quantity]) => {
    const product = PRODUCTS.find((p) => p.sku === sku);
    return { sku, quantity, unitPrice: product.price, name: product.name };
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
    : `<li class="empty">Carrinho vazio</li>`;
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
  } catch (error) {
    data = { detail: `Falha de rede: ${error.message}` };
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
  row.title = "Clique para ver os detalhes";
  row.append(
    cell(`▸ ${new Date().toLocaleTimeString("pt-BR")}`, "time"),
    cell(`${method} ${path}`, "mono call"),
    cell(status ? String(status) : "erro", `s${String(status)[0]}`),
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
  ids.append(field("Idempotency-Key", key), field("Pedido", orderId));

  const payloads = document.createElement("div");
  payloads.className = "payloads";
  payloads.append(block("Request", request), block(`Response (${status || "erro"})`, response));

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
  $("toggle-all").textContent = rows.length && !anyClosed ? "Colapsar tudo" : "Expandir tudo";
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

const STEPS = [
  ["PendingPayment", "Pedido criado (Sales) e pagamento solicitado pelo Service Bus"],
  ["Paid", "Pagamento aprovado (Payments) e pedido atualizado pela fila de resultados"]
];

function renderSteps(status) {
  const failed = status === "PaymentFailed";
  return `<ul class="steps">
    <li class="done">✔ ${STEPS[0][1]}</li>
    <li class="${status === "Paid" ? "done" : failed ? "" : "now"}">
      ${status === "Paid" ? "✔" : failed ? "✖" : "⏳"} ${failed ? "Pagamento recusado" : STEPS[1][1]}
    </li>
  </ul>`;
}

async function followOrder(orderId, header) {
  for (let attempt = 0; attempt < 40; attempt++) {
    const { data } = await call("GET", `/orders/${orderId}`);
    const status = data?.status ?? "?";
    showResult(`${header}<div>Status: <strong>${status}</strong></div>${renderSteps(status)}`);
    if (status !== "PendingPayment") return status;
    await new Promise((resolve) => setTimeout(resolve, 1000));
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
    const header = `<div>Pedido <span class="mono">${data.id}</span> · ${brl(data.total)}</div>`;
    cart.clear();
    renderCart();
    await followOrder(data.id, header);
  } else {
    showResult(`<strong>Erro ${status}</strong><div>${data?.detail ?? "Tente de novo."}</div>`, true);
    $("buy").disabled = false;
  }
}

// Demonstração: 5 envios simultâneos do mesmo carrinho.
async function burst(sameKey) {
  const body = orderBody();
  const key = crypto.randomUUID();
  const keys = Array.from({ length: 5 }, () => (sameKey ? key : crypto.randomUUID()));

  showResult("Enviando 5 requisições ao mesmo tempo…");
  const results = await Promise.all(keys.map((k) => call("POST", "/orders", { body, key: k })));

  const ids = [...new Set(results.map((r) => r.data?.id).filter(Boolean))];
  const codes = results.map((r) => r.status).join(", ");
  const title = sameKey
    ? `Duplo clique com a MESMA Idempotency-Key`
    : `Sem idempotência: uma chave diferente por clique`;
  const verdict = ids.length === 1
    ? `<strong class="good">1 pedido</strong> criado (as outras 4 respostas devolvem o mesmo pedido)`
    : `<strong class="bad-text">${ids.length} pedidos</strong> criados para o mesmo carrinho: o cliente seria cobrado ${ids.length} vezes`;

  showResult(`<div><strong>${title}</strong></div>
    <div>Respostas: <span class="mono">${codes}</span></div>
    <div>${verdict}</div>
    <div class="hint">Pedidos: ${ids.map((id) => `<span class="mono">${id.slice(0, 8)}…</span>`).join(" ")}</div>`, ids.length > 1);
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
  const typing = chatMessage("digitando…", "bot typing");
  try {
    const response = await fetch(CHAT_URL, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(previousResponseId ? { message: text, previousResponseId } : { message: text }),
      signal: AbortSignal.timeout(60000),
    });
    const data = await response.json();
    if (data.responseId) previousResponseId = data.responseId;
    typing.remove();
    chatMessage(data.reply || "Não consegui responder agora.", "bot");
  } catch {
    typing.remove();
    chatMessage("O atendimento virtual está indisponível agora. Tente de novo em instantes.", "bot error");
  } finally {
    $("chat-send").disabled = false;
    $("chat-input").focus();
  }
}

function openSupport() {
  if (!$("chat-messages").childElementCount) {
    chatMessage("Olá! Sou o atendente virtual da lojinha. Me diga o número do pedido que eu consulto o status.", "bot");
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

async function checkApi() {
  $("api-status").textContent = "verificando API…";
  $("api-status").className = "api";

  if (!API) {
    $("api-status").textContent = "API não configurada (config.js)";
    $("api-status").className = "api bad";
    setEnvironmentOnline(false);
    return;
  }

  try {
    // Sem resposta em 8 s = ambiente desligado (o gateway demoraria até desistir).
    const response = await fetch(`${API}/health/ready`, { signal: AbortSignal.timeout(8000) });
    const text = await response.text();
    $("api-status").textContent = `API ${response.ok ? "online" : "com problema"}: ${text}`;
    $("api-status").className = response.ok ? "api ok" : "api bad";
    setEnvironmentOnline(response.ok);
  } catch {
    $("api-status").textContent = "API indisponível";
    $("api-status").className = "api bad";
    setEnvironmentOnline(false);
  }
}

$("retry").onclick = checkApi;
$("buy").onclick = buy;
$("demo-double").onclick = () => burst(true);
$("demo-no-key").onclick = () => burst(false);
$("clear-log").onclick = () => { $("log").innerHTML = ""; updateToggleAllLabel(); };
$("toggle-all").onclick = toggleAll;
$("open-architecture").onclick = () => $("architecture").showModal();
$("open-workflow").onclick = () => $("workflow").showModal();
$("open-assistant").onclick = () => $("assistant").showModal();
$("close-assistant").onclick = () => $("assistant").close();
$("close-workflow").onclick = () => $("workflow").close();
$("workflow").onclick = (event) => { if (event.target === $("workflow")) $("workflow").close(); };
$("close-architecture").onclick = () => $("architecture").close();
$("open-support").onclick = openSupport;
$("close-support").onclick = () => $("support").close();
$("support").onclick = (event) => { if (event.target === $("support")) $("support").close(); };
$("chat-form").onsubmit = (event) => { event.preventDefault(); sendChat($("chat-input").value); };
$("chat-last-order").onclick = () => sendChat(`Cadê meu pedido ${lastOrderId}?`);
// Clique fora da janela também fecha.
$("architecture").onclick = (event) => { if (event.target === $("architecture")) $("architecture").close(); };

renderProducts();
renderCart();
updateToggleAllLabel();
checkApi();
