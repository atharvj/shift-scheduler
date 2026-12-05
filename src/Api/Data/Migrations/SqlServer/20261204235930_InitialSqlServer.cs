using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftScheduler.Api.Data.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class InitialSqlServer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Organizations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OwnerKey = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Organizations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Members",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Members", x => x.Id);
                    table.UniqueConstraint("AK_Members_OrganizationId_Id", x => new { x.OrganizationId, x.Id });
                    table.ForeignKey(
                        name: "FK_Members_Organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organizations",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "Periods",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    Revision = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Periods", x => x.Id);
                    table.UniqueConstraint("AK_Periods_OrganizationId_Id", x => new { x.OrganizationId, x.Id });
                    table.ForeignKey(
                        name: "FK_Periods_Organizations_OrganizationId",
                        column: x => x.OrganizationId,
                        principalTable: "Organizations",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "MemberRoles",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Role = table.Column<string>(type: "varchar(48)", unicode: false, maxLength: 48, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MemberRoles", x => new { x.OrganizationId, x.MemberId, x.Role });
                    table.ForeignKey(
                        name: "FK_MemberRoles_Members_OrganizationId_MemberId",
                        columns: x => new { x.OrganizationId, x.MemberId },
                        principalTable: "Members",
                        principalColumns: new[] { "OrganizationId", "Id" });
                });

            migrationBuilder.CreateTable(
                name: "Jobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InputRevision = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Version = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InputJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Engine = table.Column<string>(type: "varchar(24)", unicode: false, maxLength: 24, nullable: false),
                    BudgetMilliseconds = table.Column<int>(type: "int", nullable: false),
                    SolverSeed = table.Column<int>(type: "int", nullable: false),
                    SolverWorkers = table.Column<int>(type: "int", nullable: false),
                    QueuedAt = table.Column<long>(type: "bigint", nullable: false),
                    StartedAt = table.Column<long>(type: "bigint", nullable: true),
                    FinishedAt = table.Column<long>(type: "bigint", nullable: true),
                    State = table.Column<int>(type: "int", nullable: false),
                    ActiveSlot = table.Column<int>(type: "int", nullable: true),
                    ResultStatus = table.Column<int>(type: "int", nullable: true),
                    SolverStatus = table.Column<int>(type: "int", nullable: true),
                    Source = table.Column<int>(type: "int", nullable: false),
                    ProvenOptimal = table.Column<bool>(type: "bit", nullable: false),
                    DiagnosticsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    SolverStatisticsJson = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Jobs", x => x.Id);
                    table.UniqueConstraint("AK_Jobs_OrganizationId_PeriodId_Id_InputRevision", x => new { x.OrganizationId, x.PeriodId, x.Id, x.InputRevision });
                    table.CheckConstraint("CK_Jobs_ActiveSlot", "([State] IN (0, 1) AND [ActiveSlot] IS NOT NULL AND [ActiveSlot] = 1) OR ([State] IN (2, 3, 4) AND [ActiveSlot] IS NULL)");
                    table.CheckConstraint("CK_Jobs_Budget", "[BudgetMilliseconds] BETWEEN 10 AND 30000");
                    table.ForeignKey(
                        name: "FK_Jobs_Periods_OrganizationId_PeriodId",
                        columns: x => new { x.OrganizationId, x.PeriodId },
                        principalTable: "Periods",
                        principalColumns: new[] { "OrganizationId", "Id" });
                });

            migrationBuilder.CreateTable(
                name: "PeriodMembers",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PeriodMembers", x => new { x.OrganizationId, x.PeriodId, x.MemberId });
                    table.ForeignKey(
                        name: "FK_PeriodMembers_Members_OrganizationId_MemberId",
                        columns: x => new { x.OrganizationId, x.MemberId },
                        principalTable: "Members",
                        principalColumns: new[] { "OrganizationId", "Id" });
                    table.ForeignKey(
                        name: "FK_PeriodMembers_Periods_OrganizationId_PeriodId",
                        columns: x => new { x.OrganizationId, x.PeriodId },
                        principalTable: "Periods",
                        principalColumns: new[] { "OrganizationId", "Id" });
                });

            migrationBuilder.CreateTable(
                name: "Shifts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    StartMinute = table.Column<long>(type: "bigint", nullable: false),
                    EndMinute = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Shifts", x => x.Id);
                    table.UniqueConstraint("AK_Shifts_OrganizationId_PeriodId_Id", x => new { x.OrganizationId, x.PeriodId, x.Id });
                    table.CheckConstraint("CK_Shifts_Time", "[StartMinute] < [EndMinute]");
                    table.ForeignKey(
                        name: "FK_Shifts_Periods_OrganizationId_PeriodId",
                        columns: x => new { x.OrganizationId, x.PeriodId },
                        principalTable: "Periods",
                        principalColumns: new[] { "OrganizationId", "Id" });
                });

            migrationBuilder.CreateTable(
                name: "Drafts",
                columns: table => new
                {
                    JobId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InputRevision = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Drafts", x => x.JobId);
                    table.UniqueConstraint("AK_Drafts_OrganizationId_PeriodId_JobId", x => new { x.OrganizationId, x.PeriodId, x.JobId });
                    table.ForeignKey(
                        name: "FK_Drafts_Jobs_OrganizationId_PeriodId_JobId_InputRevision",
                        columns: x => new { x.OrganizationId, x.PeriodId, x.JobId, x.InputRevision },
                        principalTable: "Jobs",
                        principalColumns: new[] { "OrganizationId", "PeriodId", "Id", "InputRevision" });
                });

            migrationBuilder.CreateTable(
                name: "Availability",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StartMinute = table.Column<long>(type: "bigint", nullable: false),
                    EndMinute = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Availability", x => x.Id);
                    table.CheckConstraint("CK_Availability_Time", "[StartMinute] < [EndMinute]");
                    table.ForeignKey(
                        name: "FK_Availability_PeriodMembers_OrganizationId_PeriodId_MemberId",
                        columns: x => new { x.OrganizationId, x.PeriodId, x.MemberId },
                        principalTable: "PeriodMembers",
                        principalColumns: new[] { "OrganizationId", "PeriodId", "MemberId" });
                });

            migrationBuilder.CreateTable(
                name: "Preferences",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ShiftId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Points = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Preferences", x => new { x.OrganizationId, x.PeriodId, x.MemberId, x.ShiftId });
                    table.CheckConstraint("CK_Preferences_Points", "[Points] BETWEEN 0 AND 3");
                    table.ForeignKey(
                        name: "FK_Preferences_PeriodMembers_OrganizationId_PeriodId_MemberId",
                        columns: x => new { x.OrganizationId, x.PeriodId, x.MemberId },
                        principalTable: "PeriodMembers",
                        principalColumns: new[] { "OrganizationId", "PeriodId", "MemberId" });
                    table.ForeignKey(
                        name: "FK_Preferences_Shifts_OrganizationId_PeriodId_ShiftId",
                        columns: x => new { x.OrganizationId, x.PeriodId, x.ShiftId },
                        principalTable: "Shifts",
                        principalColumns: new[] { "OrganizationId", "PeriodId", "Id" });
                });

            migrationBuilder.CreateTable(
                name: "Requirements",
                columns: table => new
                {
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ShiftId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Role = table.Column<string>(type: "varchar(48)", unicode: false, maxLength: 48, nullable: false),
                    Count = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Requirements", x => new { x.OrganizationId, x.PeriodId, x.ShiftId, x.Role });
                    table.CheckConstraint("CK_Requirements_Count", "[Count] BETWEEN 1 AND 250");
                    table.ForeignKey(
                        name: "FK_Requirements_Shifts_OrganizationId_PeriodId_ShiftId",
                        columns: x => new { x.OrganizationId, x.PeriodId, x.ShiftId },
                        principalTable: "Shifts",
                        principalColumns: new[] { "OrganizationId", "PeriodId", "Id" });
                });

            migrationBuilder.CreateTable(
                name: "Assignments",
                columns: table => new
                {
                    JobId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrganizationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MemberId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ShiftId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Role = table.Column<string>(type: "varchar(48)", unicode: false, maxLength: 48, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Assignments", x => new { x.OrganizationId, x.PeriodId, x.JobId, x.MemberId, x.ShiftId });
                    table.ForeignKey(
                        name: "FK_Assignments_Drafts_OrganizationId_PeriodId_JobId",
                        columns: x => new { x.OrganizationId, x.PeriodId, x.JobId },
                        principalTable: "Drafts",
                        principalColumns: new[] { "OrganizationId", "PeriodId", "JobId" });
                    table.ForeignKey(
                        name: "FK_Assignments_PeriodMembers_OrganizationId_PeriodId_MemberId",
                        columns: x => new { x.OrganizationId, x.PeriodId, x.MemberId },
                        principalTable: "PeriodMembers",
                        principalColumns: new[] { "OrganizationId", "PeriodId", "MemberId" });
                    table.ForeignKey(
                        name: "FK_Assignments_Requirements_OrganizationId_PeriodId_ShiftId_Role",
                        columns: x => new { x.OrganizationId, x.PeriodId, x.ShiftId, x.Role },
                        principalTable: "Requirements",
                        principalColumns: new[] { "OrganizationId", "PeriodId", "ShiftId", "Role" });
                });

            migrationBuilder.CreateIndex(
                name: "IX_Assignments_OrganizationId_PeriodId_MemberId",
                table: "Assignments",
                columns: new[] { "OrganizationId", "PeriodId", "MemberId" });

            migrationBuilder.CreateIndex(
                name: "IX_Assignments_OrganizationId_PeriodId_ShiftId_Role",
                table: "Assignments",
                columns: new[] { "OrganizationId", "PeriodId", "ShiftId", "Role" });

            migrationBuilder.CreateIndex(
                name: "IX_Availability_OrganizationId_PeriodId_MemberId_StartMinute_EndMinute",
                table: "Availability",
                columns: new[] { "OrganizationId", "PeriodId", "MemberId", "StartMinute", "EndMinute" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Drafts_OrganizationId_PeriodId_InputRevision_CreatedAt",
                table: "Drafts",
                columns: new[] { "OrganizationId", "PeriodId", "InputRevision", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Drafts_OrganizationId_PeriodId_JobId_InputRevision",
                table: "Drafts",
                columns: new[] { "OrganizationId", "PeriodId", "JobId", "InputRevision" });

            migrationBuilder.CreateIndex(
                name: "IX_Jobs_OrganizationId_PeriodId_ActiveSlot",
                table: "Jobs",
                columns: new[] { "OrganizationId", "PeriodId", "ActiveSlot" },
                unique: true,
                filter: "[ActiveSlot] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Jobs_State_QueuedAt_Id",
                table: "Jobs",
                columns: new[] { "State", "QueuedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_Organizations_OwnerKey_Id",
                table: "Organizations",
                columns: new[] { "OwnerKey", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_PeriodMembers_OrganizationId_MemberId",
                table: "PeriodMembers",
                columns: new[] { "OrganizationId", "MemberId" });

            migrationBuilder.CreateIndex(
                name: "IX_Preferences_OrganizationId_PeriodId_ShiftId",
                table: "Preferences",
                columns: new[] { "OrganizationId", "PeriodId", "ShiftId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Assignments");

            migrationBuilder.DropTable(
                name: "Availability");

            migrationBuilder.DropTable(
                name: "MemberRoles");

            migrationBuilder.DropTable(
                name: "Preferences");

            migrationBuilder.DropTable(
                name: "Drafts");

            migrationBuilder.DropTable(
                name: "Requirements");

            migrationBuilder.DropTable(
                name: "PeriodMembers");

            migrationBuilder.DropTable(
                name: "Jobs");

            migrationBuilder.DropTable(
                name: "Shifts");

            migrationBuilder.DropTable(
                name: "Members");

            migrationBuilder.DropTable(
                name: "Periods");

            migrationBuilder.DropTable(
                name: "Organizations");
        }
    }
}
