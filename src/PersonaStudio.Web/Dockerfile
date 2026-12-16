# Build from the repository root: docker build -f src/PersonaStudio.Web/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first so the layer is cached until a project file changes.
COPY Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/PersonaStudio.Domain/PersonaStudio.Domain.csproj src/PersonaStudio.Domain/
COPY src/PersonaStudio.Safety/PersonaStudio.Safety.csproj src/PersonaStudio.Safety/
COPY src/PersonaStudio.Application/PersonaStudio.Application.csproj src/PersonaStudio.Application/
COPY src/PersonaStudio.Infrastructure/PersonaStudio.Infrastructure.csproj src/PersonaStudio.Infrastructure/
COPY src/PersonaStudio.Web/PersonaStudio.Web.csproj src/PersonaStudio.Web/
RUN dotnet restore src/PersonaStudio.Web/PersonaStudio.Web.csproj

COPY src/ src/
RUN dotnet publish src/PersonaStudio.Web/PersonaStudio.Web.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app .
# Built-in non-root user in the .NET images.
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "PersonaStudio.Web.dll"]
