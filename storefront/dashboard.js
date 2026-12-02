// Dashboard executivo (ADR 0017): lê GET /analytics/dashboard e desenha tudo em SVG/HTML,
// sem biblioteca e sem build (mesma regra da lojinha, ADR 0014).
"use strict";

const API = (window.PAYMENTS_LAB_CONFIG?.apiBaseUrl || "").replace(/\/$/, "");
const REFRESH_MS = 60_000;

let LANG = localStorage.getItem("lang") === "en" ? "en" : "pt";
let days = Number(localStorage.getItem("dashDays")) || 30;
let synthetic = localStorage.getItem("dashSynthetic") !== "false";
let data = null;

const $ = (id) => document.getElementById(id);
const tr = (pt, en) => (LANG === "en" ? en : pt);
const locale = () => tr("pt-BR", "en-US");

// ---------- formatação ----------

const money = (v, compact = false) => v == null ? "—" : Number(v).toLocaleString(locale(), {
  style: "currency", currency: "BRL",
  notation: compact ? "compact" : "standard",
  maximumFractionDigits: compact ? 1 : 2,
});
const int = (v) => v == null ? "—" : Math.round(v).toLocaleString(locale());
const pct = (v, digits = 1) => v == null ? "—" : (v * 100).toLocaleString(locale(), { maximumFractionDigits: digits, minimumFractionDigits: digits }) + "%";
const secs = (v) => {
  if (v == null) return "—";
  if (v < 60) return v.toLocaleString(locale(), { maximumFractionDigits: 1 }) + " s";
  return (v / 60).toLocaleString(locale(), { maximumFractionDigits: 1 }) + " min";
};
const day = (iso) => {
  const [, m, d] = iso.split("-");
  return LANG === "en" ? `${m}/${d}` : `${d}/${m}`;
};
const weekdayName = (n) => tr(["Dom", "Seg", "Ter", "Qua", "Qui", "Sex", "Sáb"], ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"])[n - 1];
const esc = (s) => String(s).replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));

const PRODUCTS = {
  "CAMISETA-P": ["👕 Camiseta", "👕 T-shirt"],
  "BONE": ["🧢 Boné", "🧢 Cap"],
  "CANECA": ["☕ Caneca", "☕ Mug"],
  "ADESIVOS": ["✨ Adesivos", "✨ Stickers"],
};
const productName = (sku) => PRODUCTS[sku] ? tr(...PRODUCTS[sku]) : sku;

const STATUS = {
  Paid: { color: "#1a8f55", name: ["Pago", "Paid"] },
  PaymentFailed: { color: "#c53030", name: ["Pagamento recusado", "Payment declined"] },
  Cancelled: { color: "#9aa1b2", name: ["Cancelado", "Cancelled"] },
  PendingPayment: { color: "#b7791f", name: ["Aguardando pagamento", "Awaiting payment"] },
};

// ---------- indicadores: rótulo, formato, sentido bom e definição ----------
// kind: "abs" = variação em %; "rate" = variação em pontos percentuais.
// better: "up" (subir é bom) ou "down" (descer é bom).

