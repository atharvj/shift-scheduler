using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftScheduler.Api.Data.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class EditableShifts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OriginalName",
                table: "Shifts",
                type: "nvarchar(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsRetired",
                table: "Requirements",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OriginalName",
                table: "Shifts");

            migrationBuilder.DropColumn(
                name: "IsRetired",
                table: "Requirements");
        }
    }
}
