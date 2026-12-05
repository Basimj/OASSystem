using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace OAS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(OasDbContext))]
[Migration("20261205150000_OnePrescriptionPerCustomer")]
public sealed class OnePrescriptionPerCustomer : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            IF EXISTS (SELECT 1 FROM dbo.tbl_Prescriptions p JOIN dbo.tbl_WalkInCashSaleSettings w ON w.CustomerId=p.CustomerId GROUP BY p.CustomerId HAVING COUNT(*)>1)
                THROW 51000, 'Multiple prescriptions exist for the anonymous walk-in customer. Reassign them to real customers before migration.', 1;
            IF EXISTS (
                SELECT 1 FROM dbo.tbl_PrescriptionRevisions r JOIN dbo.tbl_Prescriptions p ON p.Id=r.PrescriptionId
                WHERE p.Status=4 AND r.IsActive=1 AND (
                    EXISTS(SELECT 1 FROM dbo.tbl_CustomerOrders o WHERE o.Status NOT IN (8,9) AND (o.PrescriptionRevisionId=r.Id OR EXISTS(SELECT 1 FROM dbo.tbl_CustomerOrderLines l WHERE l.CustomerOrderId=o.Id AND l.IsActive=1 AND l.PrescriptionRevisionId=r.Id)))
                    OR EXISTS(SELECT 1 FROM dbo.tbl_SalesInvoices i WHERE i.Status NOT IN (3,4) AND (i.PrescriptionRevisionId=r.Id OR EXISTS(SELECT 1 FROM dbo.tbl_SalesInvoiceLines l WHERE l.SalesInvoiceId=i.Id AND l.IsActive=1 AND l.PrescriptionRevisionId=r.Id)))
                )
            ) THROW 51001, 'A legacy cancelled prescription is referenced by an unfinished document. Resolve the document before migration.', 1;
            """);
        migrationBuilder.AddColumn<DateOnly>("PrescriptionDate", "tbl_PrescriptionRevisions", schema: "dbo", type: "date", nullable: true);
        migrationBuilder.AddColumn<string>("PrescribedBy", "tbl_PrescriptionRevisions", schema: "dbo", type: "nvarchar(150)", nullable: true, maxLength: 150);
        migrationBuilder.AddColumn<string>("ClinicName", "tbl_PrescriptionRevisions", schema: "dbo", type: "nvarchar(150)", nullable: true, maxLength: 150);
        migrationBuilder.AddColumn<string>("Notes", "tbl_PrescriptionRevisions", schema: "dbo", type: "nvarchar(1000)", nullable: true, maxLength: 1000);
        migrationBuilder.AddColumn<string>("CancellationReason", "tbl_PrescriptionRevisions", schema: "dbo", type: "nvarchar(500)", nullable: true, maxLength: 500);
        migrationBuilder.AddColumn<DateTimeOffset>("CancelledAtUtc", "tbl_PrescriptionRevisions", schema: "dbo", type: "datetimeoffset", nullable: true);
        migrationBuilder.AddColumn<string>("CancelledBy", "tbl_PrescriptionRevisions", schema: "dbo", type: "nvarchar(64)", nullable: true, maxLength: 64);
        migrationBuilder.Sql("""
            -- Preserve the original root metadata and revision identifiers for audit/reconciliation.
            SELECT p.Id AS OriginalPrescriptionId, p.CustomerId, p.PrescriptionCode AS OriginalCode,
                   p.PrescriptionDate, p.PrescribedBy, p.ClinicName, p.Notes, p.Status, p.IsActive,
                   p.CreatedAt, p.CreatedBy, p.UpdatedAt, p.UpdatedBy,
                   FIRST_VALUE(p.Id) OVER(PARTITION BY p.CustomerId ORDER BY p.CreatedAt, p.Id) AS RetainedPrescriptionId
            INTO dbo.tbl_PrescriptionLegacyRoots FROM dbo.tbl_Prescriptions p;
            SELECT r.Id AS RevisionId, r.PrescriptionId AS OriginalPrescriptionId, r.RevisionNumber AS OriginalRevisionNumber,
                   r.IsCurrent AS OriginalIsCurrent, r.IsActive AS OriginalIsActive
            INTO dbo.tbl_PrescriptionLegacyRevisionMap FROM dbo.tbl_PrescriptionRevisions r;

            UPDATE r SET PrescriptionDate=p.PrescriptionDate, PrescribedBy=p.PrescribedBy, ClinicName=p.ClinicName, Notes=p.Notes,
                IsActive=CASE WHEN p.Status=4 THEN 0 ELSE r.IsActive END,
                CancellationReason=CASE WHEN p.Status=4 OR r.IsActive=0 THEN N'إلغاء سابق قبل ترحيل الوصفات' ELSE NULL END
            FROM dbo.tbl_PrescriptionRevisions r JOIN dbo.tbl_Prescriptions p ON p.Id=r.PrescriptionId;

            -- Select only an explicitly current active revision of the most recent legacy root.
            -- Do not silently revive an earlier exam if the latest legacy root was cancelled.
            ;WITH latest AS (
                SELECT p.Id, p.CustomerId, ROW_NUMBER() OVER(PARTITION BY p.CustomerId ORDER BY p.PrescriptionDate DESC,p.CreatedAt DESC,p.Id DESC) AS rn
                FROM dbo.tbl_Prescriptions p
            )
            SELECT r.Id AS RevisionId INTO #ChosenCurrent
            FROM latest l JOIN dbo.tbl_Prescriptions p ON p.Id=l.Id
                JOIN dbo.tbl_PrescriptionRevisions r ON r.PrescriptionId=p.Id
            WHERE l.rn=1 AND p.Status=2 AND r.IsCurrent=1 AND r.IsActive=1
              AND NOT EXISTS (SELECT 1 FROM dbo.tbl_WalkInCashSaleSettings w WHERE w.CustomerId=p.CustomerId)
              AND EXISTS (SELECT 1 FROM dbo.tbl_PrescriptionEyeDetails e WHERE e.PrescriptionRevisionId=r.Id AND e.IsActive=1);

            DROP INDEX UX_PrescriptionRevisions_Current ON dbo.tbl_PrescriptionRevisions;
            DROP INDEX UX_PrescriptionRevisions_Prescription_Revision ON dbo.tbl_PrescriptionRevisions;
            ;WITH numbered AS (
                SELECT r.Id, m.RetainedPrescriptionId,
                    ROW_NUMBER() OVER(PARTITION BY m.RetainedPrescriptionId ORDER BY m.PrescriptionDate,m.CreatedAt,m.OriginalPrescriptionId,r.RevisionNumber,r.Id) AS NewNumber
                FROM dbo.tbl_PrescriptionRevisions r JOIN dbo.tbl_PrescriptionLegacyRoots m ON m.OriginalPrescriptionId=r.PrescriptionId
            )
            UPDATE r SET PrescriptionId=n.RetainedPrescriptionId, RevisionNumber=CONVERT(int,n.NewNumber),
                IsCurrent=CASE WHEN c.RevisionId IS NULL THEN 0 ELSE 1 END
            FROM dbo.tbl_PrescriptionRevisions r JOIN numbered n ON n.Id=r.Id LEFT JOIN #ChosenCurrent c ON c.RevisionId=r.Id;
            DELETE p FROM dbo.tbl_Prescriptions p JOIN dbo.tbl_PrescriptionLegacyRoots m ON m.OriginalPrescriptionId=p.Id
                WHERE m.OriginalPrescriptionId<>m.RetainedPrescriptionId;
            UPDATE p SET Status=CASE WHEN r.IsCurrent=1 THEN 2 ELSE 1 END, IsActive=1,
                PrescriptionDate=COALESCE(r.PrescriptionDate,p.PrescriptionDate),
                PrescribedBy=CASE WHEN r.Id IS NULL THEN p.PrescribedBy ELSE r.PrescribedBy END,
                ClinicName=CASE WHEN r.Id IS NULL THEN p.ClinicName ELSE r.ClinicName END,
                Notes=CASE WHEN r.Id IS NULL THEN p.Notes ELSE r.Notes END
            FROM dbo.tbl_Prescriptions p OUTER APPLY (
                SELECT TOP(1) r.* FROM dbo.tbl_PrescriptionRevisions r WHERE r.PrescriptionId=p.Id ORDER BY r.IsCurrent DESC,r.RevisionNumber DESC
            ) r;
            CREATE UNIQUE INDEX UX_PrescriptionRevisions_Current ON dbo.tbl_PrescriptionRevisions(PrescriptionId) WHERE IsCurrent=1;
            CREATE UNIQUE INDEX UX_PrescriptionRevisions_Prescription_Revision ON dbo.tbl_PrescriptionRevisions(PrescriptionId,RevisionNumber);
            DROP INDEX IX_Prescriptions_CustomerId ON dbo.tbl_Prescriptions;
            CREATE UNIQUE INDEX IX_Prescriptions_CustomerId ON dbo.tbl_Prescriptions(CustomerId);
            DROP TABLE #ChosenCurrent;
            """);
        migrationBuilder.AlterColumn<DateOnly>("PrescriptionDate", "tbl_PrescriptionRevisions", schema: "dbo", type: "date", nullable: false, oldClrType: typeof(DateOnly), oldType: "date", oldNullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("This data consolidation is irreversible automatically. Restore the pre-migration database backup.");
}
