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
  try {
    const response = await fetch(`${API}${path}`, { method, headers, body: body ? JSON.stringify(body) : undefined });
    status = response.status;
    const text = await response.text();
    data = text ? JSON.parse(text) : null;
  } catch (error) {
    data = { detail: `Falha de rede: ${error.message}` };
  }

  log({ method, path, key, status, orderId: data?.id, ms: Math.round(performance.now() - started) });
  return { status, data };
}

function log({ method, path, key, status, orderId, ms }) {
  const row = document.createElement("tr");
  const time = new Date().toLocaleTimeString("pt-BR");
  row.innerHTML = `
    <td>${time}</td>
    <td class="mono">${method} ${path}</td>
    <td class="mono">${key ? key.slice(0, 13) + "…" : "—"}</td>
    <td class="s${String(status)[0]}">${status || "erro"}</td>
    <td class="mono">${orderId ? orderId.slice(0, 8) + "…" : ""}</td>
    <td>${ms}</td>`;
  $("log").prepend(row);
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

async function buy() {
  $("buy").disabled = true;
  pendingKey = pendingKey || crypto.randomUUID();
  const { status, data } = await call("POST", "/orders", { body: orderBody(), key: pendingKey });

  if (status === 201 || status === 200) {
    pendingKey = null;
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

// ---------- inicialização ----------

// Página de "ambiente desligado": com o cluster parado (para economizar), a API não responde.
function setEnvironmentOnline(online) {
  $("sorry").hidden = online;
  $("store").hidden = !online;
  $("log-section").hidden = !online;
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
$("clear-log").onclick = () => { $("log").innerHTML = ""; };

renderProducts();
renderCart();
checkApi();
