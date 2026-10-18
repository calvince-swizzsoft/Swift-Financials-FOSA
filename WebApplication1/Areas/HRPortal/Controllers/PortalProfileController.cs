using Application.MainBoundedContext.HumanResourcesModule.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using System.Net;
using System.Web.Http;
using WebApplication1.ApiErrors;
using WebApplication1.Helpers;

namespace WebApplication1.Areas.HRPortal.Controllers
{
    [Authorize, RoutePrefix("api/hr-portal/me")]
    public sealed class PortalProfileController : ApiController
    {
        private readonly IEmployeeAppService _employees;
        public PortalProfileController(IEmployeeAppService employees)
        {
            _employees = employees ?? throw new ArgumentNullException(nameof(employees));
        }

        [HttpPut, Route("")]
        public IHttpActionResult Update(JObject changes)
        {
            if (!ModelState.IsValid || changes == null || !changes.Properties().Any() ||
                changes.Properties().Any(p => (p.Name != "CustomerAddressEmail" && p.Name != "CustomerAddressMobileLine") ||
                    (p.Value.Type != JTokenType.String && p.Value.Type != JTokenType.Null)))
                return ResponseMessage(ApiErrorResponses.Create(Request, HttpStatusCode.BadRequest,
                    "PROFILE_VALIDATION_FAILED", "Provide email and/or mobile as strings or null. Other details are HR-controlled."));
            try
            {
                _employees.UpdateCurrentEmployeeContact(changes.Properties().ToDictionary(p => p.Name,
                    p => p.Value.Type == JTokenType.Null ? null : (string)p.Value), Utils.CreateServiceHeader());
                return Get();
            }
            catch (UnauthorizedAccessException ex)
            {
                return ResponseMessage(ApiErrorResponses.Create(Request, HttpStatusCode.Forbidden, "HR_PORTAL_ACCESS_DENIED", ex.Message));
            }
            catch (EmployeeProfileValidationException ex)
            {
                return ResponseMessage(ApiErrorResponses.Create(Request, HttpStatusCode.BadRequest, "PROFILE_VALIDATION_FAILED", ex.Message));
            }
        }

        [HttpGet, Route("")]
        public IHttpActionResult Get()
        {
            try
            {
                var employee = _employees.FindCurrentEmployee(Utils.CreateServiceHeader());
                // EmployeeDTO also contains infrastructure/account configuration. Never serialize it wholesale.
                return Ok(new { success = true, message = "Employee profile retrieved.", data = new {
                    employee.Id, employee.CustomerFullName, employee.CustomerIndividualFirstName,
                    employee.CustomerIndividualLastName, employee.CustomerIndividualPayrollNumbers,
                    employee.CustomerAddressEmail, employee.CustomerAddressMobileLine,
                    employee.EmploymentStartDate, employee.BranchId, employee.BranchDescription,
                    employee.DepartmentId, employee.DepartmentDescription, employee.DesignationId,
                    employee.DesignationDescription, employee.EmployeeTypeId, employee.EmployeeTypeDescription,
                    employee.EmployeeTypeCategoryDescription, employee.NationalSocialSecurityFundNumber,
                    employee.NationalHospitalInsuranceFundNumber
                } });
            }
            catch (UnauthorizedAccessException ex)
            {
                return ResponseMessage(ApiErrorResponses.Create(Request, HttpStatusCode.Forbidden, "HR_PORTAL_ACCESS_DENIED", ex.Message));
            }
        }
    }
}
