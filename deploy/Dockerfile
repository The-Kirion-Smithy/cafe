FROM node:24-bookworm-slim AS web
WORKDIR /src/web
COPY web/package*.json ./
RUN npm ci --ignore-scripts && npm audit
COPY web/ ./
RUN VITE_CAFE_QUALIFICATION_BUSINESS=0 npm run build && touch dist/.cafe-ordinary-bundle
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/Cafe.Api/Cafe.Api.csproj -c Release -p:NuGetAudit=true -p:NuGetAuditMode=all -p:CafeQualificationHost=false -o /app
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
COPY --from=web /src/web/dist /app/web
ENV CAFE_HOST_MODE=production CAFE_WEB_ROOT=/app/web
USER $APP_UID
ENTRYPOINT ["dotnet","Cafe.Api.dll"]
