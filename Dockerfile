FROM node:22-alpine AS ui
WORKDIR /repo/ui
COPY ui/package.json ui/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY ui/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS server
WORKDIR /repo
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Redeliver/Redeliver.csproj src/Redeliver/
RUN dotnet restore src/Redeliver
COPY src/ src/
COPY --from=ui /repo/src/Redeliver/wwwroot src/Redeliver/wwwroot
RUN dotnet publish src/Redeliver --no-restore --output /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=server /app .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Redeliver.dll"]
