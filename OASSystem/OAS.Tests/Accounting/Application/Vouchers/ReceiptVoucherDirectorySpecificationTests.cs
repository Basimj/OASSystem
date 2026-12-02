using NUnit.Framework;
using OAS.Application.Accounting.ReceiptVouchers.Specifications;
using OAS.Contracts.Common.Pagination;
using OAS.Domain.Accounting.Entities;
using OAS.Domain.Accounting.Enums;

namespace OAS.Tests.Accounting.Application.Vouchers;

[TestFixture]
public sealed class ReceiptVoucherDirectorySpecificationTests
{
    [Test]
    public void Filters_RequireMatchingPartyCurrencyAndPaymentOnTheSameLine()
    {
        var currency = Guid.NewGuid();
        var date = new DateOnly(2026, 11, 30);
        var voucher = ReceiptVoucher.CreateSettlementDocument(Guid.NewGuid(), "RV-2026-001", date, currency, "YER", 2, 300m, "تحصيل");
        voucher.AddLine(Line(voucher, 1, "علي", "SAR", PaymentMethod.Cash));
        voucher.AddLine(Line(voucher, 2, "محمد", "YER", PaymentMethod.BankTransfer));
        var request = new PageRequest
        {
            Search = "RV-2026", Status = "draft", DateFrom = date, DateTo = date,
            ReceiptPartyType = (int)SettlementPartyType.Other, ReceiptPartySearch = "علي",
            ReceiptCurrencyCode = "SAR", PaymentMethod = (int)PaymentMethod.Cash
        };
        var factory = new ReceiptVoucherPageSpecification();
        bool Match(PageRequest r) => factory.CreatePageSpecification(r).Criteria!.Compile()(voucher);
        Assert.That(Match(request), Is.True);
        Assert.That(Match(request with { PaymentMethod = (int)PaymentMethod.BankTransfer }), Is.False);
        Assert.That(Match(request with { ReceiptCurrencyCode = "YER" }), Is.False);
        Assert.That(Match(request with { DateFrom = date.AddDays(1), DateTo = null }), Is.False);
        Assert.That(Match(request with { Status = "approved" }), Is.False);
        Assert.That(Match(request with { Search = "unmatched" }), Is.False);
        Assert.That(Match(request with { Search = "علي", ReceiptPartySearch = null }), Is.True);
        Assert.That(Match(request with { Search = "محمد", ReceiptPartySearch = null }), Is.True);
        Assert.That(Match(request with { ReceiptAllocationStatus = "not-applicable" }), Is.True);
    }

    [Test]
    public void NotApplicable_ExcludesCustomerAndMixedReceipts()
    {
        var date = new DateOnly(2026, 11, 30);
        var currency = Guid.NewGuid();
        var factory = new ReceiptVoucherPageSpecification();
        var match = factory.CreatePageSpecification(new PageRequest { ReceiptAllocationStatus = "not-applicable" }).Criteria!.Compile();
        foreach (var party in new[] { SettlementPartyType.Supplier, SettlementPartyType.Employee, SettlementPartyType.Other, SettlementPartyType.Customer })
        {
            var voucher = ReceiptVoucher.CreateSettlementDocument(Guid.NewGuid(), "RV-TEST", date, currency, "YER", 2, 150m, "test");
            voucher.AddLine(Line(voucher, 1, "طرف", "YER", PaymentMethod.Cash, party));
            Assert.That(match(voucher), Is.EqualTo(party != SettlementPartyType.Customer));
            if (party != SettlementPartyType.Customer)
            {
                voucher.AddLine(Line(voucher, 2, "عميل", "YER", PaymentMethod.Cash, SettlementPartyType.Customer));
                Assert.That(match(voucher), Is.False);
            }
        }
    }

    private static ReceiptVoucherLine Line(ReceiptVoucher voucher, int n, string party, string code, PaymentMethod method, SettlementPartyType partyType = SettlementPartyType.Other) =>
        ReceiptVoucherLine.CreateSettlement(Guid.NewGuid(), voucher.Id, n, partyType,
            partyType == SettlementPartyType.Customer ? Guid.NewGuid() : null,
            partyType == SettlementPartyType.Supplier ? Guid.NewGuid() : null,
            partyType == SettlementPartyType.Employee ? Guid.NewGuid() : null, party, Guid.NewGuid(), method,
            method == PaymentMethod.Cash ? Guid.NewGuid() : null,
            method == PaymentMethod.BankTransfer ? Guid.NewGuid() : null,
            Guid.NewGuid(), Guid.NewGuid(), code, code, 2, 150m, 1m, voucher.VoucherDate,
            ExchangeRateType.Accounting, ExchangeRateSource.System, 150m, null, null, null, null, null);
}
