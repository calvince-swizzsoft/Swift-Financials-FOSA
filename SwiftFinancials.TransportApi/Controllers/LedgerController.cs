using System;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Http;
using Domain.MainBoundedContext.AccountsModule.Aggregates.CustomerAccountAgg;
using Domain.MainBoundedContext.AccountsModule.Aggregates.JournalAgg;
using Domain.MainBoundedContext.AccountsModule.Aggregates.JournalEntryAgg;
using Domain.MainBoundedContext.AccountsModule.Aggregates.PostingPeriodAgg;
using Domain.MainBoundedContext.AccountsModule.Aggregates.SavingsProductAgg;
using Domain.MainBoundedContext.AdministrationModule.Aggregates.BranchAgg;
using Infrastructure.Crosscutting.Framework.Utils;
using Infrastructure.Data.MainBoundedContext.UnitOfWork;
using Newtonsoft.Json;

namespace SwiftFinancials.TransportApi.Controllers
{
    [RoutePrefix("api/transport/v1")]
    public sealed class LedgerController : ApiController
    {
        private const string Holding = "TransportRevenueHolding";
        private const string Onboarding = "VehicleOnboardingIncome";
        private const string ReferencePrefix = "TRANSPORT:";

        [HttpGet, Route("gl-accounts/{code}/balance")]
        public async Task<IHttpActionResult> Balance(string code)
        {
            using (var db = TransportDatabase.Open())
            {
                var accountId = TransportLedger.ResolveGl(db, code);
                var asOf = DateTimeOffset.UtcNow;
                var cutoff = asOf.LocalDateTime;
                var balance = await db.Set<JournalEntry>().Where(entry =>
                    entry.ChartOfAccountId == accountId && entry.Journal.CreatedDate < cutoff)
                    .SumAsync(entry => (decimal?)entry.Amount) ?? 0m;
                return Ok(new { code, balance, asOf });
            }
        }

        [HttpGet, Route("postings/{externalReference}")]
        public async Task<IHttpActionResult> GetPosting(string externalReference)
        {
            if (!ValidReference(externalReference))
                return BadRequest("Invalid external reference.");
            using (var db = TransportDatabase.Open())
            {
                var journal = await Find(db, externalReference);
                return journal == null || journal.Reference != ReferencePrefix + externalReference
                    ? (IHttpActionResult)NotFound()
                    : Ok(Receipt(journal));
            }
        }