const KPIS = [
  { key: "tpv", label: ["TPV (volume pago)", "TPV (paid volume)"], fmt: (v) => money(v, v >= 100000), kind: "abs", better: "up",
    def: ["Soma do valor dos pedidos pagos criados no período.", "Sum of the value of paid orders created in the period."] },
  { key: "paidOrders", label: ["Pedidos pagos", "Paid orders"], fmt: int, kind: "abs", better: "up",
    def: ["Pedidos criados no período que estão com status Paid.", "Orders created in the period whose status is Paid."] },
  { key: "averageTicket", label: ["Ticket médio", "Average ticket"], fmt: (v) => money(v), kind: "abs", better: "up",
    def: ["TPV ÷ pedidos pagos.", "TPV ÷ paid orders."] },
  { key: "conversion", label: ["Conversão", "Conversion"], fmt: pct, kind: "rate", better: "up",
    def: ["Pedidos pagos ÷ pedidos criados no período (inclui recusados e cancelados no denominador).",
      "Paid orders ÷ orders created in the period (declined and cancelled count in the denominator)."] },
  { key: "approval", label: ["Aprovação", "Approval rate"], fmt: pct, kind: "rate", better: "up",
    def: ["Pagamentos aprovados ÷ pagamentos decididos (aprovados + recusados). Pagamentos ainda em andamento ficam de fora.",
      "Approved payments ÷ decided payments (approved + declined). Payments still in progress are left out."] },
  { key: "timeToPayP50Seconds", label: ["Tempo até pagar (mediana)", "Time to pay (median)"], fmt: secs, kind: "abs", better: "down",
    sub: "timeToPayP95Seconds",
    def: ["Da criação do pedido até ele ficar pago, passando pelas filas e pelo provedor. Mediana (p50) e p95.",
      "From order creation until it is paid, through the queues and the provider. Median (p50) and p95."] },
  { key: "customers", label: ["Clientes únicos", "Unique customers"], fmt: int, kind: "abs", better: "up",
    def: ["Clientes distintos que criaram pedido no período.", "Distinct customers who created an order in the period."] },
  { key: "cancelRate", label: ["Cancelamento", "Cancellation rate"], fmt: pct, kind: "rate", better: "down",
    def: ["Pedidos cancelados (antes do pagamento) ÷ pedidos criados.", "Cancelled orders (before payment) ÷ orders created."] },
];

const EXTRA_DEFINITIONS = [
  { label: ["Período anterior", "Previous period"],
    def: ["Mesmo número de dias logo antes do período escolhido. As setas comparam com ele: % para valores, p.p. (pontos percentuais) para taxas.",
      "The same number of days right before the chosen period. Arrows compare with it: % for values, p.p. (percentage points) for rates."] },
  { label: ["Dia de negócio", "Business day"],
    def: ["Dia no horário de Brasília (UTC−3), não em UTC.", "Day in Brasília time (UTC−3), not UTC."] },
  { label: ["Reconciliação", "Reconciliation"],
    def: ["Pagamento que ficou Unknown (o provedor não respondeu) é consultado de novo até virar pago ou recusado, sem cobrar duas vezes.",
      "A payment left Unknown (the provider did not answer) is checked again until it is paid or declined, never charging twice."] },
  { label: ["Histórico sintético", "Synthetic history"],
    def: ["90 dias gerados para a demonstração, gravados só no warehouse e marcados (IsSynthetic). Desligue a chave para ver só os pedidos reais da lojinha.",
      "90 days generated for the demo, stored only in the warehouse and flagged (IsSynthetic). Turn the switch off to see only real store orders."] },
];

const CHECKS = {
  "freshness": ["Dados recentes (carga nos últimos 3 ciclos)", "Fresh data (loaded within 3 cycles)"],
  "completeness": ["Tudo da origem chegou ao warehouse", "Everything from the source reached the warehouse"],
  "paid-orders-have-paid-payment": ["Todo pedido pago tem pagamento aprovado", "Every paid order has an approved payment"],
  "paid-payments-have-paid-order": ["Todo pagamento aprovado tem pedido pago", "Every approved payment has a paid order"],
  "payments-have-order": ["Nenhum pagamento sem pedido", "No payment without an order"],
  "no-stuck-unknown": ["Nenhum Unknown parado há mais de 1 h", "No Unknown stuck for more than 1 h"],
  "pipeline-runs": ["Nenhuma carga com falha em 24 h", "No failed load in 24 h"],
};

// ---------- carga ----------

async function load() {
  try {
    const response = await fetch(`${API}/analytics/dashboard?days=${days}&synthetic=${synthetic}`, { signal: AbortSignal.timeout(20000) });
    if (!response.ok) throw new Error(`HTTP ${response.status}`);
    data = await response.json();
    $("offline").hidden = true;
    $("main").hidden = false;
    render();
  } catch (error) {
    console.warn("dashboard", error);
    if (!data) {
      $("offline").hidden = false;
      $("main").hidden = true;
    }
    setFresh(null);
  }
}

// ---------- desenho ----------

function render() {
  if (!data) return;
  renderHeadline();
  renderKpis();
  renderDaily();
  renderFunnel();
  renderProducts();
  renderWeekdays();
  renderStatus();
  renderQuality();
  renderGlossary();
  applyStyles();
}

