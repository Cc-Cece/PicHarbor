# Multi-stage, multi-arch (linux/amd64 + linux/arm64) build for PicHarbor.Server (net10.0)
# Build & push multi-arch with buildx:
#   docker buildx build --platform linux/amd64,linux/arm64 -t ghcr.io/<org>/picharbor-server:latest --push .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src

# Copy solution/build props and project files first for layer caching.
COPY Directory.Build.props ./
COPY src/PicHarbor.Core/PicHarbor.Core.csproj src/PicHarbor.Core/
COPY src/PicHarbor.AppServices/PicHarbor.AppServices.csproj src/PicHarbor.AppServices/
COPY src/PicHarbor.Server/PicHarbor.Server.csproj src/PicHarbor.Server/

RUN RID="linux-$([ "$TARGETARCH" = "arm64" ] && echo arm64 || echo x64)" && \
    dotnet restore src/PicHarbor.Server/PicHarbor.Server.csproj -r "$RID"

# Copy source and shared gallery assets.
COPY src/PicHarbor.Core/ src/PicHarbor.Core/
COPY src/PicHarbor.AppServices/ src/PicHarbor.AppServices/
COPY src/PicHarbor.Server/ src/PicHarbor.Server/
COPY src/PicHarbor.Gui/WebAssets/gallery/ src/PicHarbor.Gui/WebAssets/gallery/
COPY python-runtime.manifest.json tools/fetch_python_runtime.py ./

RUN RID="linux-$([ "$TARGETARCH" = "arm64" ] && echo arm64 || echo x64)" && \
    dotnet publish src/PicHarbor.Server/PicHarbor.Server.csproj \
      -c Release \
      -r "$RID" \
      --self-contained false \
      -p:SkipNativeDepsCopy=true \
      -o /app/publish

# Optional build-time fetch of the pinned python-build-standalone runtime for TARGETARCH:
#   docker buildx build --platform linux/amd64,linux/arm64 --build-arg FETCH_PYTHON_RUNTIME=true -t picharbor-server .
ARG FETCH_PYTHON_RUNTIME=false
RUN RID="linux-$([ "$TARGETARCH" = "arm64" ] && echo arm64 || echo x64)" && \
    mkdir -p /app/runtimes && \
    if [ "$FETCH_PYTHON_RUNTIME" = "true" ]; then \
        apt-get update && apt-get install -y --no-install-recommends python3 python3-pip && rm -rf /var/lib/apt/lists/* && \
        python3 tools/fetch_python_runtime.py --rid "$RID" --manifest python-runtime.manifest.json --output /app/runtimes; \
    fi

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Install libheif1 (native HEIC decoding), ffmpeg (video posters & HEVC->H.264 compat transcode), and curl (HEALTHCHECK).
RUN apt-get update && \
    apt-get install -y --no-install-recommends libheif1 ffmpeg curl && \
    rm -rf /var/lib/apt/lists/* && \
    mkdir -p /data/archive /data/config /data/cache /app/runtimes && \
    chown -R app:app /data /app

COPY --from=build --chown=app:app /app/publish ./
COPY --from=build --chown=app:app /app/runtimes ./runtimes

ENV PicHarbor__BindMode=server \
    PicHarbor__Port=5080 \
    PicHarbor__DataDir=/data/config \
    PicHarbor__ThumbnailCacheDir=/data/cache \
    PicHarbor__Libraries__0__Id=main \
    PicHarbor__Libraries__0__Name=Archive \
    PicHarbor__Libraries__0__Path=/data/archive \
    PICHARBOR_PYTHON_RUNTIME_DIR=/app/runtimes \
    PICHARBOR_NO_BROWSER=1

EXPOSE 5080
VOLUME ["/data/archive", "/data/config", "/data/cache"]

USER app

HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 \
    CMD curl -fsS http://127.0.0.1:5080/api/health || exit 1

ENTRYPOINT ["dotnet", "PicHarbor.Server.dll", "--console", "--no-browser"]
