using Application.MainBoundedContext.DTO.HumanResourcesModule;
using Application.MainBoundedContext.HumanResourcesModule.Services;
using Application.MainBoundedContext.AdministrationModule.Services;
using Infrastructure.Crosscutting.Framework.Utils;
using System;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Net;
using System.Web.Http;
using WebApplication1.ApiErrors;
using WebApplication1.Helpers;
using WebApplication1.Areas.Identity.Services;

namespace WebApplication1.Areas.HRPortal.Controllers
{
    [Authorize, RoutePrefix("api/hr-portal")]
    public sealed class PortalLeaveController : ApiController
    {
        private readonly ILeaveApplicationAppService _leave;
        private readonly INavigationItemInRoleAppService _permissions;
        private readonly UserManagerService _users;

        public PortalLeaveController(ILeaveApplicationAppService leave, INavigationItemInRoleAppService permissions, UserManagerService users)
        {
            _leave = leave ?? throw new ArgumentNullException(nameof(leave));
            _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
            _users = users ?? throw new ArgumentNullException(nameof(users));
        }

        [HttpGet, Route("me/leave-types")]
        public IHttpActionResult Types() => Execute(header => _leave.FindOwnLeaveTypes(header).Select(x => new {
            x.Id, x.Description, x.Entitlement, x.IsAccrued, x.UnitType, x.UnitTypeDescription, x.ExcludeHolidays, x.ExcludeWeekends
        }).ToList());

        [HttpGet, Route("me/leave-applications")]
        public IHttpActionResult List(int pageIndex = 0, int pageSize = 20) => Execute(header => Page(_leave.FindOwnLeaveApplications(pageIndex, pageSize, header)));

        [HttpGet, Route("me/leave-applications/{id:guid}")]
        public IHttpActionResult Get(Guid id) => Execute(header => View(Required(_leave.FindOwnLeaveApplication(id, header))));

        [HttpGet, Route("me/leave-balances")]
        public IHttpActionResult Balances(Guid leaveTypeId, DateTime asAt, int pageIndex = 0) => Execute(header => _leave.GetOwnLeaveStatistics(leaveTypeId, asAt, pageIndex, header));

        [HttpGet, Route("me/leave-preview")]
        public IHttpActionResult Preview(Guid leaveTypeId, DateTime start, DateTime end, Guid? excludedId = null) => Execute(header => _leave.PreviewOwnLeave(leaveTypeId, start, end, excludedId, header));

        [HttpPost, Route("me/leave-applications")]
        public IHttpActionResult Create(PortalLeaveRequest request) => Execute(header => {
            var payload = Payload(request);
            // Resolve identity and validate access before checking approval availability.
            _leave.FindOwnLeaveTypes(header);
            EnsureApprover(header);
            var saved = Required(_leave.AddOwnLeaveApplication(payload, header));
            Notify(saved, header);
            return View(Required(_leave.FindOwnLeaveApplication(saved.Id, header)));
        });

        [HttpPut, Route("me/leave-applications/{id:guid}")]
        public IHttpActionResult Update(Guid id, PortalLeaveRequest request) => Execute(header => {
            var payload = Payload(request); payload.Id = id;
            Required(_leave.FindOwnLeaveApplication(id, header));
            EnsureApprover(header);
            if (!_leave.UpdateOwnLeaveApplication(payload, header)) throw Missing();
            Notify(Required(_leave.FindOwnLeaveApplication(id, header)), header);
            return View(Required(_leave.FindOwnLeaveApplication(id, header)));
        });

        [HttpPost, Route("me/leave-applications/{id:guid}/withdraw")]
        public IHttpActionResult Withdraw(Guid id) => Execute(header => {
            if (!_leave.WithdrawOwnLeaveApplication(id, header)) throw Missing();
            return View(Required(_leave.FindOwnLeaveApplication(id, header)));
        });

        [HttpPost, Route("me/leave-applications/{id:guid}/retry-notification")]
        public IHttpActionResult RetryNotification(Guid id) => Execute(header => {
            var saved = Required(_leave.FindOwnLeaveApplication(id, header));
            if (saved.Status != (byte)LeaveApplicationStatus.Pending)
                throw new LeaveValidationException("Only pending application notifications can be retried here.");
            Notify(saved, header);
            return View(Required(_leave.FindOwnLeaveApplication(id, header)));
        });

        // HR-wide scope, matching existing ERP permissions. These are not manager-team endpoints.
        [HttpGet, Route("processing/leave-applications")]
        public IHttpActionResult Processing(int status = (int)LeaveApplicationStatus.Pending, int pageIndex = 0, int pageSize = 20)
            => Execute(header => Page(_leave.FindPortalProcessingApplications(status, pageIndex, pageSize, header)));

        [HttpGet, Route("processing/leave-applications/{id:guid}")]
        public IHttpActionResult Review(Guid id) => Execute(header => {
            var saved = Required(_leave.FindPortalProcessingApplication(id, header));
            return new { Application = View(saved), Preview = _leave.PreviewLeave(saved.EmployeeId, saved.LeaveTypeId,
                saved.DurationStartDate, saved.DurationEndDate, saved.Id, header) };
        });

