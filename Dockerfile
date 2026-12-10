# Sim Business: web app + generator in one container.

# 1) Build the React front end.
FROM node:22-alpine AS web
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
RUN npm run build

# 2) Build the ASP.NET Core app (with the Npgsql driver).
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY src/Tx.Core/Tx.Core.csproj src/Tx.Core/
COPY src/Tx.Data.Npgsql/Tx.Data.Npgsql.csproj src/Tx.Data.Npgsql/
COPY src/Tx.Server/Tx.Server.csproj src/Tx.Server/
COPY src/Tx.Web/Tx.Web.csproj src/Tx.Web/
RUN dotnet restore src/Tx.Web/Tx.Web.csproj
COPY src/ src/
RUN dotnet publish src/Tx.Web/Tx.Web.csproj -c Release --no-restore -o /app
COPY --from=web /web/dist /app/wwwroot

# 3) Runtime image.
FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_RUNNING_IN_CONTAINER=true
EXPOSE 8080
ENTRYPOINT ["dotnet", "Tx.Web.dll"]
