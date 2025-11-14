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

COPY --from=publish /app/publish .

# Entry point
ENTRYPOINT ["dotnet", "BudgetApp.Web.dll"]
