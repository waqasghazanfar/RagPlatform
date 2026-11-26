using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LocalRag.SyncState.Migrations
{
    /// <inheritdoc />
    public partial class AddSqlRecordFileStates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SqlRecordFileStates",
                columns: table => new
                {
                    IndexGeneration = table.Column<long>(type: "bigint", nullable: false),
                    StateId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RecordId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    MappingScope = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    TableName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    RowKey = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    PartKey = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Url = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    ETag = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    LastModifiedUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ContentHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ContextHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    LastCheckedUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastSyncedUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ConsecutiveMissingCount = table.Column<int>(type: "integer", nullable: false),
                    ExtractionError = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SqlRecordFileStates", x => new { x.IndexGeneration, x.StateId });
                });

            migrationBuilder.CreateIndex(
                name: "IX_SqlRecordFileStates_IndexGeneration_MappingScope_TableName_~",
                table: "SqlRecordFileStates",
                columns: new[] { "IndexGeneration", "MappingScope", "TableName", "LastCheckedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SqlRecordFileStates_IndexGeneration_RecordId",
                table: "SqlRecordFileStates",
                columns: new[] { "IndexGeneration", "RecordId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SqlRecordFileStates");
        }
    }
}
