# Railway image for the migrator (DEC-124): Railway builds one Dockerfile per service, without Compose build targets, so each service has
# its own file. Same pinned base images and locked restore as deploy/dotnet.Dockerfile; runs as the non-root 'app' user.
FROM mcr.microsoft.com/dotnet/sdk:10.0.201 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig TrustedInventory.slnx ./
COPY src/ src/
COPY db/ db/
COPY docs/entitlement-catalog.json docs/
COPY docs/openapi.yaml docs/
ENV CI=true
RUN dotnet restore src/TrustedInventory.Migrator/TrustedInventory.Migrator.csproj --locked-mode
RUN dotnet publish src/TrustedInventory.Migrator/TrustedInventory.Migrator.csproj -c Release --no-restore -o /out

FROM mcr.microsoft.com/dotnet/runtime:10.0.16
WORKDIR /app
COPY --from=build /out ./
# seed-catalog reads the fixture plan catalog from docs/ (relative to /app).
COPY --from=build /src/docs/entitlement-catalog.json docs/
USER $APP_UID
# One run per deployment: cluster roles (idempotent), migrations, then the plan catalog (no synthetic tenants or users).
ENTRYPOINT ["sh", "-c", "dotnet TrustedInventory.Migrator.dll bootstrap && dotnet TrustedInventory.Migrator.dll migrate && dotnet TrustedInventory.Migrator.dll seed-catalog"]
