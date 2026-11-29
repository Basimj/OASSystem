using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace OAS.Infrastructure.Persistence.Migrations;

[DbContext(typeof(OasDbContext))]
[Migration("20261129150000_CentralizeAccountingPostingAccounts")]
public sealed class CentralizeAccountingPostingAccounts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>("SalesRevenueAccountId", "tbl_AccountingSettings", type: "uniqueidentifier", schema: "dbo", nullable: true);
        migrationBuilder.CreateIndex("IX_tbl_AccountingSettings_SalesRevenueAccountId", "tbl_AccountingSettings", "SalesRevenueAccountId", schema: "dbo");
        migrationBuilder.AddForeignKey("FK_AccountingSettings_SalesRevenueAccount", "tbl_AccountingSettings", "SalesRevenueAccountId", "tbl_Accounts", principalColumn: "Id", schema: "dbo", principalSchema: "dbo", onDelete: ReferentialAction.Restrict);
        migrationBuilder.AddColumn<Guid>("TaxPayableAccountId", "tbl_AccountingSettings", type: "uniqueidentifier", schema: "dbo", nullable: true);
        migrationBuilder.CreateIndex("IX_tbl_AccountingSettings_TaxPayableAccountId", "tbl_AccountingSettings", "TaxPayableAccountId", schema: "dbo");
        migrationBuilder.AddForeignKey("FK_AccountingSettings_TaxPayableAccount", "tbl_AccountingSettings", "TaxPayableAccountId", "tbl_Accounts", principalColumn: "Id", schema: "dbo", principalSchema: "dbo", onDelete: ReferentialAction.Restrict);
        migrationBuilder.AddColumn<Guid>("CustomerAdvancesAccountId", "tbl_AccountingSettings", type: "uniqueidentifier", schema: "dbo", nullable: true);
        migrationBuilder.CreateIndex("IX_tbl_AccountingSettings_CustomerAdvancesAccountId", "tbl_AccountingSettings", "CustomerAdvancesAccountId", schema: "dbo");
        migrationBuilder.AddForeignKey("FK_AccountingSettings_CustomerAdvancesAccount", "tbl_AccountingSettings", "CustomerAdvancesAccountId", "tbl_Accounts", principalColumn: "Id", schema: "dbo", principalSchema: "dbo", onDelete: ReferentialAction.Restrict);
        migrationBuilder.AddColumn<Guid>("CogsAccountId", "tbl_AccountingSettings", type: "uniqueidentifier", schema: "dbo", nullable: true);
        migrationBuilder.CreateIndex("IX_tbl_AccountingSettings_CogsAccountId", "tbl_AccountingSettings", "CogsAccountId", schema: "dbo");
        migrationBuilder.AddForeignKey("FK_AccountingSettings_CogsAccount", "tbl_AccountingSettings", "CogsAccountId", "tbl_Accounts", principalColumn: "Id", schema: "dbo", principalSchema: "dbo", onDelete: ReferentialAction.Restrict);
        migrationBuilder.AddColumn<Guid>("OpeningOffsetAccountId", "tbl_AccountingSettings", type: "uniqueidentifier", schema: "dbo", nullable: true);
        migrationBuilder.CreateIndex("IX_tbl_AccountingSettings_OpeningOffsetAccountId", "tbl_AccountingSettings", "OpeningOffsetAccountId", schema: "dbo");
        migrationBuilder.AddForeignKey("FK_AccountingSettings_OpeningOffsetAccount", "tbl_AccountingSettings", "OpeningOffsetAccountId", "tbl_Accounts", principalColumn: "Id", schema: "dbo", principalSchema: "dbo", onDelete: ReferentialAction.Restrict);
        migrationBuilder.AddColumn<Guid>("ProductionDamageExpenseAccountId", "tbl_AccountingSettings", type: "uniqueidentifier", schema: "dbo", nullable: true);
        migrationBuilder.CreateIndex("IX_tbl_AccountingSettings_ProductionDamageExpenseAccountId", "tbl_AccountingSettings", "ProductionDamageExpenseAccountId", schema: "dbo");
        migrationBuilder.AddForeignKey("FK_AccountingSettings_ProductionDamageExpenseAccount", "tbl_AccountingSettings", "ProductionDamageExpenseAccountId", "tbl_Accounts", principalColumn: "Id", schema: "dbo", principalSchema: "dbo", onDelete: ReferentialAction.Restrict);
        migrationBuilder.Sql(@"
DECLARE @Roles TABLE (Module nvarchar(50), DocumentType nvarchar(50), Role nvarchar(50), Required bit);
INSERT INTO @Roles VALUES
(N'Sales',N'SalesInvoice',N'SalesRevenue',1),
(N'Sales',N'SalesInvoice',N'TaxPayable',0),
(N'Sales',N'SalesInvoice',N'Inventory',0),
(N'Sales',N'SalesInvoice',N'COGS',0),
(N'Purchasing',N'PurchaseReceipt',N'Inventory',1),
(N'Purchasing',N'PurchaseReceipt',N'GoodsReceivedNotInvoiced',1),
(N'Purchasing',N'PurchaseInvoice',N'GoodsReceivedNotInvoiced',1),
(N'Purchasing',N'PurchaseInvoice',N'PurchaseTax',0),
(N'Purchasing',N'PurchaseInvoice',N'PurchasePriceVariance',0),
(N'Accounting',N'CustomerAdvanceApplication',N'CustomerAdvances',1),
(N'Inventory',N'InventoryOpening',N'Inventory',1),
(N'Inventory',N'InventoryOpening',N'OpeningOffset',1),
(N'Optical',N'OpticalBreakage',N'Inventory',1),
(N'Optical',N'OpticalBreakage',N'ProductionDamageExpense',1);
IF NOT EXISTS (SELECT 1 FROM dbo.tbl_AccountingSettings) AND EXISTS (SELECT 1 FROM dbo.tbl_PostingProfiles WHERE IsActive = 1)
    THROW 51080, 'Accounting settings missing; configure base currency before centralizing posting accounts.', 1;
IF EXISTS (SELECT 1 FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId
  JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole
  WHERE p.IsActive=1 GROUP BY p.Id,l.AccountRole HAVING COUNT(*)>1)
    THROW 51081, 'Duplicate active posting roles; review before migration.', 1;
IF (SELECT COUNT(DISTINCT CONVERT(nvarchar(36),l.AccountId)) FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'SalesRevenue') > 1
    THROW 51082, 'Conflicting active posting accounts: SalesRevenue. Review before migration.', 1;
IF EXISTS (SELECT 1 FROM dbo.tbl_AccountingSettings s CROSS JOIN dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'SalesRevenue' AND s.SalesRevenueAccountId IS NOT NULL AND s.SalesRevenueAccountId<>l.AccountId)
    THROW 51083, 'Settings conflict with active posting account: SalesRevenue. Review before migration.', 1;
UPDATE s SET SalesRevenueAccountId=(SELECT TOP (1) l.AccountId FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'SalesRevenue')
FROM dbo.tbl_AccountingSettings s WHERE s.SalesRevenueAccountId IS NULL;
IF (SELECT COUNT(DISTINCT CONVERT(nvarchar(36),l.AccountId)) FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'TaxPayable') > 1
    THROW 51082, 'Conflicting active posting accounts: TaxPayable. Review before migration.', 1;
IF EXISTS (SELECT 1 FROM dbo.tbl_AccountingSettings s CROSS JOIN dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'TaxPayable' AND s.TaxPayableAccountId IS NOT NULL AND s.TaxPayableAccountId<>l.AccountId)
    THROW 51083, 'Settings conflict with active posting account: TaxPayable. Review before migration.', 1;
UPDATE s SET TaxPayableAccountId=(SELECT TOP (1) l.AccountId FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'TaxPayable')
FROM dbo.tbl_AccountingSettings s WHERE s.TaxPayableAccountId IS NULL;
IF (SELECT COUNT(DISTINCT CONVERT(nvarchar(36),l.AccountId)) FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'CustomerAdvances') > 1
    THROW 51082, 'Conflicting active posting accounts: CustomerAdvances. Review before migration.', 1;
IF EXISTS (SELECT 1 FROM dbo.tbl_AccountingSettings s CROSS JOIN dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'CustomerAdvances' AND s.CustomerAdvancesAccountId IS NOT NULL AND s.CustomerAdvancesAccountId<>l.AccountId)
    THROW 51083, 'Settings conflict with active posting account: CustomerAdvances. Review before migration.', 1;
UPDATE s SET CustomerAdvancesAccountId=(SELECT TOP (1) l.AccountId FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'CustomerAdvances')
FROM dbo.tbl_AccountingSettings s WHERE s.CustomerAdvancesAccountId IS NULL;
IF (SELECT COUNT(DISTINCT CONVERT(nvarchar(36),l.AccountId)) FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'COGS') > 1
    THROW 51082, 'Conflicting active posting accounts: COGS. Review before migration.', 1;
IF EXISTS (SELECT 1 FROM dbo.tbl_AccountingSettings s CROSS JOIN dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'COGS' AND s.CogsAccountId IS NOT NULL AND s.CogsAccountId<>l.AccountId)
    THROW 51083, 'Settings conflict with active posting account: COGS. Review before migration.', 1;
UPDATE s SET CogsAccountId=(SELECT TOP (1) l.AccountId FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'COGS')
FROM dbo.tbl_AccountingSettings s WHERE s.CogsAccountId IS NULL;
IF (SELECT COUNT(DISTINCT CONVERT(nvarchar(36),l.AccountId)) FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'Inventory') > 1
    THROW 51082, 'Conflicting active posting accounts: Inventory. Review before migration.', 1;
IF EXISTS (SELECT 1 FROM dbo.tbl_AccountingSettings s CROSS JOIN dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'Inventory' AND s.InventoryAccountId IS NOT NULL AND s.InventoryAccountId<>l.AccountId)
    THROW 51083, 'Settings conflict with active posting account: Inventory. Review before migration.', 1;
UPDATE s SET InventoryAccountId=(SELECT TOP (1) l.AccountId FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'Inventory')
FROM dbo.tbl_AccountingSettings s WHERE s.InventoryAccountId IS NULL;
IF (SELECT COUNT(DISTINCT CONVERT(nvarchar(36),l.AccountId)) FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'GoodsReceivedNotInvoiced') > 1
    THROW 51082, 'Conflicting active posting accounts: GoodsReceivedNotInvoiced. Review before migration.', 1;
IF EXISTS (SELECT 1 FROM dbo.tbl_AccountingSettings s CROSS JOIN dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'GoodsReceivedNotInvoiced' AND s.GrniAccountId IS NOT NULL AND s.GrniAccountId<>l.AccountId)
    THROW 51083, 'Settings conflict with active posting account: GoodsReceivedNotInvoiced. Review before migration.', 1;
UPDATE s SET GrniAccountId=(SELECT TOP (1) l.AccountId FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'GoodsReceivedNotInvoiced')
FROM dbo.tbl_AccountingSettings s WHERE s.GrniAccountId IS NULL;
IF (SELECT COUNT(DISTINCT CONVERT(nvarchar(36),l.AccountId)) FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'PurchaseTax') > 1
    THROW 51082, 'Conflicting active posting accounts: PurchaseTax. Review before migration.', 1;
IF EXISTS (SELECT 1 FROM dbo.tbl_AccountingSettings s CROSS JOIN dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'PurchaseTax' AND s.PurchaseTaxAccountId IS NOT NULL AND s.PurchaseTaxAccountId<>l.AccountId)
    THROW 51083, 'Settings conflict with active posting account: PurchaseTax. Review before migration.', 1;
UPDATE s SET PurchaseTaxAccountId=(SELECT TOP (1) l.AccountId FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'PurchaseTax')
FROM dbo.tbl_AccountingSettings s WHERE s.PurchaseTaxAccountId IS NULL;
IF (SELECT COUNT(DISTINCT CONVERT(nvarchar(36),l.AccountId)) FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'PurchasePriceVariance') > 1
    THROW 51082, 'Conflicting active posting accounts: PurchasePriceVariance. Review before migration.', 1;
IF EXISTS (SELECT 1 FROM dbo.tbl_AccountingSettings s CROSS JOIN dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'PurchasePriceVariance' AND s.PurchasePriceVarianceAccountId IS NOT NULL AND s.PurchasePriceVarianceAccountId<>l.AccountId)
    THROW 51083, 'Settings conflict with active posting account: PurchasePriceVariance. Review before migration.', 1;
UPDATE s SET PurchasePriceVarianceAccountId=(SELECT TOP (1) l.AccountId FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'PurchasePriceVariance')
FROM dbo.tbl_AccountingSettings s WHERE s.PurchasePriceVarianceAccountId IS NULL;
IF (SELECT COUNT(DISTINCT CONVERT(nvarchar(36),l.AccountId)) FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'OpeningOffset') > 1
    THROW 51082, 'Conflicting active posting accounts: OpeningOffset. Review before migration.', 1;
IF EXISTS (SELECT 1 FROM dbo.tbl_AccountingSettings s CROSS JOIN dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'OpeningOffset' AND s.OpeningOffsetAccountId IS NOT NULL AND s.OpeningOffsetAccountId<>l.AccountId)
    THROW 51083, 'Settings conflict with active posting account: OpeningOffset. Review before migration.', 1;
UPDATE s SET OpeningOffsetAccountId=(SELECT TOP (1) l.AccountId FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'OpeningOffset')
FROM dbo.tbl_AccountingSettings s WHERE s.OpeningOffsetAccountId IS NULL;
IF (SELECT COUNT(DISTINCT CONVERT(nvarchar(36),l.AccountId)) FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'ProductionDamageExpense') > 1
    THROW 51082, 'Conflicting active posting accounts: ProductionDamageExpense. Review before migration.', 1;
IF EXISTS (SELECT 1 FROM dbo.tbl_AccountingSettings s CROSS JOIN dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'ProductionDamageExpense' AND s.ProductionDamageExpenseAccountId IS NOT NULL AND s.ProductionDamageExpenseAccountId<>l.AccountId)
    THROW 51083, 'Settings conflict with active posting account: ProductionDamageExpense. Review before migration.', 1;
UPDATE s SET ProductionDamageExpenseAccountId=(SELECT TOP (1) l.AccountId FROM dbo.tbl_PostingProfiles p JOIN dbo.tbl_PostingProfileLines l ON p.Id=l.PostingProfileId JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType AND r.Role=l.AccountRole WHERE p.IsActive=1 AND r.Role=N'ProductionDamageExpense')
FROM dbo.tbl_AccountingSettings s WHERE s.ProductionDamageExpenseAccountId IS NULL;
DECLARE @Accounts TABLE (Role nvarchar(50), AccountId uniqueidentifier NULL);
INSERT INTO @Accounts SELECT v.Role,v.AccountId FROM dbo.tbl_AccountingSettings s CROSS APPLY (VALUES
(N'SalesRevenue',s.SalesRevenueAccountId),
(N'TaxPayable',s.TaxPayableAccountId),
(N'CustomerAdvances',s.CustomerAdvancesAccountId),
(N'COGS',s.CogsAccountId),
(N'Inventory',s.InventoryAccountId),
(N'GoodsReceivedNotInvoiced',s.GrniAccountId),
(N'PurchaseTax',s.PurchaseTaxAccountId),
(N'PurchasePriceVariance',s.PurchasePriceVarianceAccountId),
(N'OpeningOffset',s.OpeningOffsetAccountId),
(N'ProductionDamageExpense',s.ProductionDamageExpenseAccountId)) v(Role,AccountId);
-- Existing active accounts have already been checked for conflicts. Add missing configured rules.
INSERT INTO dbo.tbl_PostingProfileLines (Id,PostingProfileId,AccountRole,AccountId,IsRequired,CreatedAt)
SELECT NEWID(),p.Id,r.Role,a.AccountId,r.Required,SYSDATETIMEOFFSET()
FROM dbo.tbl_PostingProfiles p JOIN @Roles r ON r.Module=p.Module AND r.DocumentType=p.DocumentType
JOIN @Accounts a ON a.Role=r.Role AND a.AccountId IS NOT NULL
WHERE p.IsActive=1 AND NOT EXISTS(SELECT 1 FROM dbo.tbl_PostingProfileLines l WHERE l.PostingProfileId=p.Id AND l.AccountRole=r.Role);

");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        throw new NotSupportedException("Centralized settings migration is not automatically reversible. Restore the verified pre-migration backup.");
    }
}
