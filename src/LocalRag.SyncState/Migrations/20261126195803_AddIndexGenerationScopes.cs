using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LocalRag.SyncState.Migrations
{
    /// <inheritdoc />
    public partial class AddIndexGenerationScopes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_UrlSyncStates",
                table: "UrlSyncStates");

            migrationBuilder.DropPrimaryKey(
                name: "PK_UrlRowSyncStates",
                table: "UrlRowSyncStates");

            migrationBuilder.DropIndex(
                name: "IX_UrlRowSyncStates_MappingScope_TableName_LastCheckedUtc",
                table: "UrlRowSyncStates");

            migrationBuilder.DropIndex(
                name: "IX_UrlRowSyncStates_MappingScope_Url",
                table: "UrlRowSyncStates");

            migrationBuilder.DropPrimaryKey(
                name: "PK_TableSyncStates",
                table: "TableSyncStates");

            migrationBuilder.DropPrimaryKey(
                name: "PK_SqlKeylessRecords",
                table: "SqlKeylessRecords");

            migrationBuilder.DropIndex(
                name: "IX_IngestionWorkItems_ClaimedUntilUtc",
                table: "IngestionWorkItems");

            migrationBuilder.DropIndex(
                name: "IX_IngestionWorkItems_MappingId_SourceKey",
                table: "IngestionWorkItems");

            migrationBuilder.DropIndex(
                name: "IX_IngestionWorkItems_Status_NotBeforeUtc_Id",
                table: "IngestionWorkItems");

            migrationBuilder.DropIndex(
                name: "IX_IngestionWorkItems_Status_UpdatedUtc_Id",
                table: "IngestionWorkItems");

            migrationBuilder.DropPrimaryKey(
                name: "PK_DocumentIngestionStatuses",
                table: "DocumentIngestionStatuses");

            migrationBuilder.DropIndex(
                name: "IX_DocumentIngestionStatuses_Status_UpdatedUtc",
                table: "DocumentIngestionStatuses");

            migrationBuilder.AddColumn<long>(
                name: "IndexGeneration",
                table: "UrlSyncStates",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "IndexGeneration",
                table: "UrlRowSyncStates",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "IndexGeneration",
                table: "TableSyncStates",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "IndexGeneration",
                table: "SqlKeylessRecords",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "IndexGeneration",
                table: "IngestionWorkItems",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "IndexGeneration",
                table: "DocumentIngestionStatuses",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddPrimaryKey(
                name: "PK_UrlSyncStates",
                table: "UrlSyncStates",
                columns: new[] { "IndexGeneration", "Url" });

            migrationBuilder.AddPrimaryKey(
                name: "PK_UrlRowSyncStates",
                table: "UrlRowSyncStates",
                columns: new[] { "IndexGeneration", "MappingScope", "TableName", "RowKey" });

            migrationBuilder.AddPrimaryKey(
                name: "PK_TableSyncStates",
                table: "TableSyncStates",
                columns: new[] { "IndexGeneration", "TableName" });

            migrationBuilder.AddPrimaryKey(
                name: "PK_SqlKeylessRecords",
                table: "SqlKeylessRecords",
                columns: new[] { "IndexGeneration", "TableName", "RecordKey" });

            migrationBuilder.AddPrimaryKey(
                name: "PK_DocumentIngestionStatuses",
                table: "DocumentIngestionStatuses",
                columns: new[] { "IndexGeneration", "TableName", "DocumentKey" });

            migrationBuilder.CreateIndex(
                name: "IX_UrlRowSyncStates_IndexGeneration_MappingScope_TableName_Las~",
                table: "UrlRowSyncStates",
                columns: new[] { "IndexGeneration", "MappingScope", "TableName", "LastCheckedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_UrlRowSyncStates_IndexGeneration_MappingScope_Url",
                table: "UrlRowSyncStates",
                columns: new[] { "IndexGeneration", "MappingScope", "Url" });

            migrationBuilder.CreateIndex(
                name: "IX_IngestionWorkItems_IndexGeneration_ClaimedUntilUtc",
                table: "IngestionWorkItems",
                columns: new[] { "IndexGeneration", "ClaimedUntilUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_IngestionWorkItems_IndexGeneration_MappingId_SourceKey",
                table: "IngestionWorkItems",
                columns: new[] { "IndexGeneration", "MappingId", "SourceKey" },
                unique: true,
                filter: "\"Status\" = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "IX_IngestionWorkItems_IndexGeneration_Status_NotBeforeUtc_Id",
                table: "IngestionWorkItems",
                columns: new[] { "IndexGeneration", "Status", "NotBeforeUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_IngestionWorkItems_IndexGeneration_Status_UpdatedUtc_Id",
                table: "IngestionWorkItems",
                columns: new[] { "IndexGeneration", "Status", "UpdatedUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentIngestionStatuses_IndexGeneration_Status_UpdatedUtc",
                table: "DocumentIngestionStatuses",
                columns: new[] { "IndexGeneration", "Status", "UpdatedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_UrlSyncStates",
                table: "UrlSyncStates");

            migrationBuilder.DropPrimaryKey(
                name: "PK_UrlRowSyncStates",
                table: "UrlRowSyncStates");

            migrationBuilder.DropIndex(
                name: "IX_UrlRowSyncStates_IndexGeneration_MappingScope_TableName_Las~",
                table: "UrlRowSyncStates");

            migrationBuilder.DropIndex(
                name: "IX_UrlRowSyncStates_IndexGeneration_MappingScope_Url",
                table: "UrlRowSyncStates");

            migrationBuilder.DropPrimaryKey(
                name: "PK_TableSyncStates",
                table: "TableSyncStates");

            migrationBuilder.DropPrimaryKey(
                name: "PK_SqlKeylessRecords",
                table: "SqlKeylessRecords");

            migrationBuilder.DropIndex(
                name: "IX_IngestionWorkItems_IndexGeneration_ClaimedUntilUtc",
                table: "IngestionWorkItems");

            migrationBuilder.DropIndex(
                name: "IX_IngestionWorkItems_IndexGeneration_MappingId_SourceKey",
                table: "IngestionWorkItems");

            migrationBuilder.DropIndex(
                name: "IX_IngestionWorkItems_IndexGeneration_Status_NotBeforeUtc_Id",
                table: "IngestionWorkItems");

            migrationBuilder.DropIndex(
                name: "IX_IngestionWorkItems_IndexGeneration_Status_UpdatedUtc_Id",
                table: "IngestionWorkItems");

            migrationBuilder.DropPrimaryKey(
                name: "PK_DocumentIngestionStatuses",
                table: "DocumentIngestionStatuses");

            migrationBuilder.DropIndex(
                name: "IX_DocumentIngestionStatuses_IndexGeneration_Status_UpdatedUtc",
                table: "DocumentIngestionStatuses");

            migrationBuilder.DropColumn(
                name: "IndexGeneration",
                table: "UrlSyncStates");

            migrationBuilder.DropColumn(
                name: "IndexGeneration",
                table: "UrlRowSyncStates");

            migrationBuilder.DropColumn(
                name: "IndexGeneration",
                table: "TableSyncStates");

            migrationBuilder.DropColumn(
                name: "IndexGeneration",
                table: "SqlKeylessRecords");

            migrationBuilder.DropColumn(
                name: "IndexGeneration",
                table: "IngestionWorkItems");

            migrationBuilder.DropColumn(
                name: "IndexGeneration",
                table: "DocumentIngestionStatuses");

            migrationBuilder.AddPrimaryKey(
                name: "PK_UrlSyncStates",
                table: "UrlSyncStates",
                column: "Url");

            migrationBuilder.AddPrimaryKey(
                name: "PK_UrlRowSyncStates",
                table: "UrlRowSyncStates",
                columns: new[] { "MappingScope", "TableName", "RowKey" });

            migrationBuilder.AddPrimaryKey(
                name: "PK_TableSyncStates",
                table: "TableSyncStates",
                column: "TableName");

            migrationBuilder.AddPrimaryKey(
                name: "PK_SqlKeylessRecords",
                table: "SqlKeylessRecords",
                columns: new[] { "TableName", "RecordKey" });

            migrationBuilder.AddPrimaryKey(
                name: "PK_DocumentIngestionStatuses",
                table: "DocumentIngestionStatuses",
                columns: new[] { "TableName", "DocumentKey" });

            migrationBuilder.CreateIndex(
                name: "IX_UrlRowSyncStates_MappingScope_TableName_LastCheckedUtc",
                table: "UrlRowSyncStates",
                columns: new[] { "MappingScope", "TableName", "LastCheckedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_UrlRowSyncStates_MappingScope_Url",
                table: "UrlRowSyncStates",
                columns: new[] { "MappingScope", "Url" });

            migrationBuilder.CreateIndex(
                name: "IX_IngestionWorkItems_ClaimedUntilUtc",
                table: "IngestionWorkItems",
                column: "ClaimedUntilUtc");

            migrationBuilder.CreateIndex(
                name: "IX_IngestionWorkItems_MappingId_SourceKey",
                table: "IngestionWorkItems",
                columns: new[] { "MappingId", "SourceKey" },
                unique: true,
                filter: "\"Status\" = 'Pending'");

            migrationBuilder.CreateIndex(
                name: "IX_IngestionWorkItems_Status_NotBeforeUtc_Id",
                table: "IngestionWorkItems",
                columns: new[] { "Status", "NotBeforeUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_IngestionWorkItems_Status_UpdatedUtc_Id",
                table: "IngestionWorkItems",
                columns: new[] { "Status", "UpdatedUtc", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentIngestionStatuses_Status_UpdatedUtc",
                table: "DocumentIngestionStatuses",
                columns: new[] { "Status", "UpdatedUtc" });
        }
    }
}