// A CSP (style-src 'self') bloqueia style="..." no HTML; pelo CSSOM é permitido.
function applyStyles() {
  for (const el of document.querySelectorAll("[data-w]")) el.style.width = `${el.dataset.w}%`;
  for (const el of document.querySelectorAll("[data-bg]")) el.style.background = el.dataset.bg;
}

function delta(metric, kpi) {
  const { current, previous } = metric;
  if (current == null || previous == null || (kpi.kind === "abs" && previous === 0)) return { text: "—", cls: "flat", raw: null };
  const raw = kpi.kind === "rate" ? (current - previous) * 100 : ((current - previous) / previous) * 100;
  const arrow = Math.abs(raw) < 0.05 ? "■" : raw > 0 ? "▲" : "▼";
  const good = kpi.better === "up" ? raw > 0 : raw < 0;
  const cls = Math.abs(raw) < 0.05 ? "flat" : good ? "up" : "down";
  const unit = kpi.kind === "rate" ? " p.p." : "%";
  const value = Math.abs(raw).toLocaleString(locale(), { maximumFractionDigits: 1 });
  return { text: `${arrow} ${value}${unit}`, cls, raw };
}

function renderHeadline() {
  const k = data.kpis;
  const byKey = Object.fromEntries(KPIS.map((x) => [x.key, x]));
  const tpv = delta(k.tpv, byKey.tpv);
  const approval = delta(k.approval, byKey.approval);
  const best = [...data.daily].sort((a, b) => b.tpv - a.tpv)[0];
  const failed = data.quality.checks.filter((c) => !c.ok);
  const period = tr(`Nos últimos ${data.period.days} dias`, `In the last ${data.period.days} days`);
  const vsPrev = tr("vs. período anterior", "vs. previous period");
  let html = `${period}: <b>${money(k.tpv.current, k.tpv.current >= 100000)}</b> ${tr("de volume pago", "of paid volume")} `
    + `(<span class="delta ${tpv.cls}">${tpv.text}</span> ${vsPrev}), `
    + `<b>${int(k.paidOrders.current)}</b> ${tr("pedidos pagos", "paid orders")} ${tr("e aprovação de", "and an approval rate of")} `
    + `<b>${pct(k.approval.current)}</b> (<span class="delta ${approval.cls}">${approval.text}</span>).`;
  if (best && best.tpv > 0) {
    html += ` ${tr("Melhor dia", "Best day")}: <b>${day(best.date)}</b> (${money(best.tpv, best.tpv >= 100000)}).`;
  }
  html += failed.length
    ? ` <span class="delta down">⚠ ${failed.length} ${tr("checagem(ns) de qualidade com alerta", "data quality check(s) failing")}.</span>`
    : ` <span class="delta up">✓ ${tr("Dados conferidos", "Data checks passing")}.</span>`;
  $("headline").innerHTML = html;
}

function renderKpis() {
  $("kpis").innerHTML = KPIS.map((kpi) => {
    const metric = data.kpis[kpi.key];
    const d = delta(metric, kpi);
    const sub = kpi.sub
      ? `p95: ${secs(data.kpis[kpi.sub].current)}`
      : `${tr("antes", "before")}: ${metric.previous == null ? "—" : kpi.fmt(metric.previous)}`;
    return `<div class="kpi">
      <div class="label">${esc(tr(...kpi.label))}<span class="info" title="${esc(tr(...kpi.def))}">ⓘ</span></div>
      <div class="value">${kpi.fmt(metric.current)}</div>
      <div class="sub"><span class="delta ${d.cls}">${d.text}</span> · ${sub}</div>
    </div>`;
  }).join("");
}

