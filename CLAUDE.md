# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

BudgetApp is a **projection-only** personal finance management application built with .NET 9 and Blazor Server. It calculates future balance projections from recurring items (Expenses, Incomes, Transfers, Loans) and syncs current balances from Plaid.

**Key Philosophy**: This app does NOT track individual transactions. It only projects future balances based on:
1. Current account balances (synced from Plaid)
2. Recurring financial items (expenses, income, transfers, loans)
3. On-demand calculations (nothing is pre-generated or cached)

## Architecture

The solution follows Clean Architecture with 4 projects:

- **BudgetApp.Core**: Domain entities and repository interfaces (no dependencies)
- **BudgetApp.Application**: Business logic services and service interfaces (depends on Core)
- **BudgetApp.Infrastructure**: EF Core implementation with PostgreSQL/SQLite support (depends on Core)
- **BudgetApp.Web**: Blazor Server UI (depends on all three)

### Deployment Options

**Local Development**: Uses SQLite for simplicity (single file database: `budget.db`)
**Docker Production**: Uses PostgreSQL in containers via `docker-compose.yml`
- App container (ASP.NET Core 9)
- PostgreSQL 14 Alpine container
- Persistent volume for database data
- Automatic health checks and restarts

### Dependency Flow
```
Core (entities, interfaces)
  ↑
  Infrastructure (EF Core, repos) + Application (services)
  ↑
  Web (Blazor UI)
```

### Key Patterns

**Repository Pattern**: All data access goes through repositories implementing `IRepository<T>` and specialized interfaces (`IAccountRepository`, `ICreditCardRepository`, etc.)

**Unit of Work**: `IUnitOfWork` coordinates repositories and provides transaction management. Access repositories via `UnitOfWork.Accounts`, `UnitOfWork.CreditCards`, etc.

**Service Layer**: Application services contain business logic and use repositories through the Unit of Work pattern:
- Core Services: `IAccountService`, `ICreditCardService`, `IExpenseService`, `IIncomeService`, `ITransferService`, `IProjectionService`
- Plan Services: `IBudgetPlanService`, `IBudgetAnalysisService`, `IPlanContextService`
- Data Services: `IImportExportService`
- Plaid Services: `IPlaidService`, `IBalanceSyncService`

**IMPORTANT**: There is NO TransactionService - this is a projection-only app that does not track individual transactions.

## Database

- **Providers**: PostgreSQL (production/Docker) or SQLite (local development) via Entity Framework Core 9
- **Auto-Detection**: Program.cs detects PostgreSQL connection strings (contains "Host=") and uses appropriate provider
- **Connection String**:
  - SQLite (local): "Data Source=budget.db"
  - PostgreSQL (Docker): "Host=postgres;Port=5432;Database=budgetapp;Username=budgetapp;Password=..."
- **Context**: `BudgetDbContext` in BudgetApp.Infrastructure/Data
- **Initialization**: Database auto-created on startup via `EnsureCreated()` in Program.cs

### Entity Relationships (TPT with SetNull)

All core relationships use `DeleteBehavior.SetNull` for referential integrity:
- Accounts (base) have many Transactions
- Expenses have one PaymentAccount (nullable FK to Account)
- Expenses have one Category (required FK)
- Expenses have many Transactions
- Incomes have one DepositAccount (nullable FK to Account)
- Incomes have one Category (required FK)
- Incomes have many Transactions
- Transfers have FromAccount and ToAccount (both nullable FKs to Account)
- Transfers have one Category (required FK)
- Transfers have many Transactions
- Transactions reference Account, Expense, Income, and Transfer (all nullable FKs)
- Transactions have TransferPairedId (reference only, NO navigation property, NO cascade delete)

Plaid integration relationships (separate from core data):
- PlaidItem has many PlaidAccounts (one-to-many)
- PlaidAccount belongs to one PlaidItem (many-to-one)
- PlaidAccount has many AccountPlaidMappings (one-to-many)
- AccountPlaidMapping links one Account to one PlaidAccount (many-to-one on both sides)
- Deleting a PlaidItem cascades to PlaidAccounts and AccountPlaidMappings
- Deleting an Account sets AccountPlaidMapping.AccountId to null (SetNull)

## Domain Entities (TPT Inheritance)

**Account** (abstract base class): Common properties for all account types
- Properties: Id, Name, Balance, Description, IsActive, CreatedDate, UpdatedDate, Transactions
- Type is determined by the concrete class, not a property

**CreditCardAccount : Account**: Credit cards with payment tracking
- Additional: CreditLimit, CurrentBalance, PaymentDate, StatementDay, AutoPay, FixedRemaining, FlexibleRemaining, PaymentsPending, ProjectedBalance
- Calculated properties: AvailableCredit, DaysUntilPayment, DaysUntilStatement

**CheckingAccount : Account**: Standard checking accounts (placeholder for future properties)

**SavingsAccount : Account**: Savings accounts (placeholder for future interest rate properties)

**LoanAccount : Account**: Loan accounts (placeholder for future loan/interest properties)

