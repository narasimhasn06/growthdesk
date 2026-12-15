# Day 9 Part B: one Render free web service runs the gateway, the CRM service and the Messaging service in a
# single container (Render's free plan gives one small instance per service; three services would sleep apart).
# Build context = repo root. Render settings: Docker, Dockerfile path deploy/render/Dockerfile, region Oregon
# (Google's Gemini API refuses some regions, as ClaimsDesk found on Render Singapore), health check /health.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY shared/GrowthDesk.Shared/GrowthDesk.Shared.csproj shared/GrowthDesk.Shared/
COPY gateway/GrowthDesk.Gateway/GrowthDesk.Gateway.csproj gateway/GrowthDesk.Gateway/
COPY services/crm/GrowthDesk.Crm.Api/GrowthDesk.Crm.Api.csproj services/crm/GrowthDesk.Crm.Api/
COPY services/messaging/GrowthDesk.Messaging.Api/GrowthDesk.Messaging.Api.csproj services/messaging/GrowthDesk.Messaging.Api/
RUN dotnet restore gateway/GrowthDesk.Gateway/GrowthDesk.Gateway.csproj \
 && dotnet restore services/crm/GrowthDesk.Crm.Api/GrowthDesk.Crm.Api.csproj \
 && dotnet restore services/messaging/GrowthDesk.Messaging.Api/GrowthDesk.Messaging.Api.csproj
COPY shared/ shared/
COPY gateway/ gateway/
COPY services/ services/
RUN dotnet publish gateway/GrowthDesk.Gateway/GrowthDesk.Gateway.csproj -c Release -o /app/gateway --no-restore \
 && dotnet publish services/crm/GrowthDesk.Crm.Api/GrowthDesk.Crm.Api.csproj -c Release -o /app/crm --no-restore \
 && dotnet publish services/messaging/GrowthDesk.Messaging.Api/GrowthDesk.Messaging.Api.csproj -c Release -o /app/messaging --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
COPY deploy/render/start.sh /app/start.sh
# A Windows checkout may give the script CRLF endings, which bash refuses
RUN sed -i 's/\r$//' /app/start.sh && chmod +x /app/start.sh
# Three .NET processes share 512 MB: workstation GC and conserve-memory keep each one small
ENV DOTNET_gcServer=0 \
    DOTNET_GCConserveMemory=5 \
    ASPNETCORE_ENVIRONMENT=Production
USER $APP_UID
CMD ["/app/start.sh"]