// Barras = TPV (eixo da esquerda); linha = aprovação (eixo da direita).
function renderDaily() {
  const points = data.daily;
  const W = 1000, H = 260, L = 64, R = 48, T = 12, B = 28;
  const iw = W - L - R, ih = H - T - B;
  const maxTpv = Math.max(1, ...points.map((p) => p.tpv)) * 1.1;
  const approvals = points.map((p) => p.approval).filter((a) => a != null);
  const minA = approvals.length ? Math.max(0, Math.floor((Math.min(...approvals) - 0.05) * 20) / 20) : 0.5;
  const maxA = 1;
  const step = iw / points.length;
  const bw = Math.max(2, step * 0.7);
  const x = (i) => L + i * step + (step - bw) / 2;
  const y = (v) => T + ih - (v / maxTpv) * ih;
  const ya = (v) => T + ih - ((v - minA) / (maxA - minA)) * ih;

  let svg = `<svg viewBox="0 0 ${W} ${H}" role="img" aria-label="${esc(tr("TPV diário e aprovação", "Daily TPV and approval"))}">`;
  svg += `<g class="axis">`;
  for (let i = 0; i <= 4; i++) {
    const v = (maxTpv / 4) * i, yy = y(v);
    svg += `<line x1="${L}" x2="${W - R}" y1="${yy}" y2="${yy}"/>`;
    svg += `<text x="${L - 8}" y="${yy + 4}" text-anchor="end">${money(v, true)}</text>`;
    const av = minA + ((maxA - minA) / 4) * i;
    svg += `<text x="${W - R + 8}" y="${ya(av) + 4}">${pct(av, 0)}</text>`;
  }
  svg += `</g>`;
  const every = Math.ceil(points.length / 10);
  points.forEach((p, i) => {
    const weekend = [0, 6].includes(new Date(p.date + "T12:00:00").getDay());
    svg += `<rect class="bar-rect${weekend ? " weekend" : ""}" x="${x(i)}" y="${y(p.tpv)}" width="${bw}" height="${Math.max(0, T + ih - y(p.tpv))}" rx="2"
      data-tip="${esc(`${day(p.date)} · TPV ${money(p.tpv)} · ${int(p.paidOrders)}/${int(p.orders)} ${tr("pagos", "paid")} · ${tr("aprovação", "approval")} ${pct(p.approval)}`)}"/>`;
    if (i % every === 0) svg += `<text x="${x(i) + bw / 2}" y="${H - 8}" text-anchor="middle">${day(p.date)}</text>`;
  });
  const line = points.map((p, i) => p.approval == null ? null : `${x(i) + bw / 2},${ya(p.approval)}`).filter(Boolean);
  if (line.length > 1) svg += `<polyline class="approval-line" points="${line.join(" ")}"/>`;
  if (points.length <= 31) {
    points.forEach((p, i) => {
      if (p.approval != null) svg += `<circle class="approval-dot" cx="${x(i) + bw / 2}" cy="${ya(p.approval)}" r="2.5"/>`;
    });
  }
  svg += `</svg>`;
  $("chart-daily").innerHTML = svg;
}

function hbars(rows, max) {
  return rows.map((r) => `<div class="hbar">
      <span>${esc(r.label)}</span>
      <div class="track"><div class="fill" data-w="${max ? (r.value / max) * 100 : 0}"></div></div>
      <span class="num">${r.text}</span>
    </div>${r.after || ""}`).join("");
}

function renderFunnel() {
  const f = data.funnel;
  const rows = [
    { label: tr("Pedidos criados", "Orders created"), value: f.created, text: int(f.created) },
    { label: tr("Pagamento pedido", "Payment requested"), value: f.paymentRequested,
      text: `${int(f.paymentRequested)} <small>${pct(f.created ? f.paymentRequested / f.created : null)}</small>` },
    { label: tr("Pagos", "Paid"), value: f.paid,
      text: `${int(f.paid)} <small>${pct(f.created ? f.paid / f.created : null)}</small>`,
      after: `<div class="step">${tr("do pagamento pedido ao pago", "from payment requested to paid")}: ${pct(f.paymentRequested ? f.paid / f.paymentRequested : null)}</div>` },
  ];
  $("chart-funnel").innerHTML = hbars(rows, f.created);
}

function renderProducts() {
  const rows = data.topProducts.map((p) => ({
    label: productName(p.sku), value: p.revenue,
    text: `${money(p.revenue, p.revenue >= 100000)} <small>${int(p.units)} ${tr("un.", "units")}</small>`,
  }));
  $("chart-products").innerHTML = rows.length
    ? hbars(rows, Math.max(...rows.map((r) => r.value)))
    : `<p class="skeleton">${tr("Sem vendas pagas no período.", "No paid sales in the period.")}</p>`;
}