**Expense**: Recurring expenses with frequency and account linkage
- Linked to payment account via `PaymentAccountId` (nullable FK to Account)
- Frequency: Monthly/Weekly/Yearly/Quarterly/Biweekly
- Auto-calculated next due dates via `CalculateNextDueDate()`

**Income**: Recurring income sources with frequency and account linkage
- Linked to deposit account via `DepositAccountId` (nullable FK to Account)
- Frequency: Monthly/Weekly/Yearly/Quarterly/Biweekly
- Auto-calculated next due dates via `CalculateNextDueDate()`

**Transfer**: Recurring transfers between accounts
- Has `FromAccountId` and `ToAccountId` (both nullable FKs to Account)
- Used for credit card payments, savings transfers, etc.
- Frequency: Monthly/Weekly/Yearly/Quarterly/Biweekly
- Auto-calculated next due dates via `CalculateNextDueDate()`
- Generates TWO independent transactions (one debit, one credit) linked via `TransferPairedId`
- **Dynamic Amount Calculation**: Supports dynamic payment amounts via `UseDynamicAmount` flag
  - `DynamicAmountType`: "CurrentBalance" or "StatementBalance"
  - For credit cards: calculates payment based on projected balance at payment date
  - Uses timeline-based calculation to prevent exponential growth with multiple dynamic transfers
  - Calculation methodology (see **Dynamic Transfer Calculation Logic** below)

**Transaction**: Financial transactions linked to accounts and recurring items
- Single `AccountId` FK handles all account types (checking, savings, credit cards, loans)
- Links to one of: Expense, Income, or Transfer via nullable FKs (`ExpenseId`, `IncomeId`, `TransferId`)
- `TransferPairedId` links the two sides of a transfer transaction (reference only, no cascade delete)
- This allows independent deletion of each side of a transfer for handling pending transactions

**Category**: Categorizes expenses, incomes, and transfers
- Properties: Id, Name, Type (Expense/Income/Transfer/General), Description, Color, IsActive, CreatedDate, UpdatedDate
- Required FK on all recurring items (Expense, Income, Transfer)

## Plaid Integration Entities

