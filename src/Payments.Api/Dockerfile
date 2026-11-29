# Build: na raiz do repositório
#   docker build -f src/Payments.Api/Dockerfile -t payments-api .

# Estágio 1: compila e publica com o SDK.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore primeiro, só com os arquivos de projeto: a camada fica em cache
# enquanto as dependências não mudarem.
# Configurações de build e de análise de código da solução.
COPY Directory.Build.props .editorconfig ./
COPY src/Payments.Api/Payments.Api.csproj src/Payments.Api/
RUN dotnet restore src/Payments.Api/Payments.Api.csproj

COPY src/Payments.Api/ src/Payments.Api/
RUN dotnet publish src/Payments.Api/Payments.Api.csproj     --configuration Release     --no-restore     --output /app/publish     /p:UseAppHost=false

# Estágio 2: só o runtime do ASP.NET (sem SDK, sem código-fonte).
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

# Usuário sem privilégios, já existente na imagem oficial (uid 1654).
USER $APP_UID

# A imagem oficial escuta em 8080 (ASPNETCORE_HTTP_PORTS).
EXPOSE 8080

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Payments.Api.dll"]