function renderWeekdays() {
  const byDay = Object.fromEntries(data.weekdays.map((w) => [w.dayOfWeek, w]));
  const W = 480, H = 200, L = 8, B = 24, T = 18;
  const max = Math.max(1, ...data.weekdays.map((w) => w.averageTpv));
  const step = (W - L * 2) / 7, bw = step * 0.62;
  let svg = `<svg viewBox="0 0 ${W} ${H}" role="img">`;
  for (let n = 1; n <= 7; n++) {
    const w = byDay[n] || { averageTpv: 0, averageOrders: 0 };
    const h = ((H - B - T) * w.averageTpv) / max;
    const x = L + (n - 1) * step + (step - bw) / 2;
    svg += `<rect class="bar-rect${n === 1 || n === 7 ? " weekend" : ""}" x="${x}" y="${H - B - h}" width="${bw}" height="${h}" rx="3"
      data-tip="${esc(`${weekdayName(n)} · TPV ${tr("médio", "avg")} ${money(w.averageTpv)} · ${w.averageOrders.toLocaleString(locale())} ${tr("pedidos/dia", "orders/day")}`)}"/>`;
    svg += `<text x="${x + bw / 2}" y="${H - B - h - 5}" text-anchor="middle">${money(w.averageTpv, true)}</text>`;
    svg += `<text x="${x + bw / 2}" y="${H - 6}" text-anchor="middle">${weekdayName(n)}</text>`;
  }
  $("chart-weekdays").innerHTML = svg + `</svg>`;
}

function renderStatus() {
  const total = data.statuses.reduce((s, x) => s + x.orders, 0);
  const order = ["Paid", "PaymentFailed", "Cancelled", "PendingPayment"];
  const rows = [...data.statuses].sort((a, b) => order.indexOf(a.status) - order.indexOf(b.status));
  const info = (s) => STATUS[s] || { color: "#6b7385", name: [s, s] };
  $("chart-status").innerHTML = total
    ? `<div class="stack">${rows.map((r) => `<span data-w="${(r.orders / total) * 100}" data-bg="${info(r.status).color}"
          data-tip="${esc(`${tr(...info(r.status).name)}: ${int(r.orders)} (${pct(r.orders / total)})`)}"></span>`).join("")}</div>
       <div class="status-legend">${rows.map((r) => `<span><i data-bg="${info(r.status).color}"></i>${esc(tr(...info(r.status).name))} <b>${pct(r.orders / total)}</b></span>`).join("")}</div>`
    : `<p class="skeleton">${tr("Sem pedidos no período.", "No orders in the period.")}</p>`;

  const seen = data.kpis.unknownSeen.current || 0;
  const resolved = data.kpis.unknownResolved.current || 0;
  $("reconcile").innerHTML = seen
    ? tr(`🔁 <b>${int(seen)}</b> pagamentos ficaram <b>Unknown</b> (o provedor não respondeu a tempo). A reconciliação já resolveu <b>${int(resolved)}</b> (${pct(resolved / seen)}), consultando o provedor em vez de cobrar de novo.`,
      `🔁 <b>${int(seen)}</b> payments went <b>Unknown</b> (the provider did not answer in time). Reconciliation has resolved <b>${int(resolved)}</b> (${pct(resolved / seen)}) by asking the provider instead of charging again.`)
    : tr("🔁 Nenhum pagamento ficou Unknown no período.", "🔁 No payment went Unknown in the period.");
}

