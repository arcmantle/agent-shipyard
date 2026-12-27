# The production API image. Build from the logbook-net folder:
#   docker build --platform linux/amd64 -f docker/api.Dockerfile --build-arg APP_VERSION=0.1.0 .
# Both base images are official Microsoft images, pinned by the digest of their multi-platform index (the tag 11.0 is only a note).
# Change a digest only after `docker buildx imagetools inspect <image>:11.0` shows a linux/amd64 manifest for it.

# The build runs on the build machine, and the output is portable (no runtime identifier), so the linux/amd64 image needs no emulated build.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0@sha256:6a14ece77c00a311b43289dd63ba7ae5aec70242374648fb9c32e629a1434f7d AS build

WORKDIR /source
COPY global.json Directory.Build.props Directory.Packages.props nuget.config ./
COPY src ./src
COPY plugin ./plugin
ARG APP_VERSION=0.1.0
RUN test -n "$APP_VERSION" \
	&& dotnet publish src/AgentLogbook.ProductionApi/AgentLogbook.ProductionApi.csproj \
		--configuration Release --output /out -p:UseAppHost=false -p:Version="$APP_VERSION" --nologo

FROM mcr.microsoft.com/dotnet/aspnet:11.0@sha256:ec42ae2b180bd5ac1bb71d9aa746edacde13428a75ebc4d859917742a63edc30 AS runtime

# The deployment contract: HOST and PORT default to 0.0.0.0:8080. The site is embedded in the application, so the image has no other files.
ENV HOST=0.0.0.0 PORT=8080
WORKDIR /app
COPY --from=build /out/ ./
# The base image has the non-root user `app` (UID 1654). The number lets a platform check that the user is not root.
USER 1654
EXPOSE 8080
ENTRYPOINT ["dotnet", "AgentLogbook.ProductionApi.dll"]
