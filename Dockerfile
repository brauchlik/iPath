# syntax=docker/dockerfile:1
# Builds the same image as "deploy/publish.ps1 -Container": the API with the built UI in wwwroot, non-root (uid 1654), port 8080.
# Build context is the repository root. Used by deploy/portainer-stack.yml.

FROM docker.io/library/node:22-alpine AS ui
WORKDIR /src/ui
# The UI build copies the licence notices into dist (third-party-notices.txt); vite.config.ts reads them from ../THIRD-PARTY-NOTICES.md.
COPY THIRD-PARTY-NOTICES.md /src/
COPY ui/package.json ui/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY ui/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS publish
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/ src/
# The licence notices go into the publish output (see IncludeLicenceNotices in iPath.Api.csproj): the publish fails without them.
COPY THIRD-PARTY-NOTICES.md ./
COPY licenses/ licenses/
# The csproj takes the built UI from ../../ui/dist and fails the publish without it.
COPY --from=ui /src/ui/dist ui/dist
RUN dotnet publish src/iPath.Api/iPath.Api.csproj -c Release -o /app/publish --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=publish /app/publish ./
# VERSION2: which build this is (the About page and GET /api/version show it). Pass --build-arg IPATH_COMMIT=$(git rev-parse --short HEAD)
# --build-arg IPATH_BUILT_ON=$(date -u +%FT%TZ); without them the commit shows as "unknown". The server ignores values that are not a hex commit or an ISO time.
# Declared late on purpose: a new commit changes only this layer, not the UI and publish layers above.
ARG IPATH_COMMIT=unknown
ARG IPATH_BUILT_ON=
ENV IPATH_BUILD_COMMIT=${IPATH_COMMIT} \
    IPATH_BUILD_TIME=${IPATH_BUILT_ON}
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER 1654
ENTRYPOINT ["dotnet", "iPath.Api.dll"]