function renderQuality() {
  const q = data.quality;
  const names = { "sales.orders": tr("Pedidos (Sales)", "Orders (Sales)"), "payments.payments": tr("Pagamentos (Payments)", "Payments (Payments)") };
  const ago = (s) => s == null ? "—" : s < 120 ? `${s} s` : s < 7200 ? `${Math.round(s / 60)} min` : `${Math.round(s / 3600)} h`;
  $("sources").innerHTML = `<thead><tr><th>${tr("Fonte", "Source")}</th><th>${tr("Última carga", "Last load")}</th>
      <th class="num">${tr("Na origem", "At source")}</th><th class="num">${tr("No warehouse", "In warehouse")}</th></tr></thead><tbody>`
    + q.sources.map((s) => `<tr><td>${esc(names[s.source] || s.source)}</td>
        <td>${s.lastSuccessAt ? `${tr("há", "")} ${ago(s.lagSeconds)}${tr("", " ago")}` : tr("ainda não rodou", "not run yet")}</td>
        <td class="num">${int(s.sourceRowCount)}</td><td class="num">${int(s.warehouseRowCount)}</td></tr>`).join("")
    + `</tbody>`;
  $("checks").innerHTML = q.checks.map((c) => `<li>
      <span class="${c.ok ? "ok" : "bad"}">${c.ok ? "✓" : "⚠"}</span>
      <span>${esc(tr(...(CHECKS[c.id] || [c.id, c.id])))}${c.ok ? "" : ` <small>(${int(c.value)})</small>`}</span></li>`).join("");
  $("synthetic-note").textContent = synthetic
    ? tr(`Inclui ${int(q.syntheticOrders)} pedidos do histórico sintético (marcados no warehouse). As checagens de qualidade usam só os dados reais.`,
      `Includes ${int(q.syntheticOrders)} orders from the synthetic history (flagged in the warehouse). Data quality checks use real data only.`)
    : tr("Só pedidos reais da lojinha. As checagens de qualidade usam só os dados reais.",
      "Real store orders only. Data quality checks use real data only.");

  const lag = Math.max(...q.sources.map((s) => s.lagSeconds ?? Infinity));
  setFresh(Number.isFinite(lag) ? lag : null);
}

function setFresh(lag) {
  const el = $("fresh");
  el.className = "fresh" + (lag == null ? "" : lag <= 180 ? " ok" : " warn");
  el.textContent = lag == null
    ? tr("sem dados", "no data")
    : tr(`dados de ${lag < 120 ? `${lag} s` : `${Math.round(lag / 60)} min`} atrás`, `data from ${lag < 120 ? `${lag}s` : `${Math.round(lag / 60)} min`} ago`);
}

function renderGlossary() {
  $("glossary").innerHTML = [...KPIS, ...EXTRA_DEFINITIONS]
    .map((k) => `<dt>${esc(tr(...k.label))}</dt><dd>${esc(tr(...k.def))}</dd>`).join("");
}

// ---------- idioma, filtros e tooltip ----------

function applyLanguage() {
  document.documentElement.classList.toggle("en", LANG === "en");
  document.documentElement.lang = tr("pt-BR", "en");
  document.title = tr("Dashboard executivo · Payments Lab", "Executive dashboard · Payments Lab");
  for (const el of document.querySelectorAll("[data-en]")) {
    if (el.dataset.pt === undefined) el.dataset.pt = el.textContent.trim();
    el.textContent = tr(el.dataset.pt, el.dataset.en);
  }
  for (const el of document.querySelectorAll("[data-en-title]")) {
    if (el.dataset.ptTitle === undefined) el.dataset.ptTitle = el.title;
    el.title = tr(el.dataset.ptTitle, el.dataset.enTitle);
  }
  for (const el of document.querySelectorAll("[data-en-placeholder]")) {
    if (el.dataset.ptPlaceholder === undefined) el.dataset.ptPlaceholder = el.placeholder;
    el.placeholder = tr(el.dataset.ptPlaceholder, el.dataset.enPlaceholder);
  }
  for (const el of document.querySelectorAll("[data-en-aria]")) {
    if (el.dataset.ptAria === undefined) el.dataset.ptAria = el.getAttribute("aria-label");
    el.setAttribute("aria-label", tr(el.dataset.ptAria, el.dataset.enAria));
  }
  for (const button of document.querySelectorAll("[data-set-lang]")) {
    button.classList.toggle("active", button.dataset.setLang === LANG);
  }
  updateExport();
  if (!$("analyst").hidden) renderAnalystContext();
  render();
}

function applyFilters() {
  for (const button of document.querySelectorAll("[data-days]")) {
    button.classList.toggle("active", Number(button.dataset.days) === days);
  }
  $("synthetic").checked = synthetic;
  updateExport();
  if (!$("analyst").hidden) renderAnalystContext();
}

