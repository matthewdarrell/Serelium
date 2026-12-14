using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace BudgetApp.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddBankTransactionMatching : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AmountPolicy",
                table: "Expenses",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Unset");

            migrationBuilder.AddColumn<string>(
                name: "MatchAlias",
                table: "Expenses",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BankTransactions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WorkspaceId = table.Column<int>(type: "integer", nullable: false),
                    ProviderTxnId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ProviderAccountId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    AccountId = table.Column<int>(type: "integer", nullable: true),
                    PostedDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    Name = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    MerchantName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CategoryPrimary = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CategoryDetailed = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Pending = table.Column<bool>(type: "boolean", nullable: false),
                    FirstSeenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSeenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BankTransactions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BankTransactions_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_BankTransactions_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExpenseAmountHistories",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WorkspaceId = table.Column<int>(type: "integer", nullable: false),
                    ExpenseId = table.Column<int>(type: "integer", nullable: false),
                    OldAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    NewAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    Source = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    BankTransactionIds = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExpenseAmountHistories", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExpenseAmountHistories_Expenses_ExpenseId",
                        column: x => x.ExpenseId,
                        principalTable: "Expenses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ExpenseAmountHistories_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TransactionMatches",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    WorkspaceId = table.Column<int>(type: "integer", nullable: false),
                    BankTransactionId = table.Column<int>(type: "integer", nullable: false),
                    ItemType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ItemId = table.Column<int>(type: "integer", nullable: false),
                    OccurrenceDate = table.Column<DateOnly>(type: "date", nullable: false),
                    MatchKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    NameScore = table.Column<decimal>(type: "numeric(9,4)", nullable: false),
                    AmountDelta = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    RecurringItemExceptionId = table.Column<int>(type: "integer", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TransactionMatches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TransactionMatches_BankTransactions_BankTransactionId",
                        column: x => x.BankTransactionId,
                        principalTable: "BankTransactions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TransactionMatches_RecurringItemExceptions_RecurringItemExc~",
                        column: x => x.RecurringItemExceptionId,
                        principalTable: "RecurringItemExceptions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_TransactionMatches_Workspaces_WorkspaceId",
                        column: x => x.WorkspaceId,
                        principalTable: "Workspaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BankTransactions_AccountId",
                table: "BankTransactions",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_BankTransactions_WorkspaceId",
                table: "BankTransactions",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_BankTransactions_WorkspaceId_PostedDate",
                table: "BankTransactions",
                columns: new[] { "WorkspaceId", "PostedDate" });

            migrationBuilder.CreateIndex(
                name: "IX_BankTransactions_WorkspaceId_ProviderTxnId",
                table: "BankTransactions",
                columns: new[] { "WorkspaceId", "ProviderTxnId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseAmountHistories_ExpenseId",
                table: "ExpenseAmountHistories",
                column: "ExpenseId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseAmountHistories_WorkspaceId",
                table: "ExpenseAmountHistories",
                column: "WorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_ExpenseAmountHistories_WorkspaceId_ExpenseId",
                table: "ExpenseAmountHistories",
                columns: new[] { "WorkspaceId", "ExpenseId" });

            migrationBuilder.CreateIndex(
                name: "IX_TransactionMatches_BankTransactionId",
                table: "TransactionMatches",
                column: "BankTransactionId");

            migrationBuilder.CreateIndex(
                name: "IX_TransactionMatches_OneActivePerOccurrence",
                table: "TransactionMatches",
                columns: new[] { "WorkspaceId", "ItemType", "ItemId", "OccurrenceDate" },
                unique: true,
                filter: "\"Status\" IN ('Applied', 'Proposed')");

            migrationBuilder.CreateIndex(
                name: "IX_TransactionMatches_OneActivePerTransaction",
                table: "TransactionMatches",
                columns: new[] { "WorkspaceId", "BankTransactionId" },
                unique: true,
                filter: "\"Status\" IN ('Applied', 'Proposed')");

            migrationBuilder.CreateIndex(
                name: "IX_TransactionMatches_RecurringItemExceptionId",
                table: "TransactionMatches",
                column: "RecurringItemExceptionId");

            migrationBuilder.CreateIndex(
                name: "IX_TransactionMatches_WorkspaceId",
                table: "TransactionMatches",
                column: "WorkspaceId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExpenseAmountHistories");

            migrationBuilder.DropTable(
                name: "TransactionMatches");

            migrationBuilder.DropTable(
                name: "BankTransactions");

            migrationBuilder.DropColumn(
                name: "AmountPolicy",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "MatchAlias",
                table: "Expenses");
        }
    }
}
