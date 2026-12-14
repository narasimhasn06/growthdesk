FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY shared/GrowthDesk.Shared/GrowthDesk.Shared.csproj shared/GrowthDesk.Shared/
COPY gateway/GrowthDesk.Gateway/GrowthDesk.Gateway.csproj gateway/GrowthDesk.Gateway/
RUN dotnet restore gateway/GrowthDesk.Gateway/GrowthDesk.Gateway.csproj
COPY shared/ shared/
COPY gateway/ gateway/
RUN dotnet publish gateway/GrowthDesk.Gateway/GrowthDesk.Gateway.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
ENTRYPOINT ["dotnet", "GrowthDesk.Gateway.dll"]