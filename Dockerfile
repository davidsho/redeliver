# Both build stages run on the builder's own platform, because what they make runs on any. Only the last stage is built
# for each platform, and it runs nothing, so one machine can build them all.
FROM --platform=$BUILDPLATFORM node:22-alpine AS ui
WORKDIR /repo/ui
COPY ui/package.json ui/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY ui/ ./
RUN npm run build

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS server
WORKDIR /repo
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Redeliver/Redeliver.csproj src/Redeliver/
RUN dotnet restore src/Redeliver
COPY src/ src/
COPY --from=ui /repo/src/Redeliver/wwwroot src/Redeliver/wwwroot
ARG VERSION=0.0.0-dev
# Without the launcher, which would only run on the builder's platform.
RUN dotnet publish src/Redeliver --no-restore --output /app -p:Version="$VERSION" -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=server /app .
USER $APP_UID
EXPOSE 8080
# If the app stops answering, Docker says so after three failures, so within 90 seconds. It checks more often while the
# container starts.
HEALTHCHECK --interval=20s --timeout=10s --retries=3 --start-period=30s --start-interval=2s \
  CMD ["dotnet", "Redeliver.dll", "check-health"]
ENTRYPOINT ["dotnet", "Redeliver.dll"]
