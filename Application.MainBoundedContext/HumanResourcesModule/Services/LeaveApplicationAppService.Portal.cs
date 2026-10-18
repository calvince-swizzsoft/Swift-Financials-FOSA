using Application.MainBoundedContext.DTO;
using Application.MainBoundedContext.DTO.HumanResourcesModule;
using Domain.MainBoundedContext.HumanResourcesModule.Aggregates.LeaveApplicationAgg;
using Infrastructure.Crosscutting.Framework.Utils;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Application.MainBoundedContext.HumanResourcesModule.Services
{
    public partial class LeaveApplicationAppService
    {
        public List<LeaveTypeDTO> FindOwnLeaveTypes(ServiceHeader header)
        {
            var employee = _employeeAppService.FindCurrentEmployee(header);
            return (_leaveTypeAppService.FindLeaveTypes(header) ?? new List<LeaveTypeDTO>())
                .Where(x => !x.IsLocked && x.Entitlement > 0
                    && (x.TargetGender == (byte)LeaveTypeTargetGender.Unknown || x.TargetGender == employee.CustomerIndividualGender))
                .OrderBy(x => x.Description).ToList();
        }

        public PageCollectionInfo<LeaveApplicationDTO> FindOwnLeaveApplications(int pageIndex, int pageSize, ServiceHeader header)
        {
            var employee = _employeeAppService.FindCurrentEmployee(header);
            ValidatePortalPage(pageIndex, pageSize);
            using (_dbContextScopeFactory.CreateReadOnly())
                return _leaveApplicationRepository.AllMatchingPaged<LeaveApplicationDTO>(
                    LeaveApplicationSpecifications.LeaveApplicationWithEmployeeId(employee.Id), pageIndex, pageSize,
                    new List<string> { "SequentialId" }, true, header);
        }

        public LeaveApplicationDTO FindOwnLeaveApplication(Guid id, ServiceHeader header)
        {
            var employee = _employeeAppService.FindCurrentEmployee(header);
            var application = FindLeaveApplication(id, header);
            return application != null && application.EmployeeId == employee.Id ? application : null;
        }

        public EmployeeLeaveStatisticsDTO GetOwnLeaveStatistics(Guid leaveTypeId, DateTime asAt, int pageIndex, ServiceHeader header)
        {
            var employee = _employeeAppService.FindCurrentEmployee(header);
            return GetLeaveStatisticsCore(employee.Id, leaveTypeId, asAt, pageIndex, header);
        }

        public LeavePreviewDTO PreviewOwnLeave(Guid leaveTypeId, DateTime start, DateTime end, Guid? excludedId, ServiceHeader header)
        {
            var employee = _employeeAppService.FindCurrentEmployee(header);
            if (excludedId.HasValue && FindOwnLeaveApplication(excludedId.Value, header) == null)
                throw new UnauthorizedAccessException("The application is unavailable to your account.");
            var preview = PreviewLeaveCore(employee.Id, leaveTypeId, start, end, excludedId, header);
            if (start.Date < DateTime.Today) { preview.CanSubmit = false; preview.Error = "The leave start date cannot be in the past."; }
            return preview;
        }

        public LeaveApplicationDTO AddOwnLeaveApplication(LeaveApplicationDTO request, ServiceHeader header)
        {
            var employee = _employeeAppService.FindCurrentEmployee(header);
            return AddLeaveApplicationCore(OwnRequest(request, employee.Id), header);
        }

        public bool UpdateOwnLeaveApplication(LeaveApplicationDTO request, ServiceHeader header)
        {
            var employee = _employeeAppService.FindCurrentEmployee(header);
            if (request == null) throw new LeaveValidationException("Leave application details are required.");
            if (FindOwnLeaveApplication(request.Id, header) == null) return false;
            return UpdateLeaveApplicationCore(OwnRequest(request, employee.Id), header, true);
        }

        public bool WithdrawOwnLeaveApplication(Guid id, ServiceHeader header)
        {
            _employeeAppService.FindCurrentEmployee(header);
            return WithdrawLeaveApplicationCore(id, header, true);
        }

        public void MarkOwnLeaveNotificationQueued(Guid id, ServiceHeader header)
        {
            var employee = _employeeAppService.FindCurrentEmployee(header);
            using (var scope = _dbContextScopeFactory.CreateWithTransaction(System.Data.IsolationLevel.Serializable))
            {
                var application = _leaveApplicationRepository.Get(id, header);
                if (application == null || application.EmployeeId != employee.Id) return;
                LockEmployee(employee.Id, header);
                // An approval may have occurred while submission email was being queued.
                if (application.Status != (byte)LeaveApplicationStatus.Pending) return;
                application.NotificationPending = false;
                scope.SaveChanges(header);
            }
        }

        public PageCollectionInfo<LeaveApplicationDTO> FindPortalProcessingApplications(int status, int pageIndex, int pageSize, ServiceHeader header)
        {
            _employeeAppService.FindCurrentEmployee(header);
            EnsurePortalProcessingPermission(status, header);
            ValidatePortalPage(pageIndex, pageSize);
            return FindLeaveApplications(status, DateTime.MinValue, DateTime.MaxValue, "", pageIndex, pageSize, header);
        }

        public LeaveApplicationDTO FindPortalProcessingApplication(Guid id, ServiceHeader header)
        {
            _employeeAppService.FindCurrentEmployee(header);
            var application = FindLeaveApplication(id, header);
            if (application == null) return null;
            EnsurePortalProcessingPermission(application.Status, header);
            return application;
        }

        private void EnsurePortalProcessingPermission(int status, ServiceHeader header)
        {
            int code;
            if (status == (int)LeaveApplicationStatus.Pending) code = LeaveApprovalModuleCode;
            else if (status == (int)LeaveApplicationStatus.Approved) code = LeaveRecallModuleCode;
            else throw new LeaveValidationException("Processing supports Pending or Approved applications.");
            var roles = _navigationItemInRoleAppService.GetRolesForNavigationItemCode(code, header) ?? new string[0];
            if (!(header.ApplicationUserRoles ?? new List<string>()).Any(x => roles.Any(y => string.Equals(x, y, StringComparison.OrdinalIgnoreCase))))
                throw new UnauthorizedAccessException("Your role is not authorized for this leave operation.");
        }

        private static LeaveApplicationDTO OwnRequest(LeaveApplicationDTO request, Guid employeeId)
        {
            if (request == null) throw new LeaveValidationException("Leave application details are required.");
            // Allowlist: do not accept employee reassignment, status, balances, audit fields or file paths.
            return new LeaveApplicationDTO { Id = request.Id, EmployeeId = employeeId, LeaveTypeId = request.LeaveTypeId,
                DurationStartDate = request.DurationStartDate, DurationEndDate = request.DurationEndDate, Reason = request.Reason };
        }

        private static void ValidatePortalPage(int pageIndex, int pageSize)
        {
            if (pageIndex < 0 || pageIndex > 100000 || pageSize < 1 || pageSize > 100)
                throw new LeaveValidationException("Page index must be 0–100000 and page size must be 1–100.");
        }
    }
    // Classified intentional validation failures. Existing callers catching InvalidOperationException remain compatible.
    public sealed class LeaveValidationException : InvalidOperationException
    {
        public LeaveValidationException(string message) : base(message) { }
    }
}
