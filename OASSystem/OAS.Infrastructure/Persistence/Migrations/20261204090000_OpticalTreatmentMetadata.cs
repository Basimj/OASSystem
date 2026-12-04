using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace OAS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(OasDbContext))]
[Migration("20261204090000_OpticalTreatmentMetadata")]
public sealed class OpticalTreatmentMetadata : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>("IsRework", "tbl_OpticalJobRemakes", type: "bit", schema: "dbo", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<Guid>("ReplacementWarehouseId", "tbl_OpticalJobRemakes", type: "uniqueidentifier", schema: "dbo", nullable: true);
        // Existing purchases/posted transactions identify the historical warehouse without rewriting stock.
        migrationBuilder.Sql(@"UPDATE r SET ReplacementWarehouseId = p.WarehouseId
FROM dbo.tbl_OpticalJobRemakes r
JOIN dbo.tbl_PurchaseRequestLines l ON l.Id = r.ReplacementPurchaseRequestLineId
JOIN dbo.tbl_PurchaseRequests p ON p.Id = l.PurchaseRequestId;
UPDATE r SET ReplacementWarehouseId = t.SourceWarehouseId
FROM dbo.tbl_OpticalJobRemakes r
JOIN dbo.tbl_InventoryTransactions t ON
(t.ReferenceType = 'OpticalJobMaterialIssue' AND t.ReferenceId = r.Id) OR
(t.ReferenceType = 'OpticalJobBreakage' AND t.ReferenceId = r.SourceBreakageId)
WHERE t.SourceWarehouseId IS NOT NULL;");
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("ReplacementWarehouseId", "tbl_OpticalJobRemakes", schema: "dbo");
        migrationBuilder.DropColumn("IsRework", "tbl_OpticalJobRemakes", schema: "dbo");
    }
}
