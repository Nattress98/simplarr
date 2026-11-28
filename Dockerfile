FROM node:24-alpine AS web-build
WORKDIR /web
COPY apps/web/package*.json ./
RUN npm ci
COPY apps/web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS publish
WORKDIR /src
COPY src/Signal.Api/Signal.Api.csproj src/Signal.Api/
RUN dotnet restore src/Signal.Api/Signal.Api.csproj
COPY src/Signal.Api/ src/Signal.Api/
COPY --from=web-build /web/dist/ src/Signal.Api/wwwroot/
RUN dotnet publish src/Signal.Api/Signal.Api.csproj --configuration Release --output /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=publish /app/publish/ ./
RUN apt-get update && apt-get install -y --no-install-recommends curl && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /data && chown app:app /data
ENV ASPNETCORE_HTTP_PORTS=8080
ENV SIGNAL_DB_PATH=/data/signal.db
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 CMD curl --fail http://localhost:8080/api/v1/health || exit 1
USER app
ENTRYPOINT ["dotnet", "Signal.Api.dll"]
