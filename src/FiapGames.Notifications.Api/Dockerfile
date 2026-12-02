# Base images are pinned by digest so a build is reproducible; Dependabot (docker ecosystem) proposes the bumps.
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:046c6df62a10abcd536338aeefa0aba0faa63d028f35250e50ef62feb2a034db AS build
WORKDIR /src

# git is needed only to bake this image's own commit SHA into
# build-info.json below — see notes.md for why that replaced the old
# --build-arg BUILD_SHA/BUILD_TIME dance (it was easy to forget to pass, or
# to pass computed against a not-yet-committed HEAD).
RUN apt-get update && apt-get install -y --no-install-recommends git && rm -rf /var/lib/apt/lists/*

COPY src/FiapGames.Notifications.Api/FiapGames.Notifications.Api.csproj src/FiapGames.Notifications.Api/
RUN dotnet restore src/FiapGames.Notifications.Api/FiapGames.Notifications.Api.csproj

# The build context is this repo's own root now (not just the service
# folder) specifically so .git is present here for the next step.
COPY . .
RUN echo "{\"sha\":\"$(git rev-parse HEAD)\",\"buildTime\":\"$(date -u +%Y-%m-%dT%H:%M:%SZ)\"}" > /build-info.json

RUN dotnet publish src/FiapGames.Notifications.Api/FiapGames.Notifications.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:8f53668f73aeeaa7a97b2306c11c982889bbb9e2f30f2054e791ebc42658aa1c AS runtime
WORKDIR /app

# Pick up the OS security fixes published since the base image was built (a scan found fixed HIGH advisories in
# packages such as apt that the pinned base still carried). Runs as root, before dropping privileges below.
RUN apt-get update && apt-get upgrade -y --no-install-recommends && rm -rf /var/lib/apt/lists/*

# Numeric UID (the "app" user of the .NET images, 1654): the cluster's runAsNonRoot check can verify a number.
USER 1654

COPY --from=build /app/publish .
COPY --from=build /build-info.json .

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "FiapGames.Notifications.Api.dll"]
