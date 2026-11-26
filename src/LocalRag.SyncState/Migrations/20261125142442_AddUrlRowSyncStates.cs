using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LocalRag.SyncState.Migrations
{
    /// <inheritdoc />
    public partial class AddUrlRowSyncStates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "UrlRowSyncStates",
                columns: table => new
                {
                    MappingScope = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    TableName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    RowKey = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    Url = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    ETag = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    LastModifiedUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ContentHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    LastCheckedUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastSyncedUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UrlRowSyncStates", x => new { x.MappingScope, x.TableName, x.RowKey });
                });

            migrationBuilder.CreateIndex(
                name: "IX_UrlRowSyncStates_MappingScope_Url",
                table: "UrlRowSyncStates",
                columns: new[] { "MappingScope", "Url" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UrlRowSyncStates");
        }
    }
}
