FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY Protos/ Protos/
COPY ServiceB/ServiceB.csproj ServiceB/
RUN dotnet restore ServiceB/ServiceB.csproj

COPY ServiceB/ ServiceB/
RUN dotnet publish ServiceB/ServiceB.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
COPY assignment-config.json .

EXPOSE 5002
ENTRYPOINT ["dotnet", "ServiceB.dll"]