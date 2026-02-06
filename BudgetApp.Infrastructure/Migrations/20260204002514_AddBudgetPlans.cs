using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BudgetApp.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddBudgetPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "BudgetPlanId",
                table: "Transfers",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BudgetPlanId",
                table: "RecurringItemExceptions",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BudgetPlanId",
                table: "Incomes",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BudgetPlanId",
                table: "Expenses",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BudgetPlanId",
                table: "Categories",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BudgetPlanId",
                table: "Accounts",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BudgetPlans",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedDate = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedDate = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BudgetPlans", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Transfers_BudgetPlanId",
                table: "Transfers",
                column: "BudgetPlanId");

            migrationBuilder.CreateIndex(
                name: "IX_RecurringItemExceptions_BudgetPlanId",
                table: "RecurringItemExceptions",
                column: "BudgetPlanId");

            migrationBuilder.CreateIndex(
                name: "IX_Incomes_BudgetPlanId",
                table: "Incomes",
                column: "BudgetPlanId");

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_BudgetPlanId",
                table: "Expenses",
                column: "BudgetPlanId");

            migrationBuilder.CreateIndex(
                name: "IX_Categories_BudgetPlanId",
                table: "Categories",
                column: "BudgetPlanId");

            migrationBuilder.CreateIndex(
                name: "IX_Accounts_BudgetPlanId",
                table: "Accounts",
                column: "BudgetPlanId");

            migrationBuilder.AddForeignKey(
                name: "FK_Accounts_BudgetPlans_BudgetPlanId",
                table: "Accounts",
                column: "BudgetPlanId",
                principalTable: "BudgetPlans",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Categories_BudgetPlans_BudgetPlanId",
                table: "Categories",
                column: "BudgetPlanId",
                principalTable: "BudgetPlans",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Expenses_BudgetPlans_BudgetPlanId",
                table: "Expenses",
                column: "BudgetPlanId",
                principalTable: "BudgetPlans",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Incomes_BudgetPlans_BudgetPlanId",
                table: "Incomes",
                column: "BudgetPlanId",
                principalTable: "BudgetPlans",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_RecurringItemExceptions_BudgetPlans_BudgetPlanId",
                table: "RecurringItemExceptions",
                column: "BudgetPlanId",
                principalTable: "BudgetPlans",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Transfers_BudgetPlans_BudgetPlanId",
                table: "Transfers",
                column: "BudgetPlanId",
                principalTable: "BudgetPlans",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Accounts_BudgetPlans_BudgetPlanId",
                table: "Accounts");

            migrationBuilder.DropForeignKey(
                name: "FK_Categories_BudgetPlans_BudgetPlanId",
                table: "Categories");

            migrationBuilder.DropForeignKey(
                name: "FK_Expenses_BudgetPlans_BudgetPlanId",
                table: "Expenses");

            migrationBuilder.DropForeignKey(
                name: "FK_Incomes_BudgetPlans_BudgetPlanId",
                table: "Incomes");

            migrationBuilder.DropForeignKey(
                name: "FK_RecurringItemExceptions_BudgetPlans_BudgetPlanId",
                table: "RecurringItemExceptions");

            migrationBuilder.DropForeignKey(
                name: "FK_Transfers_BudgetPlans_BudgetPlanId",
                table: "Transfers");

            migrationBuilder.DropTable(
                name: "BudgetPlans");

            migrationBuilder.DropIndex(
                name: "IX_Transfers_BudgetPlanId",
                table: "Transfers");

            migrationBuilder.DropIndex(
                name: "IX_RecurringItemExceptions_BudgetPlanId",
                table: "RecurringItemExceptions");

            migrationBuilder.DropIndex(
                name: "IX_Incomes_BudgetPlanId",
                table: "Incomes");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_BudgetPlanId",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_Categories_BudgetPlanId",
                table: "Categories");

            migrationBuilder.DropIndex(
                name: "IX_Accounts_BudgetPlanId",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "BudgetPlanId",
                table: "Transfers");

            migrationBuilder.DropColumn(
                name: "BudgetPlanId",
                table: "RecurringItemExceptions");

            migrationBuilder.DropColumn(
                name: "BudgetPlanId",
                table: "Incomes");

            migrationBuilder.DropColumn(
                name: "BudgetPlanId",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "BudgetPlanId",
                table: "Categories");

            migrationBuilder.DropColumn(
                name: "BudgetPlanId",
                table: "Accounts");
        }
    }
}
