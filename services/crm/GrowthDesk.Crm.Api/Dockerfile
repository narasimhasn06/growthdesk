FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY shared/GrowthDesk.Shared/GrowthDesk.Shared.csproj shared/GrowthDesk.Shared/
COPY services/crm/GrowthDesk.Crm.Api/GrowthDesk.Crm.Api.csproj services/crm/GrowthDesk.Crm.Api/
RUN dotnet restore services/crm/GrowthDesk.Crm.Api/GrowthDesk.Crm.Api.csproj
COPY shared/ shared/
COPY services/crm/ services/crm/
RUN dotnet publish services/crm/GrowthDesk.Crm.Api/GrowthDesk.Crm.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
ENTRYPOINT ["dotnet", "GrowthDesk.Crm.Api.dll"]
