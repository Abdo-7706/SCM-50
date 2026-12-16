FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY Protos/ Protos/
COPY ServiceA/ServiceA.csproj ServiceA/
RUN dotnet restore ServiceA/ServiceA.csproj

COPY ServiceA/ ServiceA/
RUN dotnet publish ServiceA/ServiceA.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
COPY assignment-config.json .

EXPOSE 5001
ENTRYPOINT ["dotnet", "ServiceA.dll"]