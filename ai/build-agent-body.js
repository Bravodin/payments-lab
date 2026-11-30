// Monta o corpo de uma versão de agente a partir da pasta do molde (agent.json, instructions.md, openapi.json).
//   node build-agent-body.js <pasta> <url da API> <arquivo de saída>
const fs = require("fs");
const path = require("path");
const [dir, apiUrl, out] = process.argv.slice(2);
const read = (f) => fs.readFileSync(path.join(dir, f), "utf8");

const agent = JSON.parse(read("agent.json"));
const tools = [];
if (fs.existsSync(path.join(dir, "openapi.json"))) {
  const spec = JSON.parse(read("openapi.json").replaceAll("__API_URL__", apiUrl));
  tools.push({
    type: "openapi",
    openapi: { name: agent.toolName ?? "api", description: spec.info.description, spec, auth: { type: "anonymous" } },
  });
}

fs.writeFileSync(out, JSON.stringify({
  description: agent.description,
  definition: {
    kind: "prompt",
    model: agent.model,
    instructions: read("instructions.md"),
    tools,
    // Opcionais no agent.json: temperatura (menor = respostas mais estáveis) e esforço de raciocínio.
    ...(agent.temperature !== undefined ? { temperature: agent.temperature } : {}),
    ...(agent.reasoningEffort ? { reasoning: { effort: agent.reasoningEffort } } : {}),
  },
}));
