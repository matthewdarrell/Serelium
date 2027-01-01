# Build stage
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

# Copy solution and project files
COPY BudgetApp.sln ./
COPY BudgetApp.Core/BudgetApp.Core.csproj BudgetApp.Core/
COPY BudgetApp.Application/BudgetApp.Application.csproj BudgetApp.Application/
COPY BudgetApp.Infrastructure/BudgetApp.Infrastructure.csproj BudgetApp.Infrastructure/
COPY BudgetApp.Web/BudgetApp.Web.csproj BudgetApp.Web/
COPY BudgetApp.Tests/BudgetApp.Tests.csproj BudgetApp.Tests/

# Restore dependencies (only for main projects, not tests)
RUN dotnet restore BudgetApp.Web/BudgetApp.Web.csproj

# Copy everything else
COPY . .

# Build the application
WORKDIR /src/BudgetApp.Web
RUN dotnet build -c Release -o /app/build

# Publish stage
FROM build AS publish
RUN dotnet publish -c Release -o /app/publish /p:UseAppHost=false

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS final
WORKDIR /app

RUN apt-get update \
    && apt-get upgrade -y \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

EXPOSE 8080
EXPOSE 8081

# Named volume mounts inherit this directory's owner. The process runs as the
# built-in non-root app user.
RUN mkdir -p /var/budget/dataprotection-keys \
    && chown "$APP_UID:app" /var/budget/dataprotection-keys \
    && chmod 700 /var/budget/dataprotection-keys

COPY --from=publish /app/publish .

USER $APP_UID

HEALTHCHECK --interval=10s --timeout=3s --start-period=40s --retries=5 \
    CMD curl -fsS http://127.0.0.1:8080/healthz || exit 1

ENTRYPOINT ["dotnet", "BudgetApp.Web.dll"]
