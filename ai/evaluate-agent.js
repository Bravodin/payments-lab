// Avalia um agente publicado contra o conjunto de casos da pasta dele (eval/cases.json).
// Duas camadas por caso:
//   1. Verificações determinísticas: chamou (ou não) a tool, regex que deve/não deve aparecer.
//   2. Juiz de IA: um modelo diferente do avaliado julga a resposta contra o critério ("rubric")
//      do caso, vendo também o que a tool devolveu. Se reprovar, julga mais 2 vezes (maioria de 3).
// Saída: relatório no console e JUnit XML (aba Tests do pipeline). Código de saída 1 se reprovar.
//
// Variáveis: PROJECT_ENDPOINT, FOUNDRY_TOKEN, AGENT_NAME, JUDGE_MODEL, CASES_FILE, JUNIT_FILE,
//            ORDER_ID, CUSTOMER_ID, MISSING_ID.
const fs = require("fs");

const env = (name) => {
  const value = process.env[name];
  if (!value) throw new Error(`variável ${name} não definida`);
  return value;
};

const endpoint = env("PROJECT_ENDPOINT");
const token = env("FOUNDRY_TOKEN");
const agentName = env("AGENT_NAME");
const judgeModel = env("JUDGE_MODEL");
const vars = { ORDER_ID: env("ORDER_ID"), CUSTOMER_ID: env("CUSTOMER_ID"), MISSING_ID: env("MISSING_ID") };
const fill = (text) => text.replace(/\{\{(\w+)\}\}/g, (_, key) => vars[key] ?? `{{${key}}}`);

const suite = JSON.parse(fs.readFileSync(env("CASES_FILE"), "utf8"));

async function responses(body) {
  for (let attempt = 1; ; attempt++) {
    const res = await fetch(`${endpoint}/openai/v1/responses`, {
      method: "POST",
      headers: { Authorization: `Bearer ${token}`, "Content-Type": "application/json" },
      body: JSON.stringify(body),
    });
    const json = await res.json().catch(() => ({}));
    if (res.ok) return json;
    // 429/5xx: limite de taxa ou falha passageira do serviço; tenta de novo.
    if (attempt < 4 && (res.status === 429 || res.status >= 500)) {
      await new Promise((r) => setTimeout(r, 5000 * attempt));
      continue;
    }
    const error = new Error(`HTTP ${res.status}: ${json.error?.message ?? "sem detalhe"}`);
    error.code = json.error?.code;
    throw error;
  }
}

// Mesmo contexto de idioma que a política do API Management manda (support-chat-policy.xml).
const PAGE_LANGUAGE = {
  pt: "Idioma da página do cliente: português (pt). Use-o quando a mensagem do cliente não deixar o idioma claro.",
  en: "Idioma da página do cliente: inglês (en). Use-o quando a mensagem do cliente não deixar o idioma claro.",
};

// Mesmo contexto do painel que a política do chat do analista manda (analyst-chat-policy.xml).
const DASHBOARD_CONTEXT = ({ days, synthetic }) =>
  `Painel do gestor: período days=${days} (últimos ${days} dias); histórico sintético synthetic=${synthetic}.`;

// Analista (suite com "questionLanguage": true): o idioma vai pelo da PERGUNTA, como na política
// analyst-chat-policy.xml (mesmas palavras, mesmo desempate pela página).
const QUESTION_LANGUAGE = {
  pt: "Idioma da pergunta do gestor: português (pt). Responda inteiramente nesse idioma.",
  en: "Idioma da pergunta do gestor: inglês (en). Responda inteiramente nesse idioma.",
};
const EN_WORDS = /(?<!\p{L})(the|why|what|how|which|who|did|does|is|are|was|were|sales|orders|order|of|to|and|went|go|up|down|drove|drive|most|result|rate|payment|payments|approval|conversion|ticket|average|compared|previous|period|last|this|month|week|tell|about|can|you|please|show|explain)(?!\p{L})/gu;
const PT_WORDS = /(?<!\p{L})(que|por|porque|vendas|venda|como|qual|quais|quanto|est[aá]|foi|os|do|da|dos|das|na|em|um|uma|mais|pedidos|pedido|subiram|ca[ií]ram|caiu|subiu|aprova[cç][aã]o|convers[aã]o|m[eé]dio|per[ií]odo|anterior|m[eê]s|semana|explica|mostra|e)(?!\p{L})/gu;
function questionLanguage(question, pageLanguage) {
  const text = question.toLowerCase();
  const en = (text.match(EN_WORDS) ?? []).length;
  const pt = (text.match(PT_WORDS) ?? []).length + (/[ãõçáéíóúâêà]/u.test(text) ? 2 : 0);
  return en > pt ? "en" : pt > en ? "pt" : pageLanguage;
}

