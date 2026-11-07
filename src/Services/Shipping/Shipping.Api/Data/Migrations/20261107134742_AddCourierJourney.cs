using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Shipping.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCourierJourney : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<double>(
                name: "CurrentLatitude",
                schema: "shipping",
                table: "Shipments",
                type: "float",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "CurrentLongitude",
                schema: "shipping",
                table: "Shipments",
                type: "float",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeliveredAt",
                schema: "shipping",
                table: "Shipments",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "DestinationLatitude",
                schema: "shipping",
                table: "Shipments",
                type: "float",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<double>(
                name: "DestinationLongitude",
                schema: "shipping",
                table: "Shipments",
                type: "float",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PickedUpAt",
                schema: "shipping",
                table: "Shipments",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "Progress",
                schema: "shipping",
                table: "Shipments",
                type: "float",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "UpdatedAt",
                schema: "shipping",
                table: "Shipments",
                type: "datetimeoffset",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.CreateIndex(
                name: "IX_Shipments_Status",
                schema: "shipping",
                table: "Shipments",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Shipments_Status",
                schema: "shipping",
                table: "Shipments");

            migrationBuilder.DropColumn(
                name: "CurrentLatitude",
                schema: "shipping",
                table: "Shipments");

            migrationBuilder.DropColumn(
                name: "CurrentLongitude",
                schema: "shipping",
                table: "Shipments");

            migrationBuilder.DropColumn(
                name: "DeliveredAt",
                schema: "shipping",
                table: "Shipments");

            migrationBuilder.DropColumn(
                name: "DestinationLatitude",
                schema: "shipping",
                table: "Shipments");

            migrationBuilder.DropColumn(
                name: "DestinationLongitude",
                schema: "shipping",
                table: "Shipments");

            migrationBuilder.DropColumn(
                name: "PickedUpAt",
                schema: "shipping",
                table: "Shipments");

            migrationBuilder.DropColumn(
                name: "Progress",
                schema: "shipping",
                table: "Shipments");

            migrationBuilder.DropColumn(
                name: "UpdatedAt",
                schema: "shipping",
                table: "Shipments");
        }
    }
}
