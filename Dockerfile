FROM mcr.microsoft.com/dotnet/sdk:11.0.100-resolute@sha256:df45bb838cf806ad4436aac1bf2246187824dd6b87c7c6d08b35238a33a57112 AS build
ARG MONKEYSPHERE_VERSION=0.8.0-alpha.1
ARG MONKEYSPHERE_REVISION=unknown
WORKDIR /src
COPY . .
RUN dotnet restore Monkeysphere.slnx --locked-mode -p:RuntimeFrameworkVersion=11.0.0
RUN dotnet publish src/Monkeysphere.Web/Monkeysphere.Web.csproj --configuration Release --runtime linux-x64 --self-contained false --no-restore --output /app/publish -p:RuntimeFrameworkVersion=11.0.0 -p:Version=$MONKEYSPHERE_VERSION -p:SourceRevisionId=$MONKEYSPHERE_REVISION \
    && find /app/publish -type f -name '*.pdb' -delete

FROM mcr.microsoft.com/dotnet/aspnet:11.0.0-resolute@sha256:529e320c926237e4e65460db697c580d8f83c0c573bb340e6846a7e8d46cb8bf AS runtime
ARG MONKEYSPHERE_VERSION=0.8.0-alpha.1
ARG MONKEYSPHERE_REVISION=unknown
ARG SOURCE_DIGEST=not-recorded
ENV APPLICATION_SOURCE_REVISION=$MONKEYSPHERE_REVISION APPLICATION_BUILD_ID=$SOURCE_DIGEST
LABEL org.opencontainers.image.title="Monkeysphere" \
      org.opencontainers.image.description="Private, self-hosted relationship memory" \
      org.opencontainers.image.source="https://github.com/Wixely/Monkeysphere" \
      org.opencontainers.image.licenses="MIT" \
      org.opencontainers.image.version="$MONKEYSPHERE_VERSION" \
      org.opencontainers.image.revision="$MONKEYSPHERE_REVISION"
WORKDIR /app
COPY --from=build /app/publish .
RUN mkdir -p /data && chown -R 1654:1654 /data
USER 1654
ENV ASPNETCORE_URLS=http://+:8080
ENV MONKEYSPHERE_DATA_ROOT=/data
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 CMD ["dotnet", "Monkeysphere.Web.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "Monkeysphere.Web.dll"]