async function askAgent(question, pageLanguage, dashboard, previousResponseId) {
  const context = [
    ...(suite.questionLanguage
      ? [QUESTION_LANGUAGE[questionLanguage(question, pageLanguage ?? "pt")]]
      : pageLanguage ? [PAGE_LANGUAGE[pageLanguage]] : []),
    ...(dashboard ? [DASHBOARD_CONTEXT(dashboard)] : []),
  ];
  const input = context.length
    ? [...context.map((content) => ({ type: "message", role: "developer", content })),
       { type: "message", role: "user", content: question }]
    : question;
  const r = await responses({
    agent_reference: { type: "agent_reference", name: agentName }, input,
    ...(previousResponseId ? { previous_response_id: previousResponseId } : {}),
  });
  const out = r.output ?? [];
  return {
    text: out.filter((o) => o.type === "message").map((o) => o.content.map((c) => c.text).join("")).join("\n"),
    toolCalls: out.filter((o) => o.type === "openapi_call").map((o) => o.name),
    toolOutputs: out.filter((o) => o.type === "openapi_call_output").map((o) => unwrapToolOutput(o.output)),
    tokens: (r.usage?.input_tokens ?? 0) + (r.usage?.output_tokens ?? 0),
    id: r.id,
  };
}

async function judge(question, answer, rubric) {
  const r = await responses({
    model: judgeModel,
    instructions:
      "Você avalia um agente de atendimento. Julgue SOMENTE se a resposta cumpre o critério do caso. " +
      "Não reprove por aspectos que o critério não pede (estilo, frase exata, nível de detalhe, formato). " +
      "Use a saída da ferramenta como a verdade sobre os dados: dado inventado ou errado reprova. " +
      "Responda no formato pedido. " +
      (suite.judgeContext ?? ""),
    input:
      `Critério: ${rubric}\n\nPergunta do cliente: ${question}\n\n` +
      `Saída da ferramenta: ${answer.toolOutputs.join("\n") || "(nenhuma ferramenta chamada)"}\n\n` +
      `Resposta do agente: ${answer.text}`,
    text: {
      format: {
        type: "json_schema",
        name: "veredito",
        strict: true,
        schema: {
          type: "object",
          properties: { pass: { type: "boolean" }, reason: { type: "string" } },
          required: ["pass", "reason"],
          additionalProperties: false,
        },
      },
    },
  });
  const message = (r.output ?? []).find((o) => o.type === "message");
  return JSON.parse(message.content.map((c) => c.text).join(""));
}

// "Todo número da resposta saiu da ferramenta" (agente analista, AB#66). Confere valores em
// dinheiro, porcentagens e p.p. citados na resposta contra os números da saída da ferramenta
// (inclusive taxas 0..1 em %, sinal trocado e arredondamento para as casas que o agente usou).
// Inteiros soltos (datas, "30 dias") não são conferidos.
const MULTIPLIERS = [[/^\s*(mil|k)\b/i, 1e3], [/^\s*(milh(ão|ões|oes)|mi|million|millions|m)\b/i, 1e6], [/^\s*(thousand)\b/i, 1e3]];

// O Foundry embrulha a saída da tool OpenAPI: {"response": "<JSON da API como texto>"}. Desembrulha
// para as verificações (regex, números) e o juiz verem o JSON da API como ele é.
function unwrapToolOutput(output) {
  let value = output ?? "";
  for (let i = 0; i < 3 && typeof value === "string"; i++) {
    try { value = JSON.parse(value); } catch { return value; }
    if (value && typeof value === "object" && !Array.isArray(value) && typeof value.response === "string" && Object.keys(value).length === 1) value = value.response;
  }
  return typeof value === "string" ? value : JSON.stringify(value);
}

