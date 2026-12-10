# Railway image for the api (DEC-124): Railway builds one Dockerfile per service, without Compose build targets, so each service has
# its own file. Same pinned base images and locked restore as deploy/dotnet.Dockerfile; runs as the non-root 'app' user.
FROM mcr.microsoft.com/dotnet/sdk:10.0.201 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig TrustedInventory.slnx ./
COPY src/ src/
COPY db/ db/
COPY docs/entitlement-catalog.json docs/
COPY docs/openapi.yaml docs/
ENV CI=true
RUN dotnet restore src/TrustedInventory.Api/TrustedInventory.Api.csproj --locked-mode
RUN dotnet publish src/TrustedInventory.Api/TrustedInventory.Api.csproj -c Release --no-restore -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16
WORKDIR /app
COPY --from=build /out ./
USER $APP_UID
# The API listens on PORT when the host sets it (Railway), else 8080.
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["sh", "-c", "ASPNETCORE_HTTP_PORTS=${PORT:-8080} exec dotnet TrustedInventory.Api.dll"]
