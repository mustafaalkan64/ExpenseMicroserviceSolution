FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props IzometriCase.sln ./
COPY src/BuildingBlocks/ src/BuildingBlocks/
COPY src/Services/ExpenseService/ src/Services/ExpenseService/

RUN dotnet restore src/Services/ExpenseService/ExpenseService.Api/ExpenseService.Api.csproj
RUN dotnet publish src/Services/ExpenseService/ExpenseService.Api/ExpenseService.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "ExpenseService.Api.dll"]