        [HttpPost, Route("processing/leave-applications/{id:guid}/authorize")]
        public IHttpActionResult Authorize(Guid id, PortalLeaveDecision request) => Execute(header => {
            if (request == null || (request.Decision != "approve" && request.Decision != "reject"))
                throw new LeaveValidationException("Decision must be 'approve' or 'reject'.");
            RequirePermission(22017, header);
            var saved = Required(_leave.FindPortalProcessingApplication(id, header));
            saved.Status = (byte)(request.Decision == "approve" ? LeaveApplicationStatus.Approved : LeaveApplicationStatus.Rejected);
            saved.AuthorizationRemarks = request.Remarks;
            if (!_leave.AuthorizeLeaveApplication(saved, header)) throw Missing();
            return View(Required(_leave.FindLeaveApplication(id, header)));
        });

        [HttpPost, Route("processing/leave-applications/{id:guid}/recall")]
        public IHttpActionResult Recall(Guid id, PortalLeaveRecall request) => Execute(header => {
            if (request == null || !request.EffectiveReturnDate.HasValue) throw new LeaveValidationException("An effective return date is required.");
            RequirePermission(22018, header);
            var saved = Required(_leave.FindPortalProcessingApplication(id, header));
            saved.EffectiveReturnDate = request.EffectiveReturnDate; saved.RecallRemarks = request.Remarks;
            if (!_leave.RecallLeaveApplication(saved, header)) throw Missing();
            return View(Required(_leave.FindLeaveApplication(id, header)));
        });

        private IHttpActionResult Execute(Func<ServiceHeader, object> operation)
        {
            if (!ModelState.IsValid) return ResponseMessage(ApiErrorResponses.Create(Request, HttpStatusCode.BadRequest, "VALIDATION_FAILED", "Check the request fields."));
            try { return Ok(new { success = true, message = "Request completed.", data = operation(Utils.CreateServiceHeader()) }); }
            catch (UnauthorizedAccessException ex) { return ResponseMessage(ApiErrorResponses.Create(Request, HttpStatusCode.Forbidden, "HR_PORTAL_ACCESS_DENIED", ex.Message)); }
            catch (LeaveValidationException ex) { return ResponseMessage(ApiErrorResponses.Create(Request, HttpStatusCode.BadRequest, "LEAVE_VALIDATION_FAILED", ex.Message)); }
        }

        private void RequirePermission(int code, ServiceHeader header)
        {
            var roles = _permissions.GetRolesForNavigationItemCode(code, header) ?? new string[0];
            if (!(header.ApplicationUserRoles ?? new System.Collections.Generic.List<string>())
                .Any(x => roles.Any(y => string.Equals(x, y, StringComparison.OrdinalIgnoreCase))))
                throw new UnauthorizedAccessException("Your role is not authorized for this leave operation.");
        }

        private void EnsureApprover(ServiceHeader header)
        {
            var roles = _permissions.GetRolesForNavigationItemCode(22017, header) ?? new string[0];
            if (!_users.HasActiveEmployeeUserInAnyRole(roles, header, header.ApplicationUserEmployeeId))
                throw new LeaveValidationException("No other active employee user is authorized to approve leave. Contact HR.");
        }

        private void Notify(LeaveApplicationDTO application, ServiceHeader header)
        {
            if (!application.NotificationPending) return;
            try {
                var roles = _permissions.GetRolesForNavigationItemCode(22017, header) ?? new string[0];
                if (_users.NotifyActiveLeaveApprovers(roles, application, header) > 0) _leave.MarkOwnLeaveNotificationQueued(application.Id, header);
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceError("Portal leave {0} saved; notification remains pending: {1}", application.Id, ex); }
        }

        private static LeaveApplicationDTO Payload(PortalLeaveRequest request)
        {
            if (request == null) throw new LeaveValidationException("Leave application details are required.");
            return new LeaveApplicationDTO { LeaveTypeId = request.LeaveTypeId, DurationStartDate = request.Start,
                DurationEndDate = request.End, Reason = request.Reason };
        }

        private static LeaveApplicationDTO Required(LeaveApplicationDTO application) { if (application == null) throw Missing(); return application; }
        private static ResourceNotFoundException Missing() => new ResourceNotFoundException("Leave application not found.");

        private static object Page(Application.MainBoundedContext.DTO.PageCollectionInfo<LeaveApplicationDTO> page)
        {
            return new { page.PageIndex, page.PageSize, TotalCount = page.ItemsCount,
                TotalPages = (int)Math.Ceiling((double)page.ItemsCount / page.PageSize),
                PageCollection = page.PageCollection.Select(View).ToList() };
        }

        private static object View(LeaveApplicationDTO x) => new {
            x.Id, x.EmployeeId, EmployeeName = x.EmployeeCustomerFullName, x.LeaveTypeId, x.LeaveTypeDescription,
            Start = x.DurationStartDate, End = x.DurationEndDate, x.Reason, x.Status, x.StatusDescription,
            BalanceSnapshot = x.Balance, x.CreatedDate, x.AuthorizationRemarks, x.AuthorizedDate,
            x.RecallRemarks, x.RecalledDate, x.EffectiveReturnDate, x.NotificationPending
        };
    }

    public sealed class PortalLeaveRequest
    {
        public Guid LeaveTypeId { get; set; }
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        [Required, StringLength(256)] public string Reason { get; set; }
    }
    public sealed class PortalLeaveDecision
    {
        [Required] public string Decision { get; set; }
        [StringLength(256)] public string Remarks { get; set; }
    }
    public sealed class PortalLeaveRecall
    {
        public DateTime? EffectiveReturnDate { get; set; }
        [StringLength(256)] public string Remarks { get; set; }
    }
}
