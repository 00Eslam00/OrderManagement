using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOutboxStreamRouting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OutboxMessages_OccurredAt",
                schema: "inventory",
                table: "OutboxMessages");

            migrationBuilder.AddColumn<string>(
                name: "PartitionKey",
                schema: "inventory",
                table: "OutboxMessages",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Topic",
                schema: "inventory",
                table: "OutboxMessages",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_Topic_OccurredAt",
                schema: "inventory",
                table: "OutboxMessages",
                columns: new[] { "Topic", "OccurredAt" },
                filter: "[ProcessedAt] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OutboxMessages_Topic_OccurredAt",
                schema: "inventory",
                table: "OutboxMessages");

            migrationBuilder.DropColumn(
                name: "PartitionKey",
                schema: "inventory",
                table: "OutboxMessages");

            migrationBuilder.DropColumn(
                name: "Topic",
                schema: "inventory",
                table: "OutboxMessages");

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_OccurredAt",
                schema: "inventory",
                table: "OutboxMessages",
                column: "OccurredAt",
                filter: "[ProcessedAt] IS NULL");
        }
    }
}
