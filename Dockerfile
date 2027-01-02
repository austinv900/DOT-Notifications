# syntax=docker/dockerfile:1

# The output is portable IL, so always build on the native platform, even for arm64 images.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY . .
RUN dotnet restore DotNotify.slnx

FROM build AS publish
RUN dotnet publish src/DotNotify.Web -c Release --no-restore -o /app /p:UseAppHost=false \
 && dotnet publish plugins/DotNotify.Plugin.Wsdot -c Release --no-restore -o /app/plugins/wsdot \
 && dotnet publish plugins/DotNotify.Plugin.Idaho -c Release --no-restore -o /app/plugins/idaho \
 && dotnet publish plugins/DotNotify.Plugin.Oregon -c Release --no-restore -o /app/plugins/oregon \
 && mkdir /data

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_NOLOGO=1
COPY --from=publish /app .
# A new volume copies this owner, so the app can write to it without running as root.
COPY --from=publish --chown=$APP_UID:$APP_UID /data /data
VOLUME /data
USER $APP_UID
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --start-period=60s \
  CMD ["dotnet", "DotNotify.Web.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "DotNotify.Web.dll"]
