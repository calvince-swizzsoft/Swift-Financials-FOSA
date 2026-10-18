using Application.MainBoundedContext.DTO;
using Application.MainBoundedContext.DTO.HumanResourcesModule;
using Infrastructure.Crosscutting.Framework.Utils;
using System;
using System.Collections.Generic;

namespace Application.MainBoundedContext.HumanResourcesModule.Services
{
    public interface ILeaveApplicationAppService
    {
        // Employee self-service. No caller-supplied employee identity or administrative role is used.
        List<LeaveTypeDTO> FindOwnLeaveTypes(ServiceHeader header);
        PageCollectionInfo<LeaveApplicationDTO> FindOwnLeaveApplications(int pageIndex, int pageSize, ServiceHeader header);
        LeaveApplicationDTO FindOwnLeaveApplication(Guid id, ServiceHeader header);
        EmployeeLeaveStatisticsDTO GetOwnLeaveStatistics(Guid leaveTypeId, DateTime asAt, int pageIndex, ServiceHeader header);
        LeavePreviewDTO PreviewOwnLeave(Guid leaveTypeId, DateTime start, DateTime end, Guid? excludedId, ServiceHeader header);
        LeaveApplicationDTO AddOwnLeaveApplication(LeaveApplicationDTO request, ServiceHeader header);
        bool UpdateOwnLeaveApplication(LeaveApplicationDTO request, ServiceHeader header);
        bool WithdrawOwnLeaveApplication(Guid id, ServiceHeader header);
        void MarkOwnLeaveNotificationQueued(Guid id, ServiceHeader header);
        // HR-wide processing retains the existing ERP approval/recall permissions.
        PageCollectionInfo<LeaveApplicationDTO> FindPortalProcessingApplications(int status, int pageIndex, int pageSize, ServiceHeader header);
        LeaveApplicationDTO FindPortalProcessingApplication(Guid id, ServiceHeader header);

        LeaveApplicationDTO AddNewLeaveApplication(LeaveApplicationDTO leaveApplicationDTO, ServiceHeader serviceHeader);

        bool UpdateLeaveApplication(LeaveApplicationDTO leaveApplicationDTO, ServiceHeader serviceHeader);

        bool AuthorizeLeaveApplication(LeaveApplicationDTO leaveApplicationDTO, ServiceHeader serviceHeader);

        EmployeeLeaveStatisticsDTO GetEmployeeLeaveStatistics(Guid employeeId, Guid leaveTypeId, DateTime asAt, int pageIndex, ServiceHeader serviceHeader);

        LeavePreviewDTO PreviewLeave(Guid employeeId, Guid leaveTypeId, DateTime start, DateTime end, Guid? excludedId, ServiceHeader serviceHeader);
        bool WithdrawLeaveApplication(Guid id, ServiceHeader serviceHeader);
        void MarkLeaveNotificationQueued(Guid id, ServiceHeader serviceHeader);
        bool RetryLeaveNotification(Guid id, ServiceHeader serviceHeader);

        bool RecallLeaveApplication(LeaveApplicationDTO leaveApplicationDTO, ServiceHeader serviceHeader);

        List<LeaveApplicationDTO> FindLeaveApplications(ServiceHeader serviceHeader);

        List<LeaveApplicationDTO> FindActiveLeaveApplications(Guid employeeId, ServiceHeader serviceHeader);

        List<LeaveApplicationDTO> FindLeaveApplicationsByEmployeeId(Guid employeeId, ServiceHeader serviceHeader);

        List<LeaveApplicationDTO> FindLeaveApplicationsByEmployeeIdAndLeaveTypeId(Guid employeeId, Guid leaveTypeId, ServiceHeader serviceHeader);

        PageCollectionInfo<LeaveApplicationDTO> FindLeaveApplications(int pageIndex, int pageSize, ServiceHeader serviceHeader);

        decimal FindEmployeeLeaveBalances(Guid employeeId, Guid leaveTypeId, ServiceHeader serviceHeader);

        PageCollectionInfo<LeaveApplicationDTO> FindLeaveApplications(string text, int pageIndex, int pageSize, ServiceHeader serviceHeader);

        PageCollectionInfo<LeaveApplicationDTO> FindLeaveApplications(int status, DateTime startDate, DateTime endDate, string text, int pageIndex, int pageSize, ServiceHeader serviceHeader);

        LeaveApplicationDTO FindLeaveApplication(Guid leaveApplicationId, ServiceHeader serviceHeader);
    }
}
