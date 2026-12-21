using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BudgetApp.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAccountInterestAccrual : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "Apy",
                table: "SavingsAccounts",
                type: "numeric(7,4)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "InterestPostingDay",
                table: "SavingsAccounts",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AccruesInterest",
                table: "CreditCardAccounts",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "Apr",
                table: "CreditCardAccounts",
                type: "numeric(7,4)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "InterestPostingDay",
                table: "CreditCardAccounts",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PromoAprEndDate",
                table: "CreditCardAccounts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Apy",
                table: "CheckingAccounts",
                type: "numeric(7,4)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "InterestPostingDay",
                table: "CheckingAccounts",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AccruesInterest",
                table: "AccountOverrides",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Apr",
                table: "AccountOverrides",
                type: "numeric(18,4)",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Apy",
                table: "AccountOverrides",
                type: "numeric(18,4)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "InterestPostingDay",
                table: "AccountOverrides",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PromoAprEndDate",
                table: "AccountOverrides",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Apy",
                table: "SavingsAccounts");

            migrationBuilder.DropColumn(
                name: "InterestPostingDay",
                table: "SavingsAccounts");

            migrationBuilder.DropColumn(
                name: "AccruesInterest",
                table: "CreditCardAccounts");

            migrationBuilder.DropColumn(
                name: "Apr",
                table: "CreditCardAccounts");

            migrationBuilder.DropColumn(
                name: "InterestPostingDay",
                table: "CreditCardAccounts");

            migrationBuilder.DropColumn(
                name: "PromoAprEndDate",
                table: "CreditCardAccounts");

            migrationBuilder.DropColumn(
                name: "Apy",
                table: "CheckingAccounts");

            migrationBuilder.DropColumn(
                name: "InterestPostingDay",
                table: "CheckingAccounts");

            migrationBuilder.DropColumn(
                name: "AccruesInterest",
                table: "AccountOverrides");

            migrationBuilder.DropColumn(
                name: "Apr",
                table: "AccountOverrides");

            migrationBuilder.DropColumn(
                name: "Apy",
                table: "AccountOverrides");

            migrationBuilder.DropColumn(
                name: "InterestPostingDay",
                table: "AccountOverrides");

            migrationBuilder.DropColumn(
                name: "PromoAprEndDate",
                table: "AccountOverrides");
        }
    }
}
