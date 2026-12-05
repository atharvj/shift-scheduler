using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftScheduler.Api.Data.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AssignmentLocks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AssignmentLocks",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ShiftId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Role = table.Column<string>(type: "varchar(48)", unicode: false, maxLength: 48, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AssignmentLocks", x => new { x.OrganizationId, x.PeriodId, x.MemberId, x.ShiftId });
                    table.ForeignKey(
                        name: "FK_AssignmentLocks_PeriodMembers_OrganizationId_PeriodId_MemberId",
                        columns: x => new { x.OrganizationId, x.PeriodId, x.MemberId },
                        principalTable: "PeriodMembers",
                        principalColumns: new[] { "OrganizationId", "PeriodId", "MemberId" });
                    table.ForeignKey(
                        name: "FK_AssignmentLocks_Requirements_OrganizationId_PeriodId_ShiftId_Role",
                        columns: x => new { x.OrganizationId, x.PeriodId, x.ShiftId, x.Role },
                        principalTable: "Requirements",
                        principalColumns: new[] { "OrganizationId", "PeriodId", "ShiftId", "Role" });
                });

            migrationBuilder.CreateIndex(
                name: "IX_AssignmentLocks_OrganizationId_PeriodId_ShiftId_Role",
                table: "AssignmentLocks",
                columns: new[] { "OrganizationId", "PeriodId", "ShiftId", "Role" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AssignmentLocks");
        }
    }
}
