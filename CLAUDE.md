# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

BudgetApp is a personal finance management application built with .NET 9 and Blazor Server. It tracks accounts, credit cards, expenses, income, transfers, and transactions with support for balance projections and automated transaction generation from recurring items.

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

**Service Layer**: Application services (`IAccountService`, `ICreditCardService`, `IExpenseService`, `IIncomeService`, `ITransferService`, `ITransactionService`, `IProjectionService`, `IImportExportService`) contain business logic and use repositories through the Unit of Work pattern.

## Database

- **Providers**: PostgreSQL (production/Docker) or SQLite (local development) via Entity Framework Core 9
- **Auto-Detection**: Program.cs detects PostgreSQL connection strings (contains "Host=") and uses appropriate provider
- **Connection String**:
  - SQLite (local): "Data Source=budget.db"
  - PostgreSQL (Docker): "Host=postgres;Port=5432;Database=budgetapp;Username=budgetapp;Password=..."
- **Context**: `BudgetDbContext` in BudgetApp.Infrastructure/Data
- **Initialization**: Database auto-created on startup via `EnsureCreated()` in Program.cs

### Entity Relationships (TPT with SetNull)

All relationships use `DeleteBehavior.SetNull` for referential integrity:
- Accounts (base) have many Transactions
- Expenses have one PaymentAccount (nullable FK to Account)
- Expenses have many Transactions
- Incomes have one DepositAccount (nullable FK to Account)
- Incomes have many Transactions
- Transfers have FromAccount and ToAccount (both nullable FKs to Account)
- Transfers have many Transactions
- Transactions reference Account, Expense, Income, and Transfer (all nullable FKs)
- Transactions have TransferPairedId (reference only, NO navigation property, NO cascade delete)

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

**Transaction**: Financial transactions linked to accounts and recurring items
- Single `AccountId` FK handles all account types (checking, savings, credit cards, loans)
- Links to one of: Expense, Income, or Transfer via nullable FKs (`ExpenseId`, `IncomeId`, `TransferId`)
- `TransferPairedId` links the two sides of a transfer transaction (reference only, no cascade delete)
- This allows independent deletion of each side of a transfer for handling pending transactions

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
```bash
# Run all tests
dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj

# Run tests with detailed output
dotnet test BudgetApp.Tests/BudgetApp.Tests.csproj --verbosity normal

# Run specific test
dotnet test --filter "FullyQualifiedName~ImportExportServiceTests"
```

**Test Project**: BudgetApp.Tests uses xUnit, Moq, and EF Core InMemory provider for unit testing.

**Key Test Coverage**:
- Import/Export Service: Tests JSON serialization/deserialization with TPT inheritance
- Account polymorphism: Tests all account types (Checking, Savings, CreditCard, Loan)
- Foreign key remapping: Tests that IDs are correctly remapped during import
- Round-trip testing: Export→Import preserves all data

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

**IMPORTANT**: When implementing changes to this codebase:

1. **Update CLAUDE.md**: After implementing any new feature, pattern, or significant change, you MUST update this CLAUDE.md file with:
   - New entities or services in the appropriate sections
   - New UI pages/routes in the UI Pages and Routes section
   - New patterns or important implementation details
   - Any breaking changes or migration notes

2. **Commit Changes**: After completing the implementation AND updating CLAUDE.md, create a git commit following the guidelines below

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

Commit after:
- Adding a new feature or component
- Fixing a bug
- Refactoring code
- Adding or modifying entities
- Creating or updating migrations
- Making significant configuration changes
- Updating documentation (including this CLAUDE.md file)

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

### Projected Transactions and Balance Projections
- **TransactionService.GenerateProjectedTransactionsAsync()** creates future transactions from three sources:
  - Expenses (negative amounts to payment accounts)
  - Incomes (positive amounts to deposit accounts)
  - Transfers (creates TWO transactions - one negative from FromAccount, one positive to ToAccount)
