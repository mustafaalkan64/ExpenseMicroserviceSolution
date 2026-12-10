FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props IzometriCase.sln ./
COPY src/BuildingBlocks/ src/BuildingBlocks/
COPY src/Services/NotificationService/ src/Services/NotificationService/

RUN dotnet restore src/Services/NotificationService/NotificationService.Api/NotificationService.Api.csproj
RUN dotnet publish src/Services/NotificationService/NotificationService.Api/NotificationService.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "NotificationService.Api.dll"]
