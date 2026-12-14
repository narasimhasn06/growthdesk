FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY shared/GrowthDesk.Shared/GrowthDesk.Shared.csproj shared/GrowthDesk.Shared/
COPY services/messaging/GrowthDesk.Messaging.Api/GrowthDesk.Messaging.Api.csproj services/messaging/GrowthDesk.Messaging.Api/
RUN dotnet restore services/messaging/GrowthDesk.Messaging.Api/GrowthDesk.Messaging.Api.csproj
COPY shared/ shared/
COPY services/messaging/ services/messaging/
RUN dotnet publish services/messaging/GrowthDesk.Messaging.Api/GrowthDesk.Messaging.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
ENTRYPOINT ["dotnet", "GrowthDesk.Messaging.Api.dll"]