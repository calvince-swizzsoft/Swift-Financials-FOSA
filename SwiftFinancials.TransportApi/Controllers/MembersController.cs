using System;
using System.Data.Entity;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Http;
using Domain.MainBoundedContext.AccountsModule.Aggregates.CustomerAccountAgg;
using Domain.MainBoundedContext.AccountsModule.Aggregates.InvestmentProductAgg;
using Domain.MainBoundedContext.AccountsModule.Aggregates.LoanProductAgg;
using Domain.MainBoundedContext.AccountsModule.Aggregates.SavingsProductAgg;
using Domain.MainBoundedContext.RegistryModule.Aggregates.CustomerAgg;
using Infrastructure.Crosscutting.Framework.Utils;

namespace SwiftFinancials.TransportApi.Controllers
{
    [RoutePrefix("api/transport/v1/members")]
    public sealed class MembersController : ApiController
    {
        [HttpGet, Route("")]
        public async Task<IHttpActionResult> Search(string q = null, string by = null)
        {
            var text = q?.Trim();
            if (string.IsNullOrWhiteSpace(text) || text.Length > 128)
                return BadRequest("A search term of 1 to 128 characters is required.");
            if (by != "memberNo" && by != "idNo" && by != "name" && by != "phone")
                return BadRequest("Search by memberNo, idNo, name or phone.");
            var number = by == "phone" ? NormalizePhone(text) : null;
            if (by == "phone" && number == null)
                return BadRequest("A Kenyan mobile number is required.");

            using (var db = TransportDatabase.Open())
            {
                IQueryable<Customer> members = db.Set<Customer>().AsNoTracking();
                switch (by)
                {
                    case "memberNo":
                        members = members.Where(member => member.Reference2 == text);
                        break;
                    case "idNo":
                        members = members.Where(member => member.Individual.IdentityCardNumber == text);
                        break;
                    case "name":
                        members = members.Where(member =>
                            ((member.Individual.FirstName ?? "") + " " + (member.Individual.LastName ?? "")).Contains(text) ||
                            member.NonIndividual.Description.Contains(text));
                        break;
                    case "phone":
                        var local = "0" + number.Substring(3);
                        var international = "+" + number;
                        var shortNumber = number.Substring(3);
                        members = from member in members
                                  let phone = member.Address.MobileLine.Replace(" ", "").Replace("-", "").Replace("(", "").Replace(")", "")
                                  where phone == number || phone == local || phone == international || phone == shortNumber
                                  select member;
                        break;
                }

                return Ok((await members.OrderBy(member => member.Id).Take(100).ToListAsync()).Select(Member));
            }
        }

        [HttpGet, Route("{customerId:guid}")]
        public async Task<IHttpActionResult> Get(Guid customerId)
        {
            using (var db = TransportDatabase.Open())
            {
                var member = await db.Set<Customer>().AsNoTracking().SingleOrDefaultAsync(item => item.Id == customerId);
                return member == null ? (IHttpActionResult)NotFound() : Ok(Member(member));
            }
        }

        [HttpGet, Route("{customerId:guid}/accounts")]
        public async Task<IHttpActionResult> Accounts(Guid customerId)
        {
            using (var db = TransportDatabase.Open())
            {
                var member = await db.Set<Customer>().AsNoTracking().SingleOrDefaultAsync(item => item.Id == customerId);
                if (member == null)
                    return NotFound();

                var accounts = await db.Set<CustomerAccount>().AsNoTracking()
                    .Where(account => account.CustomerId == customerId).OrderBy(account => account.Id).ToListAsync();
                var result = accounts.Select(account =>
                {
                    var productId = account.CustomerAccountType.TargetProductId;
                    var kind = (ProductCode)account.CustomerAccountType.ProductCode;
                    var savings = kind == ProductCode.Savings ? db.Set<SavingsProduct>().Find(productId) : null;
                    var feeCollection = savings != null && TransportLedger.IsFeeCollectionProduct(savings);
                    if (feeCollection)
                        kind = default;
                    var productName = savings?.Description;
                    if (kind == ProductCode.Loan)
                        productName = db.Set<LoanProduct>().Find(productId)?.Description;
                    if (kind == ProductCode.Investment)
                        productName = db.Set<InvestmentProduct>().Find(productId)?.Description;

                    return new
                    {
                        accountId = account.Id,
                        accountNumber = TransportLedger.AccountNumber(member, account),
                        productName,
                        kind = Enum.IsDefined(typeof(ProductCode), kind) ? kind.ToString() : "Other",
                        isActive = TransportLedger.IsActive(member) && TransportLedger.IsActive(account),
                        isLocked = member.IsLocked || (savings?.IsLocked ?? false),
                        availableBalance = savings == null || feeCollection ? 0m : Math.Max(0m, TransportLedger.Spendable(db, account, savings))
                    };
                }).ToArray();
                return Ok(result);
            }
        }

        [HttpGet, Route("changes")]
        public async Task<IHttpActionResult> Changes(string since = null, string cursor = null)
        {
            const int pageSize = 200;
            DateTimeOffset start;
            long ticks;
            if (cursor != null)
            {
                if (since != null || !long.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out ticks) ||
                    ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
                    return BadRequest("Invalid continuation cursor.");
                start = new DateTimeOffset(ticks, TimeSpan.Zero);
            }
            else if (!DateTimeOffset.TryParse(since, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out start))
                return BadRequest("An ISO 8601 since timestamp is required.");

            var lower = start.LocalDateTime;
            var upper = DateTime.Now.AddSeconds(-5);
            using (var db = TransportDatabase.Open())
            {
                var query = db.Set<Customer>().AsNoTracking()
                    .Where(member => (member.ModifiedDate ?? member.CreatedDate) > lower &&
                                     (member.ModifiedDate ?? member.CreatedDate) <= upper);
                var page = await query.OrderBy(member => member.ModifiedDate ?? member.CreatedDate)
                    .ThenBy(member => member.Id).Take(pageSize + 1).ToListAsync();
                var checkpoint = lower > upper ? lower : upper;
                if (page.Count > pageSize)
                {
                    checkpoint = page[pageSize - 1].ModifiedDate ?? page[pageSize - 1].CreatedDate;
                    page = await query.Where(member => (member.ModifiedDate ?? member.CreatedDate) <= checkpoint)
                        .OrderBy(member => member.ModifiedDate ?? member.CreatedDate).ThenBy(member => member.Id).ToListAsync();
                }

                var response = Request.CreateResponse(HttpStatusCode.OK, page.Select(Member).ToArray());
                response.Headers.Add("X-Next-Cursor", checkpoint.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));
                return ResponseMessage(response);
            }
        }

        private static object Member(Customer member) => new
        {
            customerId = member.Id,
            membershipNo = member.Reference2,
            fullName = member.Type == (byte)CustomerType.Individual
                ? (member.Individual.FirstName + " " + member.Individual.LastName).Trim()
                : member.NonIndividual.Description,
            phone = NormalizePhone(member.Address.MobileLine),
            nationalId = member.Individual.IdentityCardNumber,
            isActive = TransportLedger.IsActive(member),
            isLocked = member.IsLocked
        };

        private static string NormalizePhone(string value)
        {
            var number = Regex.Replace(value ?? "", @"[\s()+-]", "");
            if (Regex.IsMatch(number, @"^0[17][0-9]{8}$"))
                number = "254" + number.Substring(1);
            else if (Regex.IsMatch(number, @"^[17][0-9]{8}$"))
                number = "254" + number;
            return Regex.IsMatch(number, @"^254[17][0-9]{8}$") ? number : null;
        }
    }
}
