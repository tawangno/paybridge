# syntax=docker/dockerfile:1
# Build from the repository root:  docker build -f src/MockProviders.Host/Dockerfile .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
# Build settings first (analyzers and warnings-as-errors apply in the image too), then project files for a
# cached restore, then the sources.
COPY Directory.Build.props .editorconfig ./
COPY src/MockProviders.Host/MockProviders.Host.csproj src/MockProviders.Host/
RUN dotnet restore src/MockProviders.Host/MockProviders.Host.csproj
COPY src/MockProviders.Host/ src/MockProviders.Host/
# Publish restores again: some packages (e.g. the Blazor script assets) are only added once the
# sources (.razor files) are present, so a csproj-only restore is a cache warm-up, not the final one.
RUN dotnet publish src/MockProviders.Host/MockProviders.Host.csproj --configuration Release --output /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./
ENV DOTNET_NOLOGO=true
EXPOSE 8080
# Non-root user provided by the .NET base images.
USER $APP_UID
ENTRYPOINT ["dotnet", "MockProviders.Host.dll"]
