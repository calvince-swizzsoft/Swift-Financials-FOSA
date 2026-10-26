using Application.MainBoundedContext.DTO.HumanResourcesModule;
using Application.MainBoundedContext.HumanResourcesModule.Services;
using System;
using System.Linq;
using System.Net;
using System.Web.Http;
using WebApplication1.ApiErrors;
using WebApplication1.Helpers;

namespace WebApplication1.Areas.HRPortal.Controllers
{
    [Authorize, RoutePrefix("api/hr-portal/me/payslips")]
    public sealed class PortalPaySlipsController : ApiController
    {
        private readonly IPaySlipAppService _payslips;
        public PortalPaySlipsController(IPaySlipAppService payslips)
        {
            _payslips = payslips ?? throw new ArgumentNullException(nameof(payslips));
        }

        [HttpGet, Route("")]
        public IHttpActionResult Index(int pageIndex = 0, int pageSize = 20)
        {
            if (pageIndex < 0 || pageSize < 1 || pageSize > 100)
                return Failure(HttpStatusCode.BadRequest, "VALIDATION_FAILED", "Use pageIndex >= 0 and pageSize between 1 and 100.");
            return Execute(() => {
                var page = _payslips.FindOwnPostedPaySlips(pageIndex, pageSize, Utils.CreateServiceHeader());
                return Success(new { PageIndex = pageIndex, PageSize = pageSize, TotalCount = page.ItemsCount,
                    TotalPages = (int)Math.Ceiling((double)page.ItemsCount / pageSize),
                    PageCollection = page.PageCollection.Select(View).ToList() });
            });
        }

        [HttpGet, Route("{id:guid}")]
        public IHttpActionResult Get(Guid id) => Execute(() => {
            var payslip = _payslips.FindOwnPostedPaySlip(id, Utils.CreateServiceHeader());
            return payslip == null ? Missing() : Success(View(payslip));
        });

        [HttpGet, Route("{id:guid}/entries")]
        public IHttpActionResult Entries(Guid id) => Execute(() => {
            var entries = _payslips.FindOwnPostedPaySlipEntries(id, Utils.CreateServiceHeader());
            return entries == null ? Missing() : Success(entries.Select(x => new {
                x.Id, x.PaySlipId, x.Description, x.SalaryHeadType, x.SalaryHeadTypeDescription,
                x.SalaryHeadCategory, x.SalaryHeadCategoryDescription, x.Principal, x.Interest
            }).ToList());
        });

        private IHttpActionResult Execute(Func<IHttpActionResult> action)
        {
            try { return action(); }
            catch (UnauthorizedAccessException ex)
            {
                return Failure(HttpStatusCode.Forbidden, "HR_PORTAL_ACCESS_DENIED", ex.Message);
            }
        }
        private IHttpActionResult Success(object data) => Ok(new { success = true, message = "Payslip data retrieved.", data });
        private IHttpActionResult Missing() => Failure(HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND", "Payslip not found.");
        private IHttpActionResult Failure(HttpStatusCode status, string code, string message)
            => ResponseMessage(ApiErrorResponses.Create(Request, status, code, message));
        private static object View(PaySlipDTO x) => new {
            x.Id, x.SalaryPeriodId, x.SalaryPeriodPostingPeriodDescription,
            x.SalaryPeriodMonth, x.SalaryPeriodMonthDescription, x.Status, x.StatusDescription, x.NetPay, x.CreatedDate
        };
    }
}