// Excel Online (AB#68): a API grava a planilha no SharePoint e devolve o link. A aba é aberta antes
// da chamada (senão o navegador bloqueia o pop-up) e recebe o endereço quando o link chega.
$("open-excel-online").onclick = async () => {
  const button = $("open-excel-online");
  const tab = window.open("", "_blank");
  if (tab) tab.document.write(`<p style="font-family:sans-serif">${esc(tr("Preparando a planilha no Excel Online…", "Preparing the workbook in Excel Online…"))}</p>`);
  button.disabled = true;
  try {
    const response = await fetch(
      `${API}/analytics/dashboard.xlsx/online?days=${days}&synthetic=${synthetic}&lang=${LANG}`,
      { method: "POST", signal: AbortSignal.timeout(60000) });
    const result = await response.json();
    if (!response.ok || !result.url) throw new Error(result.error || response.status);
    if (tab) tab.location = result.url; else window.location = result.url;
  } catch {
    if (tab) tab.close();
    alert(tr("Não foi possível abrir no Excel Online agora. Use Exportar Excel.",
      "Couldn't open in Excel Online right now. Use Export to Excel."));
  } finally {
    button.disabled = false;
  }
};

// Enviar por e-mail (AB#69): o Excel desta tela (período, chave e idioma) vai anexado para o endereço
// digitado. Mesma regra de e-mail da API (DashboardEmail.IsValid); a API valida de novo e limita envios.
const EMAIL = /^[^\s@]{1,64}@[^\s@]+\.[^\s@]{2,}$/;

function emailStatus(text, kind = "") {
  $("email-status").textContent = text;
  $("email-status").className = `email-status ${kind}`;
}

function updateExport() {
  $("email-context").textContent = tr(
    `Últimos ${days} dias · ${synthetic ? "com" : "sem"} histórico sintético · planilha em português`,
    `Last ${days} days · ${synthetic ? "with" : "without"} synthetic history · workbook in English`);
}

$("email-excel").onclick = () => {
  updateExport();
  emailStatus("");
  $("email-dialog").showModal();
  $("email-address").focus();
};
$("email-cancel").onclick = () => $("email-dialog").close();

// Arquitetura (AB#70).
$("open-architecture").onclick = () => $("arch-dialog").showModal();
$("close-architecture").onclick = () => $("arch-dialog").close();
$("arch-dialog").onclick = (event) => { if (event.target === $("arch-dialog")) $("arch-dialog").close(); };
$("email-form").onsubmit = async (event) => {
  event.preventDefault();
  const email = $("email-address").value.trim();
  if (email.length > 254 || !EMAIL.test(email)) {
    emailStatus(tr("Digite um e-mail válido, como nome@empresa.com.", "Enter a valid email, like name@company.com."), "error");
    return;
  }
  $("email-send").disabled = true;
  emailStatus(tr("Gerando a planilha e enviando…", "Building the workbook and sending…"));
  try {
    const response = await fetch(`${API}/analytics/dashboard.xlsx/email?days=${days}&synthetic=${synthetic}&lang=${LANG}`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ email }),
      signal: AbortSignal.timeout(60000),
    });
    if (response.status === 429) throw new Error("limit");
    if (!response.ok) throw new Error(String(response.status));
    emailStatus(tr(`Enviado para ${email}. Confira também a caixa de spam.`, `Sent to ${email}. Check your spam folder too.`), "ok");
  } catch (error) {
    emailStatus(error.message === "limit"
      ? tr("Limite de envios atingido. Tente de novo mais tarde.", "Sending limit reached. Please try again later.")
      : tr("Não foi possível enviar agora. Tente de novo em instantes.", "Couldn't send right now. Please try again shortly."), "error");
  } finally {
    $("email-send").disabled = false;
  }
};

document.addEventListener("click", (event) => {
  const lang = event.target.closest("[data-set-lang]");
  if (lang) {
    LANG = lang.dataset.setLang === "en" ? "en" : "pt";
    localStorage.setItem("lang", LANG);
    applyLanguage();
  }
  const period = event.target.closest("[data-days]");
  if (period) {
    days = Number(period.dataset.days);
    localStorage.setItem("dashDays", String(days));
    applyFilters();
    load();
  }
});

$("synthetic").addEventListener("change", (event) => {
  synthetic = event.target.checked;
  localStorage.setItem("dashSynthetic", String(synthetic));
  updateExport();
  if (!$("analyst").hidden) renderAnalystContext();
  load();
});

