# syntax=docker/dockerfile:1
#
# AERS server image (contract A86). The build context is the SOLUTION ROOT:
#   docker build -f src/AERS/Dockerfile -t aers/api:local .
# The same image runs the web host and the one-shot migrator ("dotnet API.dll --migrate-only").

# ---- Stage 1: build ---------------------------------------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG GIT_COMMIT=unknown
WORKDIR /src

# Copy only the project files first, so the restore layer is cached until a package reference changes.
COPY src/AERS/Domain/Domain.csproj src/AERS/Domain/
COPY src/AERS/Application/Application.csproj src/AERS/Application/
COPY src/AERS/Infrastructure/Infrastructure.csproj src/AERS/Infrastructure/
COPY src/AERS/API/API.csproj src/AERS/API/
RUN dotnet restore src/AERS/API/API.csproj

COPY src/AERS/ src/AERS/
RUN dotnet publish src/AERS/API/API.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false -p:SourceRevisionId=$GIT_COMMIT

# ---- Stage 2: runtime -------------------------------------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production
EXPOSE 8080

# Non-root: APP_UID is defined by the official .NET images (user "app").
USER $APP_UID

# The aspnet image ships neither curl nor wget. bash, head and grep are part of the Debian base image, so the probe talks
# HTTP/1.0 over bash's /dev/tcp and looks for "200" in the status line of GET /health.
HEALTHCHECK --interval=10s --timeout=3s --start-period=20s --retries=3 \
  CMD bash -c 'exec 3<>/dev/tcp/127.0.0.1/8080 && printf "GET /health HTTP/1.0\r\nHost: localhost\r\n\r\n" >&3 && head -n 1 <&3 | grep -q " 200 "'

ENTRYPOINT ["dotnet", "API.dll"]
