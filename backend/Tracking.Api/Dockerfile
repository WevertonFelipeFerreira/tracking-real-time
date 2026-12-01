# Multi-stage build; non-root runtime; fixed port 8080.
FROM mcr.microsoft.com/dotnet/sdk:10.0.401-noble AS build
WORKDIR /src
COPY Tracking.Api.csproj ./
RUN dotnet restore
COPY . .
RUN dotnet publish -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0.12-noble-chiseled AS runtime
WORKDIR /app
COPY --from=build /app/publish .
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080
USER app
HEALTHCHECK --timeout=4s CMD ["dotnet", "Tracking.Api.dll", "--health-check"]
ENTRYPOINT ["dotnet", "Tracking.Api.dll"]
