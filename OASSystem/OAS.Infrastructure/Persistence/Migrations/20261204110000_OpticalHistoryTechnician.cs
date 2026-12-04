using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace OAS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(OasDbContext))]
[Migration("20261204110000_OpticalHistoryTechnician")]
public sealed class OpticalHistoryTechnician : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Do not backfill with the current technician: older assignments are not proven.
        migrationBuilder.AddColumn<Guid>("TechnicianId", "tbl_OpticalJobStatusHistory", type: "uniqueidentifier", schema: "dbo", nullable: true);
        migrationBuilder.AddColumn<string>("TechnicianName", "tbl_OpticalJobStatusHistory", type: "nvarchar(512)", schema: "dbo", maxLength: 512, nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("TechnicianName", "tbl_OpticalJobStatusHistory", schema: "dbo");
        migrationBuilder.DropColumn("TechnicianId", "tbl_OpticalJobStatusHistory", schema: "dbo");
    }
}
