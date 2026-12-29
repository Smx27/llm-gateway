FROM node:24-alpine AS web
WORKDIR /app/web
RUN npm install -g pnpm@12
COPY web/package.json web/pnpm-lock.yaml ./
RUN pnpm install --frozen-lockfile
COPY web/ ./
RUN pnpm build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /app
COPY src/Gateway/Gateway.csproj src/Gateway/
RUN dotnet restore src/Gateway
COPY src/ src/
COPY --from=web /app/src/Gateway/wwwroot src/Gateway/wwwroot
RUN dotnet publish src/Gateway -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out .
RUN mkdir /data && chown $APP_UID /data
USER $APP_UID
ENV ASPNETCORE_URLS=http://+:8080 DataDir=/data
VOLUME /data
EXPOSE 8080
ENTRYPOINT ["dotnet", "Gateway.dll"]
