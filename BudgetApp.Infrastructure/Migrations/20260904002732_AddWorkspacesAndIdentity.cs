using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace BudgetApp.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddWorkspacesAndIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "Transfers",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "TransferOverrides",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "Transactions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "RecurringItemExceptions",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "Recipes",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "RecipeIngredients",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "PlaidItems",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "PlaidAccounts",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "PantryItems",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "Incomes",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "IncomeOverrides",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "HouseholdMembers",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "Expenses",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "ExpenseOverrides",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "Categories",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "BudgetPlans",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "Accounts",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "AccountPlaidMappings",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "AccountOverrides",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "AspNetRoles",
                columns: table => new
                {
                    Id = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    NormalizedName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    ConcurrencyStamp = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetRoles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Workspaces",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    OwnerUserId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: true),
                    CreatedDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Workspaces", x => x.Id);
                });

            // Existing rows got WorkspaceId = 0 from AddColumn default. Point them at a
            // seeded workspace so the FKs below succeed. Empty databases just get the row.
            migrationBuilder.Sql("""
                INSERT INTO "Workspaces" ("Name", "CreatedDate") VALUES ('Personal', NOW());
                UPDATE "Accounts" SET "WorkspaceId" = (SELECT MIN("Id") FROM "Workspaces") WHERE "WorkspaceId" = 0;
                UPDATE "AccountOverrides" SET "WorkspaceId" = (SELECT MIN("Id") FROM "Workspaces") WHERE "WorkspaceId" = 0;
                UPDATE "AccountPlaidMappings" SET "WorkspaceId" = (SELECT MIN("Id") FROM "Workspaces") WHERE "WorkspaceId" = 0;
                UPDATE "BudgetPlans" SET "WorkspaceId" = (SELECT MIN("Id") FROM "Workspaces") WHERE "WorkspaceId" = 0;
                UPDATE "Categories" SET "WorkspaceId" = (SELECT MIN("Id") FROM "Workspaces") WHERE "WorkspaceId" = 0;
                UPDATE "Expenses" SET "WorkspaceId" = (SELECT MIN("Id") FROM "Workspaces") WHERE "WorkspaceId" = 0;
                UPDATE "ExpenseOverrides" SET "WorkspaceId" = (SELECT MIN("Id") FROM "Workspaces") WHERE "WorkspaceId" = 0;
                UPDATE "HouseholdMembers" SET "WorkspaceId" = (SELECT MIN("Id") FROM "Workspaces") WHERE "WorkspaceId" = 0;
                UPDATE "Incomes" SET "WorkspaceId" = (SELECT MIN("Id") FROM "Workspaces") WHERE "WorkspaceId" = 0;
                UPDATE "IncomeOverrides" SET "WorkspaceId" = (SELECT MIN("Id") FROM "Workspaces") WHERE "WorkspaceId" = 0;
                UPDATE "PantryItems" SET "WorkspaceId" = (SELECT MIN("Id") FROM "Workspaces") WHERE "WorkspaceId" = 0;
                UPDATE "PlaidAccounts" SET "WorkspaceId" = (SELECT MIN("Id") FROM "Workspaces") WHERE "WorkspaceId" = 0;
                UPDATE "PlaidItems" SET "WorkspaceId" = (SELECT MIN("Id") FROM "Workspaces") WHERE "WorkspaceId" = 0;
                UPDATE "RecipeIngredients" SET "WorkspaceId" = (SELECT MIN("Id") FROM "Workspaces") WHERE "WorkspaceId" = 0;
                UPDATE "Recipes" SET "WorkspaceId" = (SELECT MIN("Id") FROM "Workspaces") WHERE "WorkspaceId" = 0;
                UPDATE "RecurringItemExceptions" SET "WorkspaceId" = (SELECT MIN("Id") FROM "Workspaces") WHERE "WorkspaceId" = 0;
                UPDATE "Transactions" SET "WorkspaceId" = (SELECT MIN("Id") FROM "Workspaces") WHERE "WorkspaceId" = 0;
                UPDATE "TransferOverrides" SET "WorkspaceId" = (SELECT MIN("Id") FROM "Workspaces") WHERE "WorkspaceId" = 0;
                UPDATE "Transfers" SET "WorkspaceId" = (SELECT MIN("Id") FROM "Workspaces") WHERE "WorkspaceId" = 0;
                """);

            migrationBuilder.CreateTable(
                name: "AspNetRoleClaims",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    RoleId = table.Column<string>(type: "text", nullable: false),
                    ClaimType = table.Column<string>(type: "text", nullable: true),
                    ClaimValue = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetRoleClaims", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AspNetRoleClaims_AspNetRoles_RoleId",
                        column: x => x.RoleId,
                        principalTable: "AspNetRoles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUsers",
                columns: table => new
                {
                    Id = table.Column<string>(type: "text", nullable: false),
                    WorkspaceId = table.Column<int>(type: "integer", nullable: false),
                    IsSystemAdmin = table.Column<bool>(type: "boolean", nullable: false),
                    UserName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    NormalizedUserName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    Email = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    NormalizedEmail = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    EmailConfirmed = table.Column<bool>(type: "boolean", nullable: false),
                    PasswordHash = table.Column<string>(type: "text", nullable: true),
                    SecurityStamp = table.Column<string>(type: "text", nullable: true),
                    ConcurrencyStamp = table.Column<string>(type: "text", nullable: true),
                    PhoneNumber = table.Column<string>(type: "text", nullable: true),
                    PhoneNumberConfirmed = table.Column<bool>(type: "boolean", nullable: false),
                    TwoFactorEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    LockoutEnd = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LockoutEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    AccessFailedCount = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUsers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AspNetUsers_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUserClaims",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<string>(type: "text", nullable: false),
                    ClaimType = table.Column<string>(type: "text", nullable: true),
                    ClaimValue = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUserClaims", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AspNetUserClaims_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUserLogins",
                columns: table => new
                {
                    LoginProvider = table.Column<string>(type: "text", nullable: false),
                    ProviderKey = table.Column<string>(type: "text", nullable: false),
                    ProviderDisplayName = table.Column<string>(type: "text", nullable: true),
                    UserId = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUserLogins", x => new { x.LoginProvider, x.ProviderKey });
                    table.ForeignKey(
                        name: "FK_AspNetUserLogins_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUserRoles",
                columns: table => new
                {
                    UserId = table.Column<string>(type: "text", nullable: false),
                    RoleId = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUserRoles", x => new { x.UserId, x.RoleId });
                    table.ForeignKey(
                        name: "FK_AspNetUserRoles_AspNetRoles_RoleId",
                        column: x => x.RoleId,
                        principalTable: "AspNetRoles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AspNetUserRoles_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AspNetUserTokens",
                columns: table => new
                {
                    UserId = table.Column<string>(type: "text", nullable: false),
                    LoginProvider = table.Column<string>(type: "text", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Value = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AspNetUserTokens", x => new { x.UserId, x.LoginProvider, x.Name });
                    table.ForeignKey(
                        name: "FK_AspNetUserTokens_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Transfers_WorkspaceId",
                table: "Transfers",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_TransferOverrides_WorkspaceId",
                table: "TransferOverrides",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_Transactions_WorkspaceId",
                table: "Transactions",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_RecurringItemExceptions_WorkspaceId",
                table: "RecurringItemExceptions",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_Recipes_WorkspaceId",
                table: "Recipes",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_RecipeIngredients_WorkspaceId",
                table: "RecipeIngredients",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_PlaidItems_WorkspaceId",
                table: "PlaidItems",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_PlaidAccounts_WorkspaceId",
                table: "PlaidAccounts",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_PantryItems_WorkspaceId",
                table: "PantryItems",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_Incomes_WorkspaceId",
                table: "Incomes",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_IncomeOverrides_WorkspaceId",
                table: "IncomeOverrides",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_HouseholdMembers_WorkspaceId",
                table: "HouseholdMembers",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_WorkspaceId",
                table: "Expenses",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseOverrides_WorkspaceId",
                table: "ExpenseOverrides",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_Categories_WorkspaceId",
                table: "Categories",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_BudgetPlans_WorkspaceId",
                table: "BudgetPlans",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_Accounts_WorkspaceId",
                table: "Accounts",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_AccountPlaidMappings_WorkspaceId",
                table: "AccountPlaidMappings",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_AccountOverrides_WorkspaceId",
                table: "AccountOverrides",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_AspNetRoleClaims_RoleId",
                table: "AspNetRoleClaims",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "RoleNameIndex",
                table: "AspNetRoles",
                column: "NormalizedName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUserClaims_UserId",
                table: "AspNetUserClaims",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUserLogins_UserId",
                table: "AspNetUserLogins",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUserRoles_RoleId",
                table: "AspNetUserRoles",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "EmailIndex",
                table: "AspNetUsers",
                column: "NormalizedEmail");

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUsers_WorkspaceId",
                table: "AspNetUsers",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "UserNameIndex",
                table: "AspNetUsers",
                column: "NormalizedUserName",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_AccountOverrides_Workspaces_WorkspaceId",
                table: "AccountOverrides",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_AccountPlaidMappings_Workspaces_WorkspaceId",
                table: "AccountPlaidMappings",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Accounts_Workspaces_WorkspaceId",
                table: "Accounts",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_BudgetPlans_Workspaces_WorkspaceId",
                table: "BudgetPlans",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Categories_Workspaces_WorkspaceId",
                table: "Categories",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ExpenseOverrides_Workspaces_WorkspaceId",
                table: "ExpenseOverrides",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Expenses_Workspaces_WorkspaceId",
                table: "Expenses",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_HouseholdMembers_Workspaces_WorkspaceId",
                table: "HouseholdMembers",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_IncomeOverrides_Workspaces_WorkspaceId",
                table: "IncomeOverrides",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Incomes_Workspaces_WorkspaceId",
                table: "Incomes",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PantryItems_Workspaces_WorkspaceId",
                table: "PantryItems",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PlaidAccounts_Workspaces_WorkspaceId",
                table: "PlaidAccounts",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PlaidItems_Workspaces_WorkspaceId",
                table: "PlaidItems",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_RecipeIngredients_Workspaces_WorkspaceId",
                table: "RecipeIngredients",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Recipes_Workspaces_WorkspaceId",
                table: "Recipes",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_RecurringItemExceptions_Workspaces_WorkspaceId",
                table: "RecurringItemExceptions",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Transactions_Workspaces_WorkspaceId",
                table: "Transactions",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TransferOverrides_Workspaces_WorkspaceId",
                table: "TransferOverrides",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Transfers_Workspaces_WorkspaceId",
                table: "Transfers",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AccountOverrides_Workspaces_WorkspaceId",
                table: "AccountOverrides");

            migrationBuilder.DropForeignKey(
                name: "FK_AccountPlaidMappings_Workspaces_WorkspaceId",
                table: "AccountPlaidMappings");

            migrationBuilder.DropForeignKey(
                name: "FK_Accounts_Workspaces_WorkspaceId",
                table: "Accounts");

            migrationBuilder.DropForeignKey(
                name: "FK_BudgetPlans_Workspaces_WorkspaceId",
                table: "BudgetPlans");

            migrationBuilder.DropForeignKey(
                name: "FK_Categories_Workspaces_WorkspaceId",
                table: "Categories");

            migrationBuilder.DropForeignKey(
                name: "FK_ExpenseOverrides_Workspaces_WorkspaceId",
                table: "ExpenseOverrides");

            migrationBuilder.DropForeignKey(
                name: "FK_Expenses_Workspaces_WorkspaceId",
                table: "Expenses");

            migrationBuilder.DropForeignKey(
                name: "FK_HouseholdMembers_Workspaces_WorkspaceId",
                table: "HouseholdMembers");

            migrationBuilder.DropForeignKey(
                name: "FK_IncomeOverrides_Workspaces_WorkspaceId",
                table: "IncomeOverrides");

            migrationBuilder.DropForeignKey(
                name: "FK_Incomes_Workspaces_WorkspaceId",
                table: "Incomes");

            migrationBuilder.DropForeignKey(
                name: "FK_PantryItems_Workspaces_WorkspaceId",
                table: "PantryItems");

            migrationBuilder.DropForeignKey(
                name: "FK_PlaidAccounts_Workspaces_WorkspaceId",
                table: "PlaidAccounts");

            migrationBuilder.DropForeignKey(
                name: "FK_PlaidItems_Workspaces_WorkspaceId",
                table: "PlaidItems");

            migrationBuilder.DropForeignKey(
                name: "FK_RecipeIngredients_Workspaces_WorkspaceId",
                table: "RecipeIngredients");

            migrationBuilder.DropForeignKey(
                name: "FK_Recipes_Workspaces_WorkspaceId",
                table: "Recipes");

            migrationBuilder.DropForeignKey(
                name: "FK_RecurringItemExceptions_Workspaces_WorkspaceId",
                table: "RecurringItemExceptions");

            migrationBuilder.DropForeignKey(
                name: "FK_Transactions_Workspaces_WorkspaceId",
                table: "Transactions");

            migrationBuilder.DropForeignKey(
                name: "FK_TransferOverrides_Workspaces_WorkspaceId",
                table: "TransferOverrides");

            migrationBuilder.DropForeignKey(
                name: "FK_Transfers_Workspaces_WorkspaceId",
                table: "Transfers");

            migrationBuilder.DropTable(
                name: "AspNetRoleClaims");

            migrationBuilder.DropTable(
                name: "AspNetUserClaims");

            migrationBuilder.DropTable(
                name: "AspNetUserLogins");

            migrationBuilder.DropTable(
                name: "AspNetUserRoles");

            migrationBuilder.DropTable(
                name: "AspNetUserTokens");

            migrationBuilder.DropTable(
                name: "AspNetRoles");

            migrationBuilder.DropTable(
                name: "AspNetUsers");

            migrationBuilder.DropTable(
                name: "Workspaces");

            migrationBuilder.DropIndex(
                name: "IX_Transfers_WorkspaceId",
                table: "Transfers");

            migrationBuilder.DropIndex(
                name: "IX_TransferOverrides_WorkspaceId",
                table: "TransferOverrides");

            migrationBuilder.DropIndex(
                name: "IX_Transactions_WorkspaceId",
                table: "Transactions");

            migrationBuilder.DropIndex(
                name: "IX_RecurringItemExceptions_WorkspaceId",
                table: "RecurringItemExceptions");

            migrationBuilder.DropIndex(
                name: "IX_Recipes_WorkspaceId",
                table: "Recipes");

            migrationBuilder.DropIndex(
                name: "IX_RecipeIngredients_WorkspaceId",
                table: "RecipeIngredients");

            migrationBuilder.DropIndex(
                name: "IX_PlaidItems_WorkspaceId",
                table: "PlaidItems");

            migrationBuilder.DropIndex(
                name: "IX_PlaidAccounts_WorkspaceId",
                table: "PlaidAccounts");

            migrationBuilder.DropIndex(
                name: "IX_PantryItems_WorkspaceId",
                table: "PantryItems");

            migrationBuilder.DropIndex(
                name: "IX_Incomes_WorkspaceId",
                table: "Incomes");

            migrationBuilder.DropIndex(
                name: "IX_IncomeOverrides_WorkspaceId",
                table: "IncomeOverrides");

            migrationBuilder.DropIndex(
                name: "IX_HouseholdMembers_WorkspaceId",
                table: "HouseholdMembers");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_WorkspaceId",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_ExpenseOverrides_WorkspaceId",
                table: "ExpenseOverrides");

            migrationBuilder.DropIndex(
                name: "IX_Categories_WorkspaceId",
                table: "Categories");

            migrationBuilder.DropIndex(
                name: "IX_BudgetPlans_WorkspaceId",
                table: "BudgetPlans");

            migrationBuilder.DropIndex(
                name: "IX_Accounts_WorkspaceId",
                table: "Accounts");

            migrationBuilder.DropIndex(
                name: "IX_AccountPlaidMappings_WorkspaceId",
                table: "AccountPlaidMappings");

            migrationBuilder.DropIndex(
                name: "IX_AccountOverrides_WorkspaceId",
                table: "AccountOverrides");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "Transfers");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "TransferOverrides");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "RecurringItemExceptions");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "Recipes");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "RecipeIngredients");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "PlaidItems");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "PlaidAccounts");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "PantryItems");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "Incomes");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "IncomeOverrides");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "HouseholdMembers");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "ExpenseOverrides");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "Categories");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "BudgetPlans");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "AccountPlaidMappings");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "AccountOverrides");
        }
    }
}
