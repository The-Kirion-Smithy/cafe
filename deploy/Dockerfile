ARG NODE_BASE=node:24-bookworm-slim
ARG SDK_BASE=mcr.microsoft.com/dotnet/sdk:10.0
ARG RUNTIME_BASE=mcr.microsoft.com/dotnet/aspnet:10.0
FROM ${NODE_BASE} AS web
WORKDIR /src/web
COPY vendor/forge-operational-lifecycle/typescript /src/vendor/forge-operational-lifecycle/typescript
COPY web/package*.json ./
RUN npm ci --ignore-scripts && npm audit
COPY web/ ./
RUN VITE_CAFE_QUALIFICATION_BUSINESS=0 npm run build && touch dist/.cafe-ordinary-bundle
FROM ${SDK_BASE} AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/Cafe.Api/Cafe.Api.csproj -c Release -p:NuGetAudit=true -p:NuGetAuditMode=all -p:CafeQualificationHost=false -o /app
FROM ${RUNTIME_BASE}
WORKDIR /app
COPY --from=build /app .
COPY --from=web /src/web/dist /app/web
ENV CAFE_HOST_MODE=production CAFE_WEB_ROOT=/app/web
USER $APP_UID
ENTRYPOINT ["dotnet","Cafe.Api.dll"]
