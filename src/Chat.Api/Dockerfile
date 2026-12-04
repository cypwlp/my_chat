# Multi-stage build for the API. Context is the repository root so the project
# references resolve.
# The SPA is built first and copied into the API image's wwwroot.
FROM node:22-alpine AS web
# Set to "/chat/" when the app is mounted under a path prefix.
ARG VITE_BASE=/
ENV VITE_BASE=${VITE_BASE}
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/Chat.Domain/Chat.Domain.csproj src/Chat.Domain/
COPY src/Chat.Infrastructure/Chat.Infrastructure.csproj src/Chat.Infrastructure/
COPY src/Chat.Api/Chat.Api.csproj src/Chat.Api/
RUN dotnet restore src/Chat.Api/Chat.Api.csproj

COPY src/ src/
RUN dotnet publish src/Chat.Api/Chat.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .
COPY --from=web /web/dist ./wwwroot

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Chat.Api.dll"]
