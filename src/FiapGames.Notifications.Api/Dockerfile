# Base images are pinned by digest so a build is reproducible; Dependabot (docker ecosystem) proposes the bumps.
FROM mcr.microsoft.com/dotnet/sdk:10.0@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd AS build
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

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:446dbac5f41166b69462c29c109999b5bfc893993c4fe112cfe4a25e953272c5 AS runtime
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
