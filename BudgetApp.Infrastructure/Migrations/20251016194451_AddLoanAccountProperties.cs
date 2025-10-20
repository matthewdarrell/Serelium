using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BudgetApp.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLoanAccountProperties : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "InterestRate",
                table: "LoanAccounts",
                type: "decimal(5,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "LoanBalance",
                table: "LoanAccounts",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "MonthlyPayment",
                table: "LoanAccounts",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "PaymentAccountId",
                table: "LoanAccounts",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PaymentDay",
                table: "LoanAccounts",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_LoanAccounts_PaymentAccountId",
                table: "LoanAccounts",
                column: "PaymentAccountId");

            migrationBuilder.AddForeignKey(
                name: "FK_LoanAccounts_Accounts_PaymentAccountId",
                table: "LoanAccounts",
                column: "PaymentAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_LoanAccounts_Accounts_PaymentAccountId",
                table: "LoanAccounts");

            migrationBuilder.DropIndex(
                name: "IX_LoanAccounts_PaymentAccountId",
                table: "LoanAccounts");

            migrationBuilder.DropColumn(
                name: "InterestRate",
                table: "LoanAccounts");

            migrationBuilder.DropColumn(
                name: "LoanBalance",
                table: "LoanAccounts");

            migrationBuilder.DropColumn(
                name: "MonthlyPayment",
                table: "LoanAccounts");

            migrationBuilder.DropColumn(
                name: "PaymentAccountId",
                table: "LoanAccounts");

            migrationBuilder.DropColumn(
                name: "PaymentDay",
                table: "LoanAccounts");
        }
    }
}
