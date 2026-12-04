using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace OAS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(OasDbContext))]
[Migration("20261204140000_OpticalTreatmentQualityResult")]
public sealed class OpticalTreatmentQualityResult : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>("ResultQualityCheckId", "tbl_OpticalJobRemakes", type: "uniqueidentifier", schema: "dbo", nullable: true);
        migrationBuilder.CreateIndex("IX_tbl_OpticalJobRemakes_ResultQualityCheckId", "tbl_OpticalJobRemakes", "ResultQualityCheckId", schema: "dbo");
        migrationBuilder.AddForeignKey("FK_OpticalJobRemakes_ResultQualityCheck", "tbl_OpticalJobRemakes", "ResultQualityCheckId", "tbl_OpticalQualityChecks", principalColumn: "Id", schema: "dbo", principalSchema: "dbo", onDelete: ReferentialAction.Restrict);
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey("FK_OpticalJobRemakes_ResultQualityCheck", "tbl_OpticalJobRemakes", schema: "dbo");
        migrationBuilder.DropIndex("IX_tbl_OpticalJobRemakes_ResultQualityCheckId", "tbl_OpticalJobRemakes", schema: "dbo");
        migrationBuilder.DropColumn("ResultQualityCheckId", "tbl_OpticalJobRemakes", schema: "dbo");
    }
}
