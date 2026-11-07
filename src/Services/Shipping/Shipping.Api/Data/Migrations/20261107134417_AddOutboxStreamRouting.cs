using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shipping.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddOutboxStreamRouting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OutboxMessages_OccurredAt",
                schema: "shipping",
                table: "OutboxMessages");

            migrationBuilder.AddColumn<string>(
                name: "PartitionKey",
                schema: "shipping",
                table: "OutboxMessages",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Topic",
                schema: "shipping",
                table: "OutboxMessages",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_Topic_OccurredAt",
                schema: "shipping",
                table: "OutboxMessages",
                columns: new[] { "Topic", "OccurredAt" },
                filter: "[ProcessedAt] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OutboxMessages_Topic_OccurredAt",
                schema: "shipping",
                table: "OutboxMessages");

            migrationBuilder.DropColumn(
                name: "PartitionKey",
                schema: "shipping",
                table: "OutboxMessages");

            migrationBuilder.DropColumn(
                name: "Topic",
                schema: "shipping",
                table: "OutboxMessages");

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMessages_OccurredAt",
                schema: "shipping",
                table: "OutboxMessages",
                column: "OccurredAt",
                filter: "[ProcessedAt] IS NULL");
        }
    }
}