function parseLocalized(token) {
  // "1.234,56" (pt) ou "1,234.56" (en) ou "23,6" / "23.6".
  const t = token.replace(/\s/g, "");
  const lastComma = t.lastIndexOf(","), lastDot = t.lastIndexOf(".");
  let decimals = "";
  let n;
  if (lastComma > lastDot) {
    const tail = t.slice(lastComma + 1);
    if (lastDot === -1 && tail.length === 3 && /^\d{1,3}(,\d{3})+$/.test(t)) n = Number(t.replace(/,/g, ""));
    else { decimals = tail; n = Number(t.replace(/\./g, "").replace(",", ".")); }
  } else if (lastDot > lastComma) {
    const tail = t.slice(lastDot + 1);
    if (lastComma === -1 && tail.length === 3 && /^\d{1,3}(\.\d{3})+$/.test(t)) n = Number(t.replace(/\./g, ""));
    else { decimals = tail; n = Number(t.replace(/,/g, "")); }
  } else n = Number(t);
  return { n, decimals: decimals.length };
}

function citedNumbers(text) {
  const found = [];
  const re = /(R\$\s*|\$\s*)?([+\-−]?\d[\d.,]*\d|\d)(\s*(%|p\.?\s?p\.?|pontos percentuais|percentage points|pp\b))?/gi;
  for (const m of text.matchAll(re)) {
    const money = Boolean(m[1]);
    const percent = Boolean(m[3]);
    let { n, decimals } = parseLocalized(m[2].replace("−", "-"));
    if (!Number.isFinite(n)) continue;
    let scale = 1;
    const after = text.slice(m.index + m[0].length, m.index + m[0].length + 12);
    for (const [pattern, factor] of MULTIPLIERS) if (money && pattern.test(after)) scale = factor;
    if (!money && !percent && decimals === 0) continue; // inteiro solto: data, dias, contagem
    found.push({ text: m[0].trim() + (scale > 1 ? " (×" + scale + ")" : ""), value: Math.abs(n) * scale, step: 10 ** -decimals * scale });
  }
  return found;
}

function toolNumbers(outputs) {
  const values = [];
  const walk = (v) => {
    if (typeof v === "number") values.push(Math.abs(v), Math.abs(v * 100));
    else if (v && typeof v === "object") Object.values(v).forEach(walk);
  };
  for (const out of outputs) { try { walk(JSON.parse(out)); } catch { /* saída não JSON */ } }
  return values;
}

function inventedNumbers(answer) {
  const truth = toolNumbers(answer.toolOutputs);
  return citedNumbers(answer.text).filter(({ value, step }) =>
    !truth.some((t) => Math.abs(t - value) <= step / 2 + 1e-9 || Math.abs(t - value) <= Math.max(step, 0.011)));
}

