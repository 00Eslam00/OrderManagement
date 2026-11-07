using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ordering.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddOutboxStreamRouting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OutboxMessages_OccurredAt",
                schema: "ordering",
                table: "OutboxMessages");

            migrationBuilder.AddColumn<string>(
                name: "PartitionKey",
                schema: "ordering",
                table: "OutboxMessages",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Topic",
                schema: "ordering",
                table: "OutboxMessages",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_Topic_OccurredAt",
                schema: "ordering",
                table: "OutboxMessages",
                columns: new[] { "Topic", "OccurredAt" },
                filter: "[ProcessedAt] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OutboxMessages_Topic_OccurredAt",
                schema: "ordering",
                table: "OutboxMessages");

            migrationBuilder.DropColumn(
                name: "PartitionKey",
                schema: "ordering",
                table: "OutboxMessages");

            migrationBuilder.DropColumn(
                name: "Topic",
                schema: "ordering",
                table: "OutboxMessages");

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_OccurredAt",
                schema: "ordering",
                table: "OutboxMessages",
                column: "OccurredAt",
                filter: "[ProcessedAt] IS NULL");
        }
    }
}