// ---------- agente analista (AB#66) ----------
// /api -> /analyst/chat no mesmo API Management. O período e a chave de sintéticos da tela vão
// junto (validados no API Management); mudou o filtro, a conversa recomeça com o novo contexto.

const ANALYST_URL = API ? `${API.replace(/\/api$/, "")}/analyst/chat` : "";
let analystResponseId = null;
let analystContext = "";

const SUGGESTIONS = [
  ["Por que as vendas subiram ou caíram?", "Why did sales go up or down?"],
  ["O que mais puxou o resultado?", "What drove the result the most?"],
  ["Como está a aprovação dos pagamentos?", "How is the payment approval rate?"],
];

// Texto da IA: escapado e só com **negrito** e quebras de linha (nada vira HTML de verdade).
const formatReply = (text) => esc(text).replace(/\*\*(.+?)\*\*/g, "<b>$1</b>");

function analystMessage(text, who) {
  const bubble = document.createElement("div");
  bubble.className = `bubble ${who}`;
  if (who === "bot") bubble.innerHTML = formatReply(text);
  else bubble.textContent = text;
  $("analyst-messages").append(bubble);
  $("analyst-messages").scrollTop = $("analyst-messages").scrollHeight;
  return bubble;
}

function renderAnalystContext() {
  const context = `${days}|${synthetic}`;
  $("analyst-context").textContent = tr(
    `Últimos ${days} dias · ${synthetic ? "com" : "sem"} histórico sintético`,
    `Last ${days} days · ${synthetic ? "with" : "without"} synthetic history`);
  $("analyst-suggestions").innerHTML = SUGGESTIONS
    .map(([pt, en]) => `<button type="button" class="chip">${esc(tr(pt, en))}</button>`).join("");
  if (context !== analystContext) {
    analystContext = context;
    analystResponseId = null;
    $("analyst-messages").replaceChildren();
    analystMessage(tr(
      "Olá! Sou o agente analista. Pergunte por que as vendas mudaram no período desta tela: eu explico com os números do Analytics.",
      "Hi! I'm the analyst agent. Ask why sales changed in this screen's period: I explain it with the numbers from Analytics."), "bot");
  }
}

async function askAnalyst(text) {
  text = text.trim();
  if (!text || !ANALYST_URL) return;
  analystMessage(text, "me");
  $("analyst-input").value = "";
  $("analyst-send").disabled = true;
  const typing = analystMessage(tr("analisando os números…", "analyzing the numbers…"), "bot typing");
  try {
    const body = { message: text, lang: LANG, days, synthetic };
    if (analystResponseId) body.previousResponseId = analystResponseId;
    const response = await fetch(ANALYST_URL, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
      signal: AbortSignal.timeout(90000),
    });
    const reply = await response.json();
    if (reply.responseId) analystResponseId = reply.responseId;
    typing.remove();
    analystMessage(reply.reply || tr("Não consegui responder agora.", "I couldn't answer right now."), "bot");
  } catch {
    typing.remove();
    analystMessage(tr("O analista está indisponível agora. Tente de novo em instantes.",
      "The analyst is unavailable right now. Please try again shortly."), "bot error");
  } finally {
    $("analyst-send").disabled = false;
    $("analyst-input").focus();
  }
}

$("open-analyst").onclick = () => {
  renderAnalystContext();
  $("analyst").hidden = false;
  $("analyst-input").focus();
};
$("close-analyst").onclick = () => { $("analyst").hidden = true; };
$("analyst-form").onsubmit = (event) => { event.preventDefault(); askAnalyst($("analyst-input").value); };
$("analyst-suggestions").onclick = (event) => {
  const chip = event.target.closest(".chip");
  if (chip) askAnalyst(chip.textContent);
};

const tooltip = $("tooltip");
document.addEventListener("mousemove", (event) => {
  const target = event.target.closest("[data-tip]");
  if (!target) {
    tooltip.hidden = true;
    return;
  }
  tooltip.textContent = target.dataset.tip;
  tooltip.hidden = false;
  const x = Math.min(event.clientX + 14, window.innerWidth - tooltip.offsetWidth - 8);
  tooltip.style.left = `${x}px`;
  tooltip.style.top = `${event.clientY + 14}px`;
});

applyFilters();
applyLanguage();
load();
setInterval(load, REFRESH_MS);
