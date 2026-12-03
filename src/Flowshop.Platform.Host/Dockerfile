# Build from the repo root:  docker build -f src/Flowshop.Platform.Host/Dockerfile -t flowshop-platform .
# Runs the API + background worker (outbox). Migrations, once per deploy:  docker run ... flowshop-platform migrate
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
COPY . .
RUN dotnet publish src/Flowshop.Platform.Host/Flowshop.Platform.Host.csproj -c Release -o /app /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
COPY themes ./themes
ENV ASPNETCORE_HTTP_PORTS=8080 \
    Themes__ThemesRoot=themes
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Flowshop.Platform.Host.dll"]