**PlaidItem**: Represents a connection to a financial institution
- Properties: Id, ItemId (Plaid's ID), AccessToken, InstitutionId, InstitutionName, CreatedDate, LastSyncDate, SyncStatus, SyncErrorMessage, IsActive
- Has many PlaidAccounts
- Stores encrypted access token for API calls

**PlaidAccount**: Stores account information from Plaid
- Properties: Id, PlaidItemId (FK), PlaidAccountId (Plaid's account ID), Name, OfficialName, Type, Subtype, Mask (last 4 digits), CurrentBalance, AvailableBalance, CreditLimit, LastSyncDate, IsActive
- Belongs to one PlaidItem
- Has many AccountPlaidMappings

**AccountPlaidMapping**: Links BudgetApp accounts to Plaid accounts
- Properties: Id, AccountId (FK to Account), PlaidAccountId (FK to PlaidAccount), AutoSyncEnabled, CreatedDate, IsActive
- Many-to-one relationship to both Account and PlaidAccount
- Controls whether balance syncs automatically on page load

## Dynamic Transfer Calculation Logic

### Overview

Dynamic transfers calculate payment amounts based on projected account balances at the payment date, rather than using a fixed amount. This is commonly used for credit card payments where you want to pay either the current balance or statement balance.

### Problem Solved

**Dynamic Transfer Amount Calculation**: When multiple dynamic transfers target the same credit card (e.g., statement balance payment on 15th, current balance payment on 25th), the projection system uses a timeline-based approach to prevent exponential growth.

#### How Dynamic Amounts Work (`ProjectionService.cs`)

**`CalculateProjectedDebtAtDate()`** - Simple balance projection
- Starts with current `creditCard.CurrentBalance` from database
- Applies all prior in-memory projected transactions chronologically
- Returns projected debt at the target date
- File location: [ProjectionService.cs:456-472](BudgetApp.Application/Services/ProjectionService.cs:456-472)

**`CalculateProjectedStatementBalanceAtDate()`** - Timeline-based calculation
- Builds timeline of projected transactions + statement close events
- Processes timeline chronologically, updating running balances
- Handles statement closures (snapshot debt as new statement balance)
- Handles payments (reduce both debt and statement balance)
- Returns projected statement balance at the target date
- File location: [ProjectionService.cs:477-532](BudgetApp.Application/Services/ProjectionService.cs:477-532)

### Example Scenario

**Setup:**
- Credit card: CurrentBalance = $1000, StatementBalance = $1000, StatementDay = 1
- Transfer A: Pay "StatementBalance" on 15th of month (monthly)
- Transfer B: Pay "CurrentBalance" on 25th of month (monthly)

**Projection Timeline for Jan 25 (Transfer B) payment:**
1. Event: Jan 1 - Statement close (snapshot: StatementBalance = CurrentBalance)
2. Event: Jan 15 - Transfer A payment (+$1000)
   - Running debt: $1000 - $1000 = $0
   - Running statement balance: $1000 - $1000 = $0
3. Calculate Jan 25 payment: CurrentBalance = $0

**Result:** Transfer B correctly calculates $0 (card is paid off), not $1000+ (exponential growth)

### Critical Implementation Details

1. **In-memory only**: All projections calculated on-the-fly, nothing persisted
2. **Start from current balances**: Always begin with live balances from database (synced via Plaid)
3. **Process ALL prior events**: Include ALL projected transactions for the timeline
4. **Chronological processing**: Statement closes BEFORE transactions on the same day
5. **Multiple transfers**: Each transfer sees all prior transfers' payments in its calculation

## Common Development Commands

### Local Development (SQLite)
```bash
# Build
dotnet build BudgetApp.sln

# Run locally
dotnet run --project BudgetApp.Web

# Access at: http://localhost:5000
```

### Docker Development (PostgreSQL)
```bash
# Build and start containers (first time)
docker-compose up --build

# Start containers (subsequent runs)
docker-compose up

# Start in detached mode
docker-compose up -d

# Stop containers
docker-compose down

# Stop and remove volumes (DELETES DATABASE)
docker-compose down -v

# View logs
docker-compose logs -f app
docker-compose logs -f postgres

# Access at: http://localhost:5000
```

**IMPORTANT**: Any code changes (Blazor components, services, etc.) require a full Docker rebuild (`docker-compose up --build`) to take effect, since the app is compiled inside the container. Using `docker-compose up` alone will run the previously built image.

### Entity Framework Migrations
```bash
# Create migration
dotnet ef migrations add MigrationName --project BudgetApp.Infrastructure --startup-project BudgetApp.Web

# Update database
dotnet ef database update --project BudgetApp.Infrastructure --startup-project BudgetApp.Web

# Remove last migration
dotnet ef migrations remove --project BudgetApp.Infrastructure --startup-project BudgetApp.Web
```

### Testing

**IMPORTANT**: Run ALL tests after EVERY code change. Tests must pass before committing.

**Test Project**: `BudgetApp.Tests` uses xUnit, Moq, and EF Core InMemory provider for unit and integration testing.

**Testing Requirements**:
- **Code Coverage**: Minimum 99% code coverage required
- **Test Philosophy**: Tests should model real-world user behavior and follow actual user flows
- **Focus**: User experience - tests validate the application functions as users expect
- **Approach**: Input → Output → Path testing focusing on complete user scenarios

#### Running Tests

```bash
# Run all tests (REQUIRED after every change)
dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj

# Run tests with detailed output
dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj --verbosity normal

# Run specific test class
dotnet test --filter "FullyQualifiedName~ImportExportServiceTests"

# Run specific test method
dotnet test --filter "FullyQualifiedName~ImportExportServiceTests.RealExportFile_WithAllAccountTypes_ShouldImportSuccessfully"
```

#### Code Coverage

**CRITICAL**: Maintain >99% code coverage at all times.

```bash
# Install coverage tool (one time)
dotnet tool install --global dotnet-coverage

# Run tests with code coverage
dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj --collect:"XPlat Code Coverage"

# Generate coverage report (install reportgenerator first)
dotnet tool install --global dotnet-reportgenerator-globaltool

# After running tests with coverage, generate HTML report
reportgenerator -reports:"BudgetApp.Tests/TestResults/**/coverage.cobertura.xml" -targetdir:"coveragereport" -reporttypes:Html

# View coverage report (open in browser)
# Windows:
start coveragereport/index.html
# macOS:
open coveragereport/index.html
# Linux:
xdg-open coveragereport/index.html

# Generate coverage summary in terminal
dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj /p:CollectCoverage=true /p:CoverletOutputFormat=cobertura
```

**Coverage Metrics to Monitor**:
- Line Coverage: >99%
- Branch Coverage: >95%
- Method Coverage: 100%

#### Test Organization

**Unit Tests** (`BudgetApp.Tests/Unit/`): Test individual components in isolation
- Service layer tests (AccountService, TransactionService, etc.)
- Repository tests (mocked database)
- Business logic validation
- Edge case handling

**Integration Tests** (`BudgetApp.Tests/Integration/`): Test complete user flows
- `ImportExportIntegrationTests`: Full export→import→verify cycles
- `PostgreSQLCompatibilityTests`: Database-specific validation (DateTime UTC, FK constraints)
- End-to-end scenarios mimicking real user actions
- Multi-step operations with database interaction

#### Test Writing Guidelines

**User-Centric Testing**: All tests should model real user scenarios

```csharp
[Fact]
public async Task UserCreatesExpenseAndLinksToAccount_ShouldGenerateProjectedTransactions()
{
    // Arrange - User has an account and wants to add a recurring expense
    var account = await CreateCheckingAccount("Primary Checking", 1000m);
    var category = await CreateCategory("Housing");

    // Act - User creates monthly rent expense
    var expense = new Expense
    {
        Name = "Rent",
        Amount = 1500m,
        Frequency = "Monthly",
        PaymentAccountId = account.Id,
        CategoryId = category.Id,
        StartDate = new DateTime(2025, 1, 1)
    };
    await _expenseService.CreateExpenseAsync(expense);

    // User triggers transaction generation
    var transactionsCreated = await _transactionService.GenerateProjectedTransactionsAsync(90);

    // Assert - Verify user sees expected transactions for next 3 months
    Assert.True(transactionsCreated >= 3, "User should see at least 3 monthly rent transactions");

    var transactions = await _transactionService.GetTransactionsByExpenseIdAsync(expense.Id);
    Assert.All(transactions, t =>
    {
        Assert.Equal(-1500m, t.Amount); // Expense = negative
        Assert.Equal(account.Id, t.AccountId);
    });
}
```

**Key Testing Principles**:
1. **Arrange**: Set up user's initial state (accounts, categories, settings)
2. **Act**: Perform user action (create expense, import data, sync balance)
3. **Assert**: Verify application behaves as user expects

**Test Naming Convention**: `UserAction_Condition_ExpectedOutcome`
- `UserImportsData_WithMismatchedIds_ShouldRemapForeignKeys`
- `UserConnectsPlaidAccount_WithValidToken_ShouldLinkAndEnableAutoSync`
- `UserDeletesAccount_WithPendingTransactions_ShouldSetForeignKeysToNull`

**Real-World Scenarios to Test**:
- Complete user workflows (create account → add expense → view projection)
- Error handling (invalid input, network failures, database errors)
- Edge cases (null values, empty lists, concurrent operations)
- Data migrations (SQLite → PostgreSQL, import old export files)
- Multi-user scenarios (if applicable)
- Performance (large datasets, complex calculations)

**Current Test Coverage**:
- ✅ Import/Export: JSON serialization/deserialization with TPT inheritance
- ✅ Account polymorphism: All account types (Checking, Savings, CreditCard, Loan)
- ✅ Foreign key remapping: CategoryId and AccountId remapping during import
- ✅ PostgreSQL compatibility: DateTime UTC handling, FK constraints
- ✅ Round-trip testing: Export→Import preserves all data
- ✅ Budget Plans: Plan CRUD, data copying with FK remapping, apply/archive, RecurringItemException ItemId remapping
- ✅ Budget Analysis: Monthly normalization for all frequencies, category type grouping, allocation percentages
- ✅ Plan Context: State management, plan switching, event notifications
- ✅ Projection Service: Recurring item-based projections, skip/unskip, account projections, cash flow
- 🔄 **Need to add**: Plaid integration tests, balance sync workflows, UI component tests

#### Before Committing

**MANDATORY CHECKLIST**:
1. ✅ Run all tests: `dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj`
2. ✅ All tests pass (0 failed)
3. ✅ Generate coverage report: Verify >99% coverage
4. ✅ Review coverage gaps: Add tests for any uncovered code
5. ✅ Test realistic user scenarios: Ensure new code has integration tests
6. ✅ Update CLAUDE.md: Document any new testing patterns or requirements

**If Tests Fail**:
- DO NOT commit
- Fix the failing tests or the code causing failures
- Re-run tests until all pass
- Verify coverage hasn't decreased

### Migrating Between SQLite and PostgreSQL

**Important**: Use the built-in Import/Export feature to migrate data between databases.

#### Migrating from SQLite to PostgreSQL (Docker)
1. **Export data from SQLite**:
   - Run app locally: `dotnet run --project BudgetApp.Web`
   - Navigate to Dashboard (http://localhost:5000)
   - Click "Export Data" button
   - Save the JSON file (e.g., `budget-backup-2025-11-13-230000.json`)

2. **Start Docker with PostgreSQL**:
   ```bash
   docker-compose up --build
   ```
   - Database will be created fresh (empty)

3. **Import data to PostgreSQL**:
   - Navigate to Dashboard (http://localhost:5000)
   - Click "Import Data" button
   - Upload the JSON file from step 1
   - Review the preview and confirm import
   - All data will be imported to PostgreSQL

#### Migrating from PostgreSQL to SQLite (Local)
1. **Export from Docker**: Follow export steps above while Docker is running
2. **Stop Docker**: `docker-compose down`
3. **Run locally**: `dotnet run --project BudgetApp.Web`
4. **Import**: Upload the JSON file

**Note**: The export/import feature is database-agnostic and handles all entity types including the Plaid integration data.

### Watch Mode (Development)
```bash
dotnet watch --project BudgetApp.Web
```

### Git Version Control
```bash
# Check status
git status

# Stage changes
git add .

# Commit with message
git commit -m "Description of changes"

# View history
git log --oneline
```

## Development Workflow

**IMPORTANT**: When implementing changes to this codebase, follow this workflow:

1. **Implement Feature**: Write the code for the new feature or bug fix

2. **Write Tests**: Create comprehensive tests that:
   - Model real user behavior and workflows
   - Cover all code paths (>99% coverage required)
   - Test edge cases and error scenarios
   - Follow naming convention: `UserAction_Condition_ExpectedOutcome`

3. **Run Tests**: Execute all tests and verify:
   ```bash
   dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj
   ```
   - All tests must pass (0 failed)
   - Coverage must be >99%

4. **Update CLAUDE.md**: After implementing and testing, update this file with:
   - New entities or services in the appropriate sections
   - New UI pages/routes in the UI Pages and Routes section
   - New patterns or important implementation details
   - Any breaking changes or migration notes
   - New testing patterns or test coverage areas

5. **Commit Changes**: After implementation, testing, AND updating CLAUDE.md:
   - Stage changes: `git add .`
   - Create descriptive commit following guidelines below
   - Commit message must mention testing if tests were added

## Version Control Workflow

**IMPORTANT**: This project uses git for version control. After completing any significant change or feature, you MUST:

1. **Stage your changes**: `git add .` (or specific files)
2. **Create a descriptive commit**: Use clear commit messages that explain what changed and why
3. **Commit format**: All commits should end with:
   ```
   🤖 Generated with [Claude Code](https://claude.com/claude-code)

   Co-Authored-By: Claude <noreply@anthropic.com>
   ```

### When to Commit

**CRITICAL**: ALWAYS run all tests before committing. All tests must pass and coverage must be >99%.

Commit after:
- Adding a new feature or component (with tests)
- Fixing a bug (with regression test)
- Refactoring code (tests still pass)
- Adding or modifying entities (with integration tests)
- Creating or updating migrations (with migration tests)
- Making significant configuration changes (with configuration tests)
- Updating documentation (including this CLAUDE.md file)

**Pre-Commit Checklist**:
1. ✅ All tests pass: `dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj`
2. ✅ Code coverage >99%
3. ✅ New code has corresponding tests
4. ✅ Tests follow user-centric patterns
5. ✅ CLAUDE.md updated with changes

### Commit Message Guidelines

- Use present tense: "Add feature" not "Added feature"
- Be descriptive: "Add CreditCard payment tracking" not "Update files"
- Include context: List key changes in bullet points for larger commits
- Reference what changed: "Update TransactionService to handle transfers"

### Example Commit
```bash
git add .
git commit -m "$(cat <<'EOF'
Add balance projection feature to Accounts page

- Implement ProjectionService.GetAccountProjectionAsync()
- Add 30-day balance projection display
- Include overdraft warnings for negative balances
- Update CLAUDE.md with projection documentation

🤖 Generated with [Claude Code](https://claude.com/claude-code)

Co-Authored-By: Claude <noreply@anthropic.com>
EOF
)"
```

## Adding New Features

### Adding a New Entity

1. Create entity class in `BudgetApp.Core/Entities`
2. Add DbSet to `BudgetDbContext`
3. Configure entity in `BudgetDbContext.OnModelCreating`
4. Create repository interface in `BudgetApp.Core/Interfaces`
5. Implement repository in `BudgetApp.Infrastructure/Repositories`
6. Add repository property to `IUnitOfWork` and `UnitOfWork`
7. Create service interface in `BudgetApp.Application/Interfaces`
8. Implement service in `BudgetApp.Application/Services`
9. Register both in `Program.cs` dependency injection
10. Create migration and update database

### Adding a New Service Method

1. Add method signature to service interface in `BudgetApp.Application/Interfaces`
2. Implement in corresponding service class using Unit of Work pattern
3. Use `await _unitOfWork.SaveChangesAsync()` for persistence
4. Wrap multi-step operations in `BeginTransactionAsync()`/`CommitTransactionAsync()` blocks

## Important Notes

### TPT (Table Per Type) Inheritance
- Account is abstract - never instantiate directly
- Use `OfType<T>()` to filter by account type: `context.Accounts.OfType<CreditCardAccount>()`
- Type is implicit in the class - no AccountType enum property
- UI uses a local enum for selecting which concrete type to create
- Pattern matching to determine type: `account is CreditCardAccount`
- To add new account types: create new class inheriting Account, add DbSet to context, create migration

### Balance Projections (On-Demand Calculation)

**IMPORTANT**: Projections are calculated **on-the-fly** from recurring items. NO projected transactions are written to the database.

**How It Works**:
1. **ProjectionService** calculates all projections in-memory by reading recurring items (Expenses, Incomes, Transfers, Loans)
2. **No Database Writes**: Projections are purely calculations - nothing is persisted
3. **Always Current**: Changing a recurring item immediately affects future projections (no stale data)
4. **Performance**: Calculations are fast enough to run on-demand for typical date ranges (30/90/365 days)

**Key Methods**:
- **ProjectionService.GetCashFlowProjectionAsync()**: Calculates overall cash flow across all accounts
- **ProjectionService.GetAccountProjectionAsync()**: Calculates future balance projection for a specific account
- **ProjectionService.GetProjectedBalanceAsync()**: Returns projected balance at a specific future date
- **ProjectionService.GetUpcomingBillsAsync()**: Lists upcoming expenses within a timeframe
- **ProjectionService.WillAccountOverdraftAsync()**: Checks if an account will go negative
- **ProjectionService.GetNextOverdraftDateAsync()**: Finds the first date an account will overdraft

**Projection Generation Logic** (in `GenerateProjectedTransactionsInMemory()`):
1. Load all active recurring items (Expenses, Incomes, Transfers, Loans, Credit Cards)
2. For each recurring item, calculate occurrence dates based on frequency (Daily, Weekly, Monthly, etc.)
3. Generate in-memory Transaction objects for each occurrence
4. For Transfers with dynamic amounts, calculate the amount based on projected credit card balances
5. For Loans, generate amortization schedule with principal/interest breakdown
6. Sort all transactions chronologically
7. Calculate running balances by applying transactions in order

**Dynamic Transfer Amounts**:
- Transfers can have dynamic amounts based on credit card balances (e.g., pay full statement balance)
- Dynamic amounts are calculated using **projected** balances, not database balances
- This prevents exponential growth when multiple dynamic transfers target the same card
- Example: Two transfers both pay "statement balance" - second transfer sees first transfer's payment in its calculation

**UI Integration**:
- Accounts page shows balance projections (30/90/365 day timeframes) with overdraft warnings
- Projection timeframe selector updates all account projections dynamically
- AccountDetail page shows projected balances but only displays actual (completed) transactions
- No "Refresh Projections" button needed - projections are always current

**What Changed** (Architectural Refactors):

**First Refactor** (Projection Generation → On-Demand Calculation):
- **Removed**: `GenerateProjectedTransactionsAsync()` and all projection-generation code from TransactionService
- **Removed**: `ClearProjectedTransactionsAsync()` - no longer needed since nothing is persisted
- **Removed**: `GetProjectedTransactionsForAccountAsync()` - use ProjectionService instead
- **Removed**: "Refresh Projections" button from Accounts page UI
- **Improved**: Projections are always accurate and never become stale
- **Improved**: No database pollution with fake future transactions
- **Improved**: Changing recurring items instantly affects projections

**Second Refactor** (Transaction-Free Architecture):
- **Removed**: Entire TransactionService and ITransactionService
- **Removed**: Transaction creation from CreditCardService.MakePaymentAsync()
- **Removed**: Transaction creation from ExpenseService.PayExpenseAsync()
- **Removed**: Transaction deletion UI from AccountDetail page
- **Result**: Pure projection-only app - balances updated directly, no transaction tracking
- **Philosophy**: Use Monarch for spending tracking, use BudgetApp for projection planning

### UI Pages and Routes
- **/** - Dashboard page with summary statistics, Import/Export functionality
- **/accounts** - Accounts page with:
  - Grouping by type (Checking, Savings, Credit Cards, Loans)
  - Balance projections (30/90/365 day timeframes)
  - Quick edit balance
  - **Plaid Connection UI**: Connect accounts to Plaid for automatic balance syncing
    - "Connect to Plaid" button for each account
    - Connection status badge, last sync time display
    - Manual "Sync Now" button for on-demand balance updates
    - Auto-sync toggle (enabled by default when linking)
    - Plaid Link modal for bank connection flow
- **/expenses** - Expenses page with sorting, grouping, bulk import, payment account assignment
- **/incomes** - Income page with sorting, grouping, deposit account assignment
- **/transfers** - Transfers page with sorting, grouping, from/to account assignment
- **/creditcards** - Credit cards page with payment tracking and projections
- **/projection** - Cash flow projection page
- **/plans** - Budget Plans page for what-if scenario planning (create, rename, apply, delete plans)
- **/analysis** - Budget Analysis page showing monthly breakdown by category type
- **Note**: Income page uses route `/incomes` (plural) to avoid naming conflict with Income entity class

### Import/Export Feature
- **Export**: Exports all core data (Categories, Accounts, Expenses, Incomes, Transfers, PlaidItems, PlaidAccounts, AccountPlaidMappings) to JSON file
  - Transactions are NOT exported (they're generated from recurring items)
  - Uses polymorphic JSON serialization for Account TPT inheritance
  - Filename format: `budget-backup-{date}-{time}.json`
  - Triggered from "Export Data" button on Dashboard
- **Import**: Replaces all existing data with imported JSON
  - Shows preview of data to be imported (entity counts)
  - Requires confirmation checkbox before import
  - Clears all existing data first (destructive operation)
  - **Foreign Key Remapping**: Database assigns new IDs during import, so all foreign keys are remapped:
    - Categories imported first, old→new ID mapping created
    - Accounts imported second, old→new ID mapping created
    - Expenses, Incomes, Transfers: `CategoryId` remapped to new category IDs
    - Expenses: `PaymentAccountId` remapped to new account IDs (if exists)
    - Incomes: `DepositAccountId` remapped to new account IDs (if exists)
    - Transfers: `FromAccountId` and `ToAccountId` remapped to new account IDs (if exist)
  - **DateTime Handling**: All DateTime fields converted to UTC for PostgreSQL compatibility
  - Automatically regenerates projected transactions after import
  - Supports drag-and-drop and file upload
  - Located in modal on Dashboard page
- **Service**: `ImportExportService` (BudgetApp.Application/Services/ImportExportService.cs)
  - Handles JSON serialization/deserialization and data management
  - Uses transaction for atomic import (all-or-nothing)
  - `AccountPolymorphicConverter` custom JSON converter for TPT inheritance
- **DTO**: `BudgetDataExport` contains all exportable entities plus metadata (export date, version, summary counts)
- **JavaScript**: `downloadFile()` function in `wwwroot/app.js` triggers browser download
- **Testing**: See `ImportExportIntegrationTests.cs` and `PostgreSQLCompatibilityTests.cs` for test coverage

### DataTable State Persistence
- **Purpose**: Maintains filter, sort, and grouping state when navigating between pages
- **Persistence**: Uses browser SessionStorage (persists during current session only, not across browser restarts)
- **Applied to**: Expenses page, Incomes page, Transfers page
- **Implementation Pattern**:
  - `TableState` model classes in `BudgetApp.Web/Models/TableState.cs`:
    - `TableState`: Contains Filters, Sort, and GroupByColumnName
    - `ColumnFilterState`: Serializable representation of ColumnFilter with conversion methods
    - `ColumnSortState`: Serializable representation of ColumnSort with conversion methods
  - JavaScript Interop functions in `wwwroot/app.js`:
    - `saveTableState(key, stateJson)`: Saves state to SessionStorage
    - `loadTableState(key)`: Loads state from SessionStorage
    - `clearTableState(key)`: Removes state from SessionStorage
  - DataTable component (`DataTable.razor` / `DataTable.razor.cs`):
    - Has `GroupByColumnName` parameter for parent pages to control grouping
    - `ApplyGrouping()` and `ClearGrouping()` fire Group events to parent page
    - `OnParametersSet()` applies grouping when GroupByColumnName parameter is set
  - Each page has unique StateKey (e.g., `tableState_expenses`, `tableState_incomes`, `tableState_transfers`)
  - State is loaded in `OnAfterRenderAsync` on first render only (using `isFirstRender` flag)
  - State is saved in `HandleTableAction` after any filter/sort/group change
  - Loaded state is applied by:
    - Calling `ApplyFiltersAndSort()` for filters and sorting
    - Setting `currentGroupByColumn` which is passed to DataTable's `GroupByColumnName` parameter
- **Benefits**: User can navigate away from a page and return to see the same filtered/sorted/grouped view

### Budget Plans (What-If Scenarios)

Budget Plans allow users to create independent copies of their entire budget for scenario planning without affecting the real budget.

**Entity**: `BudgetPlan` - Id, Name, Description, IsActive, CreatedDate, UpdatedDate, navigation properties to all core entities

**Plan Isolation**: All core entities (Account, Expense, Income, Transfer, Category, RecurringItemException) have a nullable `BudgetPlanId` FK:
- `BudgetPlanId == null` → real budget data
- `BudgetPlanId == planId` → plan-specific data
- **Global Query Filters** on `BudgetDbContext` automatically scope all queries to the active plan context (`e.BudgetPlanId == CurrentPlanId`)
- Use `FindUnfilteredAsync()` to bypass query filters when querying across plan boundaries

**Services**:
- **PlanContextService** (`IPlanContextService`): Scoped service tracking which plan is active. `SetActivePlan(id, name)` switches context. Fires `OnPlanChanged` event for UI updates.
- **BudgetPlanService** (`IBudgetPlanService`): CRUD for plans plus data copying and applying
  - `CreatePlanAsync()`: Creates plan and deep-copies all real budget data with FK remapping (categories, accounts with TPT inheritance, expenses, incomes, transfers, recurring item exceptions)
  - `ApplyPlanAsync()`: Archives real budget as new plan, moves plan data to real budget, deletes applied plan
  - `DeletePlanAsync()`: Cascade deletes plan and all associated data
  - `RenamePlanAsync()`: Validates name uniqueness
- **BudgetAnalysisService** (`IBudgetAnalysisService`): Analyzes budget by normalizing all recurring items to monthly amounts and grouping by `CategoryType` (Income, Fixed, Flexible, Savings, Investing, Exempt). Calculates allocation percentages excluding exempt items.

**Data Copying Details** (in `CopyRealBudgetToPlanAsync`):
- Categories and Accounts are copied first (with `SaveChangesAsync` after each to get new IDs)
- ID maps track old→new IDs for FK remapping
- Expenses, Incomes, Transfers are copied with remapped CategoryId and AccountId FKs
- RecurringItemExceptions are copied with remapped `ItemId` based on `ItemType` ("Expense"→expenseIdMap, "Income"→incomeIdMap, "Transfer"→transferIdMap)
- Account TPT inheritance is preserved (CreditCardAccount, LoanAccount, SavingsAccount, CheckingAccount)

**DbContext Factory Pattern**: `Program.cs` uses `AddDbContextFactory<BudgetDbContext>` instead of `AddDbContext` to prevent concurrent operation errors in Blazor Server. Each `UnitOfWork` creates its own DbContext from the factory.

### Plaid Integration for Balance Syncing
- **Architecture**: Plaid data is kept separate from core BudgetApp data using isolated tables
- **Plaid Entities** (in `BudgetApp.Core/Entities/Plaid/`):
  - **PlaidItem**: Represents a connection to a financial institution (bank, credit union, etc.)
    - Stores access token, institution ID/name, sync status
    - One PlaidItem can have multiple PlaidAccounts
  - **PlaidAccount**: Stores account data from Plaid (balances, account details)
    - Linked to PlaidItem via `PlaidItemId`
    - Contains Plaid's account ID, name, type, balances, last sync date, etc.
  - **AccountPlaidMapping**: Links BudgetApp accounts to Plaid accounts
    - One-to-one mapping between Account and PlaidAccount
    - Controls auto-sync settings per account (`AutoSyncEnabled` flag)
- **Services**:
  - **PlaidService** (`IPlaidService` / `PlaidService.cs`): Handles Plaid API communication
    - `GetLinkTokenAsync()`: Creates Plaid Link token for UI
    - `ExchangePublicTokenAsync()`: Exchanges public token for access token and creates PlaidItem
    - `SyncPlaidAccountsAsync()`: Fetches and stores all accounts from a PlaidItem
    - `UpdateBalancesAsync()`: Updates balances for all accounts in a PlaidItem
    - `RemovePlaidItemAsync()`: Removes a PlaidItem and associated data
  - **BalanceSyncService** (`IBalanceSyncService` / `BalanceSyncService.cs`): Orchestrates balance syncing between Plaid and BudgetApp
    - `SyncAccountBalanceAsync()`: Syncs a single BudgetApp account from its linked Plaid account
    - `SyncAllAccountsAsync()`: Syncs all accounts with auto-sync enabled
    - `LinkAccountToPlaidAsync()`: Creates mapping between BudgetApp account and Plaid account
    - `UnlinkAccountFromPlaidAsync()`: Removes Plaid linking
    - `GetSyncStatusAsync()`: Gets sync status for an account
- **UI Implementation** (on `/accounts` page - `Accounts.razor`):
  - **Connection Flow**:
    1. User clicks "Connect to Plaid" button next to an account
    2. `ConnectAccountToPlaid()` method called → gets link token from backend
    3. JavaScript `initPlaidLink()` opens Plaid Link modal (hosted by Plaid)
    4. User selects bank and authenticates with credentials
    5. `OnPlaidSuccess()` callback receives public token → exchanges for access token
    6. Backend syncs all accounts from that bank → shows selection list in modal
    7. User selects which Plaid account to link to the BudgetApp account
    8. `SelectPlaidAccount()` creates AccountPlaidMapping with auto-sync enabled by default
  - **Connected Account Display** (shows for linked accounts):
    - Green "Connected" badge with checkmark icon
    - Last sync time in relative format ("Just now", "5m ago", "2d ago", "Nov 13")
    - "Sync Now" button (refresh icon) → calls `SyncAccountBalance()`
    - Auto-sync toggle button (lightning bolt icon) → green when enabled, calls `ToggleAutoSync()`
  - **JavaScript Interop**: Uses `DotNetObjectReference` and `[JSInvokable]` methods for Plaid Link callbacks
  - **Error Handling**: Modal shows errors with retry button
- **Repositories** (accessed via `IUnitOfWork`):
  - `IPlaidItemRepository` / `PlaidItemRepository`
  - `IPlaidAccountRepository` / `PlaidAccountRepository`
  - `IAccountPlaidMappingRepository` / `AccountPlaidMappingRepository`
- **Configuration**: Plaid settings in `appsettings.json` under "Plaid" section:
  - `ClientId`: Plaid client ID
  - `Secret`: Plaid secret key
  - `Environment`: "sandbox", "development", or "production"
  - `RedirectUri`: OAuth redirect URI (optional)
- **JavaScript**: `wwwroot/app.js` contains `initPlaidLink()` function that loads Plaid Link SDK and handles callbacks
- **Data Isolation**: Plaid data is stored separately and linked via IDs - makes it easy to swap providers or disconnect

### General
- All entities have `IsActive` flag for soft deletes
- Use nullable foreign keys and `SetNull` on delete to maintain referential integrity
- Decimal properties use `decimal(18,2)` column type
- Date/time uses UTC (`DateTime.UtcNow`)
- CreditCardAccount has calculated properties (AvailableCredit, DaysUntilPayment, DaysUntilStatement) that are not persisted
- Expenses link to payment account via `PaymentAccountId` (not string-based PaymentMethod)
- Incomes link to deposit account via `DepositAccountId`
- Transfers link to both FromAccount and ToAccount
- Transfer transactions are created in pairs but can be deleted independently (important for handling pending credit card transactions)
- Always update this CLAUDE.md file with new information after implementing changes 