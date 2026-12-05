using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftScheduler.Api.Data.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class SchedulePublication : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsDemo",
                table: "Organizations",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "Publications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JobId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PublishedAt = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Publications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Publications_Drafts_OrganizationId_PeriodId_JobId",
                        columns: x => new { x.OrganizationId, x.PeriodId, x.JobId },
                        principalTable: "Drafts",
                        principalColumns: new[] { "OrganizationId", "PeriodId", "JobId" });
                });

            migrationBuilder.CreateIndex(
                name: "IX_Organizations_OwnerKey_IsDemo",
                table: "Organizations",
                columns: new[] { "OwnerKey", "IsDemo" },
                unique: true,
                filter: "[IsDemo] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_Publications_OrganizationId_PeriodId_JobId",
                table: "Publications",
                columns: new[] { "OrganizationId", "PeriodId", "JobId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Publications_OrganizationId_PeriodId_PublishedAt_Id",
                table: "Publications",
                columns: new[] { "OrganizationId", "PeriodId", "PublishedAt", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Publications");

            migrationBuilder.DropIndex(
                name: "IX_Organizations_OwnerKey_IsDemo",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "IsDemo",
                table: "Organizations");
        }
    }
}
