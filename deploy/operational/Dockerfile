ARG NODE_BASE
ARG SDK_BASE
ARG RUNTIME_BASE
FROM ${NODE_BASE} AS web
WORKDIR /src/web
COPY vendor/forge-operational-lifecycle/typescript /src/vendor/forge-operational-lifecycle/typescript
COPY web/package*.json ./
RUN npm ci --ignore-scripts && npm audit
COPY web/ ./
RUN npm run build:operational

FROM ${SDK_BASE} AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/Cafe.Api/Cafe.Api.csproj -c Release -p:CafeOperational=true -p:NuGetAudit=true -p:NuGetAuditMode=all -o /app

FROM ${RUNTIME_BASE}
WORKDIR /app
COPY --from=build /app .
COPY --from=web /src/web/dist-operational /app/web
ENV CAFE_WEB_ROOT=/app/web ASPNETCORE_ENVIRONMENT=Operational CAFE_HOST_MODE=operational
USER $APP_UID
ENTRYPOINT ["dotnet","Cafe.Api.dll"]
