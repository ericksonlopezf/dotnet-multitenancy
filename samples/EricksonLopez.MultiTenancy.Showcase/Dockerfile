# Copyright © Erickson Lopez. MIT License.
# Multi-stage hardened build for EricksonLopez.MultiTenancy.Showcase (.NET 10.0 LTS)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /app

# Copy solution, central package management, and NuGet configuration
COPY EricksonLopez.MultiTenancy.slnx ./
COPY Directory.Build.props ./
COPY Directory.Packages.props ./
COPY NuGet.config ./

COPY src/ ./src/
COPY samples/ ./samples/

# Restore and publish the showcase application
WORKDIR /app/samples/EricksonLopez.MultiTenancy.Showcase
RUN dotnet restore -f net10.0
RUN dotnet publish -c Release -f net10.0 --no-restore -o /out

# Runtime stage (non-root execution)
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /out ./

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

USER $APP_UID

HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 \
  CMD ["dotnet", "EricksonLopez.MultiTenancy.Showcase.dll", "--healthcheck"]

ENTRYPOINT ["dotnet", "EricksonLopez.MultiTenancy.Showcase.dll", "--server"]
