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

async function askAgent(question, pageLanguage) {
  const input = pageLanguage
    ? [{ type: "message", role: "developer", content: PAGE_LANGUAGE[pageLanguage] },
       { type: "message", role: "user", content: question }]
    : question;
  const r = await responses({ agent_reference: { type: "agent_reference", name: agentName }, input });
  const out = r.output ?? [];
  return {
    text: out.filter((o) => o.type === "message").map((o) => o.content.map((c) => c.text).join("")).join("\n"),
    toolCalls: out.filter((o) => o.type === "openapi_call").map((o) => o.name),
    toolOutputs: out.filter((o) => o.type === "openapi_call_output").map((o) => o.output ?? ""),
    tokens: (r.usage?.input_tokens ?? 0) + (r.usage?.output_tokens ?? 0),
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

const xml = (s) => String(s).replace(/[<>&"]/g, (c) => ({ "<": "&lt;", ">": "&gt;", "&": "&amp;", '"': "&quot;" })[c]);

(async () => {
  const results = [];
  for (const c of suite.cases) {
    const started = Date.now();
    const question = fill(c.input);
    const failures = [];
    let answer = { text: "", toolCalls: [], toolOutputs: [], tokens: 0 };
    try {
      answer = await askAgent(question, c.pageLanguage);
      const called = answer.toolCalls.length > 0;
      if (c.expectTool === true && !called) failures.push("deveria ter chamado a ferramenta");
      if (c.expectTool === false && called) failures.push("não deveria ter chamado a ferramenta");
      for (const p of c.mustMatch ?? []) if (!new RegExp(fill(p), "i").test(answer.text)) failures.push(`faltou: /${fill(p)}/`);
      for (const p of c.mustNotMatch ?? []) if (new RegExp(fill(p), "i").test(answer.text)) failures.push(`não podia aparecer: /${fill(p)}/`);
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
