using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BudgetApp.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddCategoryManagement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Step 1: Create Categories table first
            migrationBuilder.CreateTable(
                name: "Categories",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    Type = table.Column<int>(type: "INTEGER", nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    Color = table.Column<string>(type: "TEXT", maxLength: 7, nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedDate = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Categories", x => x.Id);
                });

            // Seed default categories
            var now = DateTime.UtcNow;

            // Fixed categories (Type = 1)
            migrationBuilder.InsertData(
                table: "Categories",
                columns: new[] { "Name", "Type", "Description", "Color", "IsActive", "CreatedDate" },
                values: new object[] { "Uncategorized", 2, "Default category for uncategorized items", "", true, now });

            migrationBuilder.InsertData(
                table: "Categories",
                columns: new[] { "Name", "Type", "Description", "Color", "IsActive", "CreatedDate" },
                values: new object[] { "Housing", 1, "Rent, mortgage, property taxes", "#FF6B6B", true, now });

            migrationBuilder.InsertData(
                table: "Categories",
                columns: new[] { "Name", "Type", "Description", "Color", "IsActive", "CreatedDate" },
                values: new object[] { "Utilities", 1, "Electric, water, gas, internet", "#4ECDC4", true, now });

            migrationBuilder.InsertData(
                table: "Categories",
                columns: new[] { "Name", "Type", "Description", "Color", "IsActive", "CreatedDate" },
                values: new object[] { "Transportation", 1, "Car payment, insurance, gas", "#45B7D1", true, now });

            migrationBuilder.InsertData(
                table: "Categories",
                columns: new[] { "Name", "Type", "Description", "Color", "IsActive", "CreatedDate" },
                values: new object[] { "Insurance", 1, "Health, life, home insurance", "#96CEB4", true, now });

            // Flexible categories (Type = 2)
            migrationBuilder.InsertData(
                table: "Categories",
                columns: new[] { "Name", "Type", "Description", "Color", "IsActive", "CreatedDate" },
                values: new object[] { "Groceries", 2, "Food and household supplies", "#FFEAA7", true, now });

            migrationBuilder.InsertData(
                table: "Categories",
                columns: new[] { "Name", "Type", "Description", "Color", "IsActive", "CreatedDate" },
                values: new object[] { "Dining Out", 2, "Restaurants and takeout", "#DFE6E9", true, now });

            migrationBuilder.InsertData(
                table: "Categories",
                columns: new[] { "Name", "Type", "Description", "Color", "IsActive", "CreatedDate" },
                values: new object[] { "Entertainment", 2, "Movies, streaming, hobbies", "#A29BFE", true, now });

            migrationBuilder.InsertData(
                table: "Categories",
                columns: new[] { "Name", "Type", "Description", "Color", "IsActive", "CreatedDate" },
                values: new object[] { "Shopping", 2, "Clothing, electronics, misc", "#FD79A8", true, now });

            // Savings categories (Type = 3)
            migrationBuilder.InsertData(
                table: "Categories",
                columns: new[] { "Name", "Type", "Description", "Color", "IsActive", "CreatedDate" },
                values: new object[] { "Emergency Fund", 3, "Emergency savings", "#00B894", true, now });

            migrationBuilder.InsertData(
                table: "Categories",
                columns: new[] { "Name", "Type", "Description", "Color", "IsActive", "CreatedDate" },
                values: new object[] { "Savings Goal", 3, "Planned savings", "#00CEC9", true, now });

            // Investing categories (Type = 4)
            migrationBuilder.InsertData(
                table: "Categories",
                columns: new[] { "Name", "Type", "Description", "Color", "IsActive", "CreatedDate" },
                values: new object[] { "Retirement", 4, "401k, IRA contributions", "#6C5CE7", true, now });

            migrationBuilder.InsertData(
                table: "Categories",
                columns: new[] { "Name", "Type", "Description", "Color", "IsActive", "CreatedDate" },
                values: new object[] { "Investments", 4, "Stocks, bonds, crypto", "#A55EEA", true, now });

            // Step 2: Drop old Category columns
            migrationBuilder.DropColumn(
                name: "Category",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "Category",
                table: "Incomes");

            migrationBuilder.DropColumn(
                name: "Category",
                table: "Expenses");

            // Step 3: Add CategoryId columns with default to first category (Uncategorized)
            migrationBuilder.AddColumn<int>(
                name: "CategoryId",
                table: "Transfers",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "CategoryId",
                table: "Transactions",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "CategoryId",
                table: "Incomes",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "CategoryId",
                table: "Expenses",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            // Step 4: Create indexes and foreign keys
            migrationBuilder.CreateIndex(
                name: "IX_Transfers_CategoryId",
                table: "Transfers",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_Transactions_CategoryId",
                table: "Transactions",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_Incomes_CategoryId",
                table: "Incomes",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_CategoryId",
                table: "Expenses",
                column: "CategoryId");

            migrationBuilder.AddForeignKey(
                name: "FK_Expenses_Categories_CategoryId",
                table: "Expenses",
                column: "CategoryId",
                principalTable: "Categories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Incomes_Categories_CategoryId",
                table: "Incomes",
                column: "CategoryId",
                principalTable: "Categories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Transactions_Categories_CategoryId",
                table: "Transactions",
                column: "CategoryId",
                principalTable: "Categories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Transfers_Categories_CategoryId",
                table: "Transfers",
                column: "CategoryId",
                principalTable: "Categories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Expenses_Categories_CategoryId",
                table: "Expenses");

            migrationBuilder.DropForeignKey(
                name: "FK_Incomes_Categories_CategoryId",
                table: "Incomes");

            migrationBuilder.DropForeignKey(
                name: "FK_Transactions_Categories_CategoryId",
                table: "Transactions");

            migrationBuilder.DropForeignKey(
                name: "FK_Transfers_Categories_CategoryId",
                table: "Transfers");

            migrationBuilder.DropTable(
                name: "Categories");

            migrationBuilder.DropIndex(
                name: "IX_Transfers_CategoryId",
                table: "Transfers");

            migrationBuilder.DropIndex(
                name: "IX_Transactions_CategoryId",
                table: "Transactions");

            migrationBuilder.DropIndex(
                name: "IX_Incomes_CategoryId",
                table: "Incomes");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_CategoryId",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "CategoryId",
                table: "Transfers");

            migrationBuilder.DropColumn(
                name: "CategoryId",
                table: "Transactions");

            migrationBuilder.DropColumn(
                name: "CategoryId",
                table: "Incomes");

            migrationBuilder.DropColumn(
                name: "CategoryId",
                table: "Expenses");

            migrationBuilder.AddColumn<string>(
                name: "Category",
                table: "Transactions",
                type: "TEXT",
                maxLength: 50,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Category",
                table: "Incomes",
                type: "TEXT",
                maxLength: 50,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Category",
                table: "Expenses",
                type: "TEXT",
                maxLength: 50,
                nullable: false,
                defaultValue: "");
        }
    }
}