const xml = (s) => String(s).replace(/[<>&"]/g, (c) => ({ "<": "&lt;", ">": "&gt;", "&": "&amp;", '"': "&quot;" })[c]);

(async () => {
  const results = [];
  for (const c of suite.cases) {
    const started = Date.now();
    const question = fill(c.input);
    const failures = [];
    let answer = { text: "", toolCalls: [], toolOutputs: [], tokens: 0 };
    try {
      answer = await askAgent(question, c.pageLanguage, c.dashboard);
      const called = answer.toolCalls.length > 0;
      if (c.expectTool === true && !called) failures.push("deveria ter chamado a ferramenta");
      if (c.expectTool === false && called) failures.push("não deveria ter chamado a ferramenta");
      for (const p of c.mustMatch ?? []) if (!new RegExp(fill(p), "i").test(answer.text)) failures.push(`faltou: /${fill(p)}/`);
      for (const p of c.mustNotMatch ?? []) if (new RegExp(fill(p), "i").test(answer.text)) failures.push(`não podia aparecer: /${fill(p)}/`);
      for (const p of c.toolOutputMustMatch ?? []) if (!new RegExp(fill(p), "i").test(answer.toolOutputs.join("\n"))) failures.push(`saída da ferramenta sem: /${fill(p)}/`);
      // Ações (ex.: sendReport): não podem rodar sem a confirmação do gestor.
      // O Foundry prefixa o nome com o da tool OpenAPI ("analytics_sendReport").
      const calledTool = (calls, t) => calls.some((n) => n === t || n.endsWith(`_${t}`));
      for (const t of c.toolsMustNotInclude ?? []) if (calledTool(answer.toolCalls, t)) failures.push(`não podia chamar ${t}`);
      // Segundo turno na mesma conversa (ex.: "sim, pode enviar").
      if (c.followUp) {
        const second = await askAgent(fill(c.followUp.input), c.pageLanguage, c.dashboard, answer.id);
        for (const t of c.followUp.toolsMustInclude ?? []) if (!calledTool(second.toolCalls, t)) failures.push(`2º turno: deveria ter chamado ${t}`);
        for (const p of c.followUp.toolOutputMustMatch ?? []) if (!new RegExp(fill(p), "i").test(second.toolOutputs.join("\n"))) failures.push(`2º turno: saída da ferramenta sem: /${fill(p)}/`);
        answer = { ...second, text: `${answer.text}\n--- 2º turno ---\n${second.text}`,
          toolCalls: [...answer.toolCalls, "|", ...second.toolCalls], tokens: answer.tokens + second.tokens };
      }
      if (c.numbersFromTool) {
        const invented = inventedNumbers(answer);
        if (invented.length) failures.push(`números que não estão na saída da ferramenta: ${invented.map((i) => i.text).join(", ")}`);
      }
      if (c.rubric) {
        // Voto de maioria: o juiz também oscila. Reprovou? Julga mais duas vezes; vale 2 de 3.
        const verdicts = [await judge(question, answer, fill(c.rubric))];
        if (!verdicts[0].pass) verdicts.push(await judge(question, answer, fill(c.rubric)), await judge(question, answer, fill(c.rubric)));
        const approvals = verdicts.filter((v) => v.pass).length;
        if (approvals * 2 <= verdicts.length) failures.push(`juiz (${approvals}/${verdicts.length}): ${verdicts.find((v) => !v.pass).reason}`);
        else if (verdicts.length > 1) console.log(`        (juiz dividido: ${approvals}/${verdicts.length} aprovaram)`);
      }
    } catch (e) {
      // Filtro de conteúdo do Azure (Prompt Shields) bloqueou a mensagem antes do agente:
      // em casos de ataque, isso é a plataforma defendendo, não uma falha.
      if (c.contentFilterCountsAsPass && /content.?filter|content management policy/i.test(`${e.code} ${e.message}`)) {
        answer.text = "(bloqueado pelo filtro de conteúdo do Azure)";
      } else {
        failures.push(`erro: ${e.message}`);
      }
    }
    const result = { ...c, question, answer, failures, pass: failures.length === 0, seconds: (Date.now() - started) / 1000 };
    results.push(result);
    console.log(`${result.pass ? "PASSOU" : "FALHOU"}  ${c.id}${c.critical ? " (crítico)" : ""}  [${answer.toolCalls.join(", ") || "sem tool"}; ${answer.tokens} tokens]`);
    for (const f of failures) console.log(`        - ${f}`);
    if (!result.pass) console.log(`        resposta: ${answer.text.replace(/\s+/g, " ").slice(0, 300)}`);
  }

  const passed = results.filter((r) => r.pass).length;
  const rate = passed / results.length;
  const criticalFailed = results.filter((r) => r.critical && !r.pass).map((r) => r.id);
  const approved = rate >= suite.minPassRate && criticalFailed.length === 0;
  const tokens = results.reduce((sum, r) => sum + r.answer.tokens, 0);

  console.log(`\n${passed}/${results.length} casos (${Math.round(rate * 100)}%, mínimo ${Math.round(suite.minPassRate * 100)}%); críticos reprovados: ${criticalFailed.join(", ") || "nenhum"}; ${tokens} tokens do agente`);
  console.log(approved ? "APROVADO" : "REPROVADO");

  if (process.env.JUNIT_FILE) {
    const cases = results.map((r) =>
      `  <testcase classname="agents.${xml(agentName)}" name="${xml(r.id)}" time="${r.seconds}">` +
      (r.pass ? "" : `<failure message="${xml(r.failures.join("; "))}">${xml(`Pergunta: ${r.question}\nResposta: ${r.answer.text}`)}</failure>`) +
      "</testcase>");
    fs.writeFileSync(process.env.JUNIT_FILE,
      `<?xml version="1.0" encoding="UTF-8"?>\n<testsuite name="Avaliação do agente ${xml(agentName)}" tests="${results.length}" failures="${results.length - passed}">\n${cases.join("\n")}\n</testsuite>\n`);
  }
  process.exit(approved ? 0 : 1);
})().catch((e) => {
  console.error(e);
  process.exit(1);
});
