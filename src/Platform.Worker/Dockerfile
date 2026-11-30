# syntax=docker/dockerfile:1
# Build from the repository root:  docker build -f src/Platform.Worker/Dockerfile .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
# Build settings first (analyzers and warnings-as-errors apply in the image too), then project files for a
# cached restore, then the sources.
COPY Directory.Build.props .editorconfig ./
COPY src/Gateway.Integration/Gateway.Integration.csproj src/Gateway.Integration/
COPY src/Platform.Core/Platform.Core.csproj src/Platform.Core/
COPY src/Platform.Worker/Platform.Worker.csproj src/Platform.Worker/
RUN dotnet restore src/Platform.Worker/Platform.Worker.csproj
COPY src/Gateway.Integration/ src/Gateway.Integration/
COPY src/Platform.Core/ src/Platform.Core/
COPY src/Platform.Worker/ src/Platform.Worker/
# Publish restores again: some packages (e.g. the Blazor script assets) are only added once the
# sources (.razor files) are present, so a csproj-only restore is a cache warm-up, not the final one.
RUN dotnet publish src/Platform.Worker/Platform.Worker.csproj --configuration Release --output /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./
ENV DOTNET_NOLOGO=true
EXPOSE 8080
# Non-root user provided by the .NET base images.
USER $APP_UID
ENTRYPOINT ["dotnet", "Platform.Worker.dll"]
