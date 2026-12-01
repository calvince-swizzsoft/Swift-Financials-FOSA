using System;
using System.Linq;
using Domain.MainBoundedContext.AccountsModule.Aggregates.CustomerAccountAgg;
using Domain.MainBoundedContext.AccountsModule.Aggregates.JournalEntryAgg;
using Domain.MainBoundedContext.AccountsModule.Aggregates.SavingsProductAgg;
using Domain.MainBoundedContext.AccountsModule.Aggregates.SavingsProductExemptionAgg;
using Domain.MainBoundedContext.AccountsModule.Aggregates.SystemGeneralLedgerAccountMappingAgg;
using Domain.MainBoundedContext.RegistryModule.Aggregates.CustomerAgg;
using Infrastructure.Crosscutting.Framework.Utils;
using Infrastructure.Data.MainBoundedContext.UnitOfWork;

namespace SwiftFinancials.TransportApi
{
    internal static class TransportLedger
    {
        internal static bool IsActive(Customer member) => member.RecordStatus == (byte)RecordStatus.Approved;

        internal static bool IsActive(CustomerAccount account) =>
            account.RecordStatus == (byte)RecordStatus.Approved && account.Status == (byte)CustomerAccountStatus.Normal;

        internal static bool IsFeeCollectionProduct(SavingsProduct product) =>
            product.MaximumAllowedWithdrawal == 0m &&
            product.ChartOfAccount.AccountType == (short)ChartOfAccountType.Income;

        internal static string AccountNumber(Customer member, CustomerAccount account) =>
            string.Format("{0:D3}-{1:D7}-{2:D3}-{3:D3}", account.Branch.Code, member.SerialNumber,
                account.CustomerAccountType.ProductCode, account.CustomerAccountType.TargetProductCode);

        internal static decimal Spendable(BoundedContextUnitOfWork db, CustomerAccount account, SavingsProduct product)
        {
            var minimum = db.Set<SavingsProductExemption>()
                .Where(item => item.SavingsProductId == product.Id && item.BranchId == account.BranchId)
                .Select(item => (decimal?)item.MinimumBalance).FirstOrDefault() ?? product.MinimumBalance;
            var signedBalance = db.Set<JournalEntry>()
                .Where(entry => entry.CustomerAccountId == account.Id && entry.ChartOfAccountId == product.ChartOfAccountId)
                .Sum(entry => (decimal?)entry.Amount) ?? 0m;
            return -signedBalance - minimum;
        }

        internal static Guid ResolveGl(BoundedContextUnitOfWork db, string code)
        {
            SystemGeneralLedgerAccountCode value;
            if (!Enum.TryParse(code, false, out value) || value.ToString() != code ||
                (int)value < (int)SystemGeneralLedgerAccountCode.TransportMobileMoneyClearing ||
                (int)value > (int)SystemGeneralLedgerAccountCode.VehicleOnboardingIncome)
                throw TransportError.Reject("unknown_gl_code");

            var mappings = db.Set<SystemGeneralLedgerAccountMapping>()
                .Where(item => item.SystemGeneralLedgerAccountCode == (int)value)
                .Select(item => item.ChartOfAccountId).Distinct().Take(2).ToList();
            if (mappings.Count != 1 || mappings[0] == Guid.Empty)
                throw TransportError.Reject("unmapped_gl_code");
            return mappings[0];
        }
    }
}