- Projected transactions are checked for duplicates before creation (by date and source ID)
- Transfer transactions are linked via `TransferPairedId` but can be deleted independently
- **ProjectionService.GetAccountProjectionAsync()** calculates future account balances based on projected transactions
- The Accounts page shows 30-day balance projections with overdraft warnings
- The AccountDetail page allows bulk deletion of completed transactions

### UI Pages and Routes
- **/** - Dashboard page with summary statistics, Import/Export functionality
- **/accounts** - Accounts page with grouping by type, balance projections, quick edit balance
- **/expenses** - Expenses page with sorting, grouping, bulk import, payment account assignment
- **/incomes** - Income page with sorting, grouping, deposit account assignment
- **/transfers** - Transfers page with sorting, grouping, from/to account assignment
- **/creditcards** - Credit cards page with payment tracking and projections
- **/projection** - Cash flow projection page
- **Note**: Income page uses route `/incomes` (plural) to avoid naming conflict with Income entity class

### Import/Export Feature
- **Export**: Exports all core data (Accounts, Expenses, Incomes, Transfers) to JSON file
  - Transactions are NOT exported (they're generated from recurring items)
  - Uses polymorphic JSON serialization for Account TPT inheritance
  - Filename format: `budget-backup-{date}-{time}.json`
  - Triggered from "Export Data" button on Dashboard
- **Import**: Replaces all existing data with imported JSON
  - Shows preview of data to be imported (entity counts)
  - Requires confirmation checkbox before import
  - Clears all existing data first (destructive operation)
  - Automatically regenerates projected transactions after import
  - Supports drag-and-drop and file upload
  - Located in modal on Dashboard page
- **Service**: `ImportExportService` handles serialization/deserialization and data management
- **DTO**: `BudgetDataExport` contains all exportable entities plus metadata (export date, version, summary counts)
- **JavaScript**: `downloadFile()` function in `wwwroot/app.js` triggers browser download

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

### Plaid Integration for Balance Syncing
- **Architecture**: Plaid data is kept separate from core BudgetApp data using isolated tables
- **Plaid Entities** (in `BudgetApp.Core/Entities/Plaid/`):
  - **PlaidItem**: Represents a connection to a financial institution (bank, credit union, etc.)
    - Stores access token, institution ID/name, sync status
    - One PlaidItem can have multiple PlaidAccounts
  - **PlaidAccount**: Stores account data from Plaid (balances, account details)
    - Linked to PlaidItem via `PlaidItemId`
    - Contains Plaid's account ID, name, type, balances, etc.
  - **AccountPlaidMapping**: Links BudgetApp accounts to Plaid accounts
    - One-to-one mapping between Account and PlaidAccount
    - Controls auto-sync settings per account
- **Services**:
  - **PlaidService**: Handles Plaid API communication
    - `GetLinkTokenAsync()`: Creates Plaid Link token for UI
    - `ExchangePublicTokenAsync()`: Exchanges public token for access token and creates PlaidItem
    - `SyncPlaidAccountsAsync()`: Fetches and stores all accounts from a PlaidItem
    - `UpdateBalancesAsync()`: Updates balances for all accounts in a PlaidItem
  - **BalanceSyncService**: Orchestrates balance syncing between Plaid and BudgetApp
    - `SyncAccountBalanceAsync()`: Syncs a single BudgetApp account from its linked Plaid account
    - `SyncAllAccountsAsync()`: Syncs all accounts with auto-sync enabled
    - `LinkAccountToPlaidAsync()`: Creates mapping between BudgetApp account and Plaid account
    - `UnlinkAccountFromPlaidAsync()`: Removes Plaid linking
- **Configuration**: Plaid settings in `appsettings.json` under "Plaid" section (ClientId, Secret, Environment)
- **JavaScript Integration**: `wwwroot/app.js` contains `initPlaidLink()` function for Plaid Link UI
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