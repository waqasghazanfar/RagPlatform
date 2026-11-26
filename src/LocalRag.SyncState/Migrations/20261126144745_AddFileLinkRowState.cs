using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LocalRag.SyncState.Migrations
{
    /// <inheritdoc />
    public partial class AddFileLinkRowState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ConsecutiveMissingCount",
                table: "UrlRowSyncStates",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ExtractionError",
                table: "UrlRowSyncStates",
                type: "character varying(2048)",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_UrlRowSyncStates_MappingScope_TableName_LastCheckedUtc",
                table: "UrlRowSyncStates",
                columns: new[] { "MappingScope", "TableName", "LastCheckedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_UrlRowSyncStates_MappingScope_TableName_LastCheckedUtc",
                table: "UrlRowSyncStates");

            migrationBuilder.DropColumn(
                name: "ConsecutiveMissingCount",
                table: "UrlRowSyncStates");

            migrationBuilder.DropColumn(
                name: "ExtractionError",
                table: "UrlRowSyncStates");
        }
    }
}
