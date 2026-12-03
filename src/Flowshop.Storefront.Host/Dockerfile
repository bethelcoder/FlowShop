# Build from the repo root:  docker build -f src/Flowshop.Storefront.Host/Dockerfile -t flowshop-storefront .
# Stateless: scale out freely behind the CDN / load balancer.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
COPY . .
RUN dotnet publish src/Flowshop.Storefront.Host/Flowshop.Storefront.Host.csproj -c Release -o /app /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
COPY themes ./themes
ENV ASPNETCORE_HTTP_PORTS=8080 \
    Themes__ThemesRoot=themes
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Flowshop.Storefront.Host.dll"]
