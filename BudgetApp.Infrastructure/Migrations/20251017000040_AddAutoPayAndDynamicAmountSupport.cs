using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BudgetApp.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAutoPayAndDynamicAmountSupport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DynamicAmountType",
                table: "Transfers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsAutoPay",
                table: "Transfers",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "UseDynamicAmount",
                table: "Transfers",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsAutoPay",
                table: "Incomes",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastStatementDate",
                table: "CreditCardAccounts",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "StatementBalance",
                table: "CreditCardAccounts",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DynamicAmountType",
                table: "Transfers");

            migrationBuilder.DropColumn(
                name: "IsAutoPay",
                table: "Transfers");

            migrationBuilder.DropColumn(
                name: "UseDynamicAmount",
                table: "Transfers");

            migrationBuilder.DropColumn(
                name: "IsAutoPay",
                table: "Incomes");

            migrationBuilder.DropColumn(
                name: "LastStatementDate",
                table: "CreditCardAccounts");

            migrationBuilder.DropColumn(
                name: "StatementBalance",
                table: "CreditCardAccounts");
        }
    }
}
