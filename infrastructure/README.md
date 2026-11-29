# Infraestrutura (Bicep)

- `main.bicep`: ponto de entrada, no escopo da assinatura.
- `environments/`: um arquivo `.bicepparam` por ambiente.
- `modules/`: um módulo por recurso, criado quando o recurso for necessário.

Comandos a executar na raiz do repositório:

```powershell
# validar a sintaxe
az bicep build --file infrastructure/main.bicep --stdout

# ver o que mudaria, sem aplicar
az deployment sub what-if --location brazilsouth --parameters infrastructure/environments/dev.bicepparam

# aplicar
az deployment sub create --location brazilsouth --parameters infrastructure/environments/dev.bicepparam

# derrubar o ambiente para não consumir créditos
az group delete --name rg-payments-dev
```