        [HttpPost, Route("postings")]
        public async Task<IHttpActionResult> Post(Posting request)
        {
            if (request == null || !ModelState.IsValid || !ValidReference(request.ExternalReference) ||
                !ValidSide(request.Debit) || !ValidSide(request.Credit) ||
                string.IsNullOrWhiteSpace(request.Description) || request.Description.Length > 200)
                return BadRequest("A reference, description, and two valid posting sides are required.");
            if (request.Amount <= 0m || request.Amount > 9999999999999999.99m ||
                decimal.Round(request.Amount, 2) != request.Amount)
                throw TransportError.Reject("invalid_amount");

            SystemTransactionCode code;
            if (!Enum.TryParse(request.TransactionCode, false, out code) || code.ToString() != request.TransactionCode ||
                code < SystemTransactionCode.VehicleOnboardingFee || code > SystemTransactionCode.TransportRefund)
                throw TransportError.Reject("invalid_transaction_code");

            var fingerprint = Fingerprint(request);
            using (var db = TransportDatabase.Open())
            using (var transaction = db.Database.BeginTransaction(IsolationLevel.Serializable))
            {
                var reference = request.ExternalReference;
                var lockResult = await db.Database.SqlQuery<int>(
                    "DECLARE @result int; EXEC @result = sys.sp_getapplock @Resource, 'Exclusive', 'Transaction', 5000; SELECT @result;",
                    new SqlParameter("@Resource", ReferencePrefix + reference.ToUpperInvariant())).SingleAsync();
                if (lockResult < 0)
                    throw new TransportError(HttpStatusCode.ServiceUnavailable, "posting_busy");

                var previous = await Find(db, reference);
                if (previous != null)
                {
                    if (!string.Equals(previous.Reference, ReferencePrefix + reference, StringComparison.Ordinal) ||
                        !string.Equals(previous.SecondaryDescription, fingerprint, StringComparison.Ordinal))
                        throw new TransportError(HttpStatusCode.Conflict, "reference_conflict");
                    transaction.Commit();
                    return Ok(Receipt(previous));
                }

                ValidateFlow(request, code);
                var debit = Resolve(db, request.Debit, request.Amount);
                var credit = Resolve(db, request.Credit, null);
                if (debit.ChartId == credit.ChartId)
                    throw TransportError.Reject("identical_gl_mapping");
                if (code == SystemTransactionCode.TransportRefund)
                    await VerifyRefund(db, request, debit, credit);

                Guid branchId;
                if (!Guid.TryParse(TransportAuthenticationHandler.Setting("TransportBranchId"), out branchId) ||
                    db.Set<Branch>().Find(branchId) == null)
                    throw new TransportError(HttpStatusCode.ServiceUnavailable, "branch_unavailable");

                var periods = await db.Set<PostingPeriod>().Where(period => period.IsActive && !period.IsClosed && !period.IsLocked)
                    .Take(2).ToListAsync();
                if (periods.Count != 1)
                    throw new TransportError(HttpStatusCode.ServiceUnavailable, "posting_period_unavailable");

                var header = new ServiceHeader
                {
                    ApplicationUserName = "TRANSPORT",
                    ApplicationDomainName = "SwiftFin_Dev",
                    EnvironmentUserName = "TRANSPORT",
                    EnvironmentMachineName = Environment.MachineName
                };
                var journal = JournalFactory.CreateJournal(null, periods[0].Id, branchId, null, request.Amount,
                    request.Description, fingerprint, ReferencePrefix + reference, (int)SystemPermissionType.GeneralLedgerAudit,
                    (int)code, null, header);
                journal.Reference = ReferencePrefix + reference;
                journal.PrimaryDescription = request.Description;
                journal.SecondaryDescription = fingerprint;
                AddEntry(journal, debit, credit, request.Amount, header);
                AddEntry(journal, credit, debit, -request.Amount, header);
                db.Set<Journal>().Add(journal);
                await db.SaveChangesAsync();
                var persisted = await Find(db, reference);
                transaction.Commit();
                return Ok(Receipt(persisted));
            }
        }

        private static Task<Journal> Find(BoundedContextUnitOfWork db, string reference)
        {
            var storedReference = ReferencePrefix + reference;
            return db.Set<Journal>().AsNoTracking().SingleOrDefaultAsync(journal => journal.Reference == storedReference &&
                journal.TransactionCode >= (short)SystemTransactionCode.VehicleOnboardingFee &&
                journal.TransactionCode <= (short)SystemTransactionCode.TransportRefund);
        }

        private static object Receipt(Journal journal) => new
        {
            externalReference = journal.Reference.Substring(ReferencePrefix.Length),
            journalId = journal.Id,
            postedAt = new DateTimeOffset(journal.CreatedDate).ToUniversalTime()
        };

        private static bool ValidReference(string reference) =>
            reference != null && Regex.IsMatch(reference, @"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,119}\z");

        private static bool ValidSide(Side side) => side != null &&
            (side.Gl != null
                ? !string.IsNullOrWhiteSpace(side.Gl) && !side.CustomerId.HasValue && !side.AccountId.HasValue
                : side.CustomerId.HasValue && side.CustomerId.Value != Guid.Empty &&
                  side.AccountId.HasValue && side.AccountId.Value != Guid.Empty);

        private static string Fingerprint(Posting posting)
        {
            var canonical = JsonConvert.SerializeObject(new
            {
                amount = posting.Amount.ToString("0.00", CultureInfo.InvariantCulture),
                debit = new { posting.Debit.Gl, posting.Debit.CustomerId, posting.Debit.AccountId },
                credit = new { posting.Credit.Gl, posting.Credit.CustomerId, posting.Credit.AccountId },
                posting.TransactionCode,
                posting.Description
            });
            using (var sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(canonical)));
        }

