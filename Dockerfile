ARG BUILD_FROM=ghcr.io/home-assistant/amd64-base:3.22

# Stage 1: build a trimmed, self-contained single-file binary for the add-on's architecture.
FROM mcr.microsoft.com/dotnet/sdk:11.0-alpine AS build
ARG BUILD_ARCH=amd64
WORKDIR /src
COPY Directory.Build.props ./
COPY src/BenchpressNotify/BenchpressNotify.csproj src/BenchpressNotify/
RUN case "$BUILD_ARCH" in \
      amd64) echo linux-musl-x64 ;; \
      aarch64) echo linux-musl-arm64 ;; \
      *) echo "unsupported arch: $BUILD_ARCH" >&2; exit 1 ;; \
    esac > /rid \
 && dotnet restore src/BenchpressNotify -r "$(cat /rid)"
COPY src/BenchpressNotify/ src/BenchpressNotify/
RUN dotnet publish src/BenchpressNotify -c Release -r "$(cat /rid)" --no-restore -o /out

# Stage 2: the Home Assistant base image (s6-overlay + bashio).
FROM $BUILD_FROM
RUN apk add --no-cache libstdc++ libgcc tzdata ca-certificates
COPY --from=build /out/BenchpressNotify /app/BenchpressNotify
COPY rootfs /
RUN chmod a+x /app/BenchpressNotify /etc/services.d/benchpress_notify/run
