# Build stage
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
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

EXPOSE 8080
EXPOSE 8081

# The aspnet image has no USER, so the process runs as root and can write here.
# Ownership is the built-in app user so a future non-root USER still can.
# docker-compose mounts a per-stack named volume on this path; a new volume
# inherits this directory's owner and mode.
RUN mkdir -p /var/budget/dataprotection-keys \
    && chown "$APP_UID:app" /var/budget/dataprotection-keys \
    && chmod 700 /var/budget/dataprotection-keys

COPY --from=publish /app/publish .

# Entry point
ENTRYPOINT ["dotnet", "BudgetApp.Web.dll"]
