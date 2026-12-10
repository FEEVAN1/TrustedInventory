# Railway image for the worker (DEC-124): Railway builds one Dockerfile per service, without Compose build targets, so each service has
# its own file. Same pinned base images and locked restore as deploy/dotnet.Dockerfile; runs as the non-root 'app' user.
FROM mcr.microsoft.com/dotnet/sdk:10.0.201 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig TrustedInventory.slnx ./
COPY src/ src/
COPY db/ db/
COPY docs/entitlement-catalog.json docs/
COPY docs/openapi.yaml docs/
ENV CI=true
RUN dotnet restore src/TrustedInventory.Worker/TrustedInventory.Worker.csproj --locked-mode
RUN dotnet publish src/TrustedInventory.Worker/TrustedInventory.Worker.csproj -c Release --no-restore -o /out

FROM mcr.microsoft.com/dotnet/runtime:10.0.16
WORKDIR /app
COPY --from=build /out ./
USER $APP_UID
# No disk: objects and audit checkpoint copies go to S3-compatible buckets (Storage:Provider = s3).
ENTRYPOINT ["dotnet", "TrustedInventory.Worker.dll"]
