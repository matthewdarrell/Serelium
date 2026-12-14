using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BudgetApp.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddApiKeyWorkspaceScope : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CreatedByUserId",
                table: "ApiKeys",
                type: "character varying(450)",
                maxLength: 450,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "WorkspaceId",
                table: "ApiKeys",
                type: "integer",
                nullable: true);

            // Existing rows were created before keys were workspace-scoped. Copy the
            // creator and that user's workspace, then drop any row that cannot be
            // tied to a real workspace so the column can become required.
            migrationBuilder.Sql("""
                UPDATE "ApiKeys" AS k
                SET "CreatedByUserId" = k."UserId"
                WHERE k."CreatedByUserId" IS NULL;

                UPDATE "ApiKeys" AS k
                SET "WorkspaceId" = u."WorkspaceId"
                FROM "AspNetUsers" AS u
                WHERE k."UserId" = u."Id"
                  AND k."WorkspaceId" IS NULL
                  AND u."WorkspaceId" > 0;

                DELETE FROM "ApiKeys" WHERE "WorkspaceId" IS NULL;
                """);

            migrationBuilder.AlterColumn<int>(
                name: "WorkspaceId",
                table: "ApiKeys",
                type: "integer",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ApiKeys_WorkspaceId",
                table: "ApiKeys",
                column: "WorkspaceId");

            migrationBuilder.AddForeignKey(
                name: "FK_ApiKeys_Workspaces_WorkspaceId",
                table: "ApiKeys",
                column: "WorkspaceId",
                principalTable: "Workspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ApiKeys_Workspaces_WorkspaceId",
                table: "ApiKeys");

            migrationBuilder.DropIndex(
                name: "IX_ApiKeys_WorkspaceId",
                table: "ApiKeys");

            migrationBuilder.DropColumn(
                name: "CreatedByUserId",
                table: "ApiKeys");

            migrationBuilder.DropColumn(
                name: "WorkspaceId",
                table: "ApiKeys");
        }
    }
}