        private static void ValidateFlow(Posting request, SystemTransactionCode code)
        {
            var debit = request.Debit.Gl;
            var credit = request.Credit.Gl;
            var clearing = debit == "TransportCashClearing" || debit == "TransportMobileMoneyClearing";
            var commission = new[] { "FareCommissionIncome", "ParcelCommissionIncome", "ParcelInsuranceIncome" };
            bool valid;
            switch (code)
            {
                case SystemTransactionCode.PassengerFare:
                case SystemTransactionCode.ParcelCharge:
                    valid = clearing && credit == Holding;
                    break;
                case SystemTransactionCode.VehicleOnboardingFee:
                    valid = (clearing || request.Debit.AccountId.HasValue) && credit == Onboarding;
                    break;
                case SystemTransactionCode.TransportCommission:
                    valid = (debit == Holding && commission.Contains(credit)) || (credit == Holding && commission.Contains(debit));
                    break;
                case SystemTransactionCode.OwnerSettlement:
                    valid = debit == Holding && request.Credit.AccountId.HasValue;
                    break;
                default:
                    valid = request.ExternalReference.EndsWith("-RF", StringComparison.Ordinal);
                    break;
            }
            if (!valid)
                throw TransportError.Reject("invalid_posting_sides");
        }

        private static ResolvedSide Resolve(BoundedContextUnitOfWork db, Side side, decimal? debitAmount)
        {
            if (side.Gl != null)
                return new ResolvedSide { ChartId = TransportLedger.ResolveGl(db, side.Gl) };

            var account = db.Set<CustomerAccount>().Include(item => item.Customer)
                .SingleOrDefault(item => item.Id == side.AccountId.Value && item.CustomerId == side.CustomerId.Value);
            if (account == null || !TransportLedger.IsActive(account) || !TransportLedger.IsActive(account.Customer) ||
                account.CustomerAccountType.ProductCode != (byte)ProductCode.Savings)
                throw TransportError.Reject("account_ineligible");
            var product = db.Set<SavingsProduct>().Find(account.CustomerAccountType.TargetProductId);
            if (account.Customer.IsLocked || product?.IsLocked == true)
                throw TransportError.Reject("account_locked");
            if (product == null || TransportLedger.IsFeeCollectionProduct(product))
                throw TransportError.Reject("account_ineligible");
            if (debitAmount.HasValue && TransportLedger.Spendable(db, account, product) < debitAmount.Value)
                throw TransportError.Reject("insufficient_funds");
            return new ResolvedSide { AccountId = account.Id, ChartId = product.ChartOfAccountId };
        }

        private static async Task VerifyRefund(BoundedContextUnitOfWork db, Posting request, ResolvedSide debit, ResolvedSide credit)
        {
            var originalReference = request.ExternalReference.Substring(0, request.ExternalReference.Length - 3);
            var original = await Find(db, originalReference);
            if (original == null || original.Reference != ReferencePrefix + originalReference ||
                original.TotalValue != request.Amount ||
                (original.TransactionCode != (short)SystemTransactionCode.PassengerFare &&
                 original.TransactionCode != (short)SystemTransactionCode.ParcelCharge &&
                 original.TransactionCode != (short)SystemTransactionCode.VehicleOnboardingFee))
                throw TransportError.Reject("invalid_refund");

            var entries = await db.Set<JournalEntry>().Where(item => item.JournalId == original.Id).ToListAsync();
            if (entries.Count != 2 ||
                !entries.Any(item => item.ChartOfAccountId == debit.ChartId && item.CustomerAccountId == debit.AccountId && item.Amount == -request.Amount) ||
                !entries.Any(item => item.ChartOfAccountId == credit.ChartId && item.CustomerAccountId == credit.AccountId && item.Amount == request.Amount))
                throw TransportError.Reject("invalid_refund");
        }

        private static void AddEntry(Journal journal, ResolvedSide side, ResolvedSide contra, decimal amount, ServiceHeader header)
        {
            if (side.AccountId.HasValue)
                journal.PostSingleEntry(side.ChartId, contra.ChartId, side.AccountId.Value, amount, header);
            else
                journal.PostSingleEntry(side.ChartId, contra.ChartId, amount, header);
        }

        private sealed class ResolvedSide
        {
            internal Guid ChartId { get; set; }
            internal Guid? AccountId { get; set; }
        }

        public sealed class Posting
        {
            public string ExternalReference { get; set; }
            public decimal Amount { get; set; }
            public Side Debit { get; set; }
            public Side Credit { get; set; }
            public string TransactionCode { get; set; }
            public string Description { get; set; }
        }

        public sealed class Side
        {
            public string Gl { get; set; }
            public Guid? CustomerId { get; set; }
            public Guid? AccountId { get; set; }
        }
    }
}
