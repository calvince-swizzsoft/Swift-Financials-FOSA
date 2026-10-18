using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using Application.MainBoundedContext.DTO;
using Application.MainBoundedContext.DTO.HumanResourcesModule;
using Application.MainBoundedContext.HumanResourcesModule.Services;
using Domain.MainBoundedContext.HumanResourcesModule.Aggregates.EmployeeAgg;
using Domain.MainBoundedContext.HumanResourcesModule.Aggregates.LeaveApplicationAgg;
using Domain.MainBoundedContext.RegistryModule.Aggregates.CustomerAgg;
using Domain.MainBoundedContext.ValueObjects;
using Domain.Seedwork.Specification;
using Infrastructure.Crosscutting.Framework.Adapter;
using Infrastructure.Crosscutting.Framework.Utils;
using Numero3.EntityFramework.Interfaces;

static class HrPortalSecurityTests
{
    static int checks;
    static void Check(bool value, string label) { if (!value) throw new Exception(label); checks++; }
    static void Denied(Action action, string label) { try { action(); } catch (UnauthorizedAccessException) { checks++; return; } throw new Exception(label); }
    static void InvalidProfile(Action action, string label) { try { action(); } catch (EmployeeProfileValidationException) { checks++; return; } throw new Exception(label); }
    class Proxy : RealProxy
    {
        readonly Func<IMethodCallMessage, object> call;
        public Proxy(Type type, Func<IMethodCallMessage, object> handler) : base(type) { call = handler; }
        public override IMessage Invoke(IMessage message) { var c = (IMethodCallMessage)message; try { return new ReturnMessage(call(c), null, 0, c.LogicalCallContext, c); } catch (Exception e) { return new ReturnMessage(e, c); } }
    }
    static object Stub(Type type, Func<IMethodCallMessage, object> handler) => new Proxy(type, handler).GetTransparentProxy();
    static EmployeeDTO employee;
    static LeaveApplicationDTO Map(LeaveApplication source) => new LeaveApplicationDTO {
        Id = source.Id, EmployeeId = source.EmployeeId, LeaveTypeId = source.LeaveTypeId.Value,
        DurationStartDate = source.Duration.StartDate, DurationEndDate = source.Duration.EndDate,
        Reason = source.Reason, Status = source.Status, NotificationPending = source.NotificationPending,
        FileName = source.FileName, Balance = source.Balance
    };
    class Adapter : ITypeAdapter, ITypeAdapterFactory
    {
        public ITypeAdapter Create() => this;
        public TTarget Adapt<TTarget>(object source) where TTarget : class, new()
            => (TTarget)(object)(source is Employee ? (object)employee : Map((LeaveApplication)source));
        public TTarget Adapt<TSource, TTarget>(TSource source) where TTarget : class, new() where TSource : class => Adapt<TTarget>(source);
    }

    public static void Run()
    {
        var entity = EmployeeFactory.CreateEmployee(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "NSSF", "SHA", 0, null, false, false);
        employee = new EmployeeDTO { Id = entity.Id, EmploymentStartDate = DateTime.Today.AddYears(-2) };
        bool missing = false;
        bool missingCustomer = false;
        int saves = 0;
        Guid customerRead = Guid.Empty;
        var customer = new Customer { Address = new Address("Line 1", "Line 2", "Street", "00100", "City", "old@example.test", "1234567", "+254700000000") };
        customer.ChangeCurrentIdentity(entity.CustomerId, Guid.NewGuid(), "seed", DateTime.Today);
        var read = Stub(typeof(IDbContextReadOnlyScope), c => null);
        var scope = Stub(typeof(IDbContextScope), c => { if (c.MethodName == "SaveChanges") { saves++; return (object)1; } return null; });
        var factory = Stub(typeof(IDbContextScopeFactory), c => c.MethodName == "CreateReadOnly" ? read : scope);
        TypeAdapterFactory.SetCurrent(new Adapter());
        var employeeConstructor = typeof(EmployeeAppService).GetConstructors().Single();
        var employees = (EmployeeAppService)employeeConstructor.Invoke(employeeConstructor.GetParameters().Select(p =>
            p.Name == "dbContextScopeFactory" ? factory : Stub(p.ParameterType, c => {
                if (p.Name == "employeeRepository") return missing ? null : entity;
                if (p.Name == "customerRepository") { customerRead = (Guid)c.Args[0]; return missingCustomer ? null : customer; }
                return null;
            })).ToArray());
        var header = new ServiceHeader { ApplicationUserName = "portal-user", ApplicationUserEmployeeId = entity.Id };
        Denied(() => employees.FindCurrentEmployee(null), "Missing context denied");
        Denied(() => employees.FindCurrentEmployee(new ServiceHeader { ApplicationUserName = "portal-user" }), "Missing employee claim denied");
        Denied(() => employees.FindCurrentEmployee(new ServiceHeader { ApplicationUserName = "portal-user", ApplicationUserEmployeeId = Guid.Empty }), "Empty employee claim denied");
        missing = true; Denied(() => employees.FindCurrentEmployee(header), "Deleted employee denied"); missing = false;
        employee.IsLocked = true; Denied(() => employees.FindCurrentEmployee(header), "Locked employee denied"); employee.IsLocked = false;
        Check(employees.FindCurrentEmployee(header).Id == entity.Id, "Profile resolves authenticated employee");
        var contact = new Dictionary<string, string> { { "CustomerAddressEmail", " new@example.test " }, { "CustomerAddressMobileLine", " +254 700 123456 " } };
        Denied(() => employees.UpdateCurrentEmployeeContact(contact, null), "Contact update rejects missing context");
        employees.UpdateCurrentEmployeeContact(contact, header);
        Check(customerRead == entity.CustomerId && customer.Id == entity.CustomerId, "Contact update targets the linked customer only");
        Check(customer.Address.Email == "new@example.test" && customer.Address.MobileLine == "+254 700 123456", "Contacts trimmed and saved");
        Check(customer.Address.AddressLine1 == "Line 1" && customer.Address.City == "City" && customer.Address.LandLine == "1234567", "Other address fields preserved");
        Check(customer.ModifiedBy == "portal-user" && customer.ModifiedDate.HasValue, "Modification attributed to authenticated actor");
        var saveCount = saves;
        InvalidProfile(() => employees.UpdateCurrentEmployeeContact(new Dictionary<string,string> { { "CustomerFullName", "forged" } }, header), "Names cannot be changed");
        InvalidProfile(() => employees.UpdateCurrentEmployeeContact(new Dictionary<string,string> { { "EmployeeId", Guid.NewGuid().ToString() } }, header), "Foreign employee input rejected");
        InvalidProfile(() => employees.UpdateCurrentEmployeeContact(new Dictionary<string,string> { { "CustomerAddressEmail", "invalid" } }, header), "Invalid email rejected");
        InvalidProfile(() => employees.UpdateCurrentEmployeeContact(new Dictionary<string,string> { { "CustomerAddressMobileLine", "letters" } }, header), "Invalid mobile rejected");
        InvalidProfile(() => employees.UpdateCurrentEmployeeContact(new Dictionary<string,string>(), header), "Empty contact update rejected");
        Check(saves == saveCount, "Invalid payloads never save");
        missingCustomer = true;
        Denied(() => employees.UpdateCurrentEmployeeContact(contact, header), "Missing customer denied");
        missingCustomer = false; customer.Lock();
        Denied(() => employees.UpdateCurrentEmployeeContact(contact, header), "Locked customer denied");
        customer.UnLock(); entity.Lock();
        Denied(() => employees.UpdateCurrentEmployeeContact(contact, header), "Persisted employee lock rechecked");
        entity.UnLock();
        employees.UpdateCurrentEmployeeContact(new Dictionary<string,string> { { "CustomerAddressEmail", null } }, header);
        Check(customer.Address.Email == null && customer.Address.MobileLine == "+254 700 123456", "Null clears selected contact and omitted mobile is preserved");

        var policy = new LeaveTypeDTO { Id = Guid.NewGuid(), Description = "Annual", Entitlement = 30, UnitType = 3 };
        var rows = new List<LeaveApplication>();
        Guid lockedEmployee = Guid.Empty;
        var ctor = typeof(LeaveApplicationAppService).GetConstructors().Single();
        var leave = (LeaveApplicationAppService)ctor.Invoke(ctor.GetParameters().Select(p => {
            if (p.Name == "dbContextScopeFactory") return factory;
            if (p.Name == "employeeAppService") return (object)employees;
            return Stub(p.ParameterType, c => {
                if (p.Name == "leaveTypeAppService") return c.MethodName == "FindLeaveTypes" ? (object)new List<LeaveTypeDTO> { policy } : policy;
                if (p.Name == "holidayAppService") return new List<HolidayDTO>();
                if (p.Name == "navigationItemInRoleAppService") return new string[0];
                if (p.Name == "brokerService") return true;
                if (p.Name == "leaveApplicationRepository") {
                    if (c.MethodName == "DatabaseSqlQuery") { lockedEmployee = Guid.Parse(((System.Data.SqlClient.SqlParameter)((object[])c.Args[2])[0]).Value.ToString().Substring("employee-leave:".Length)); return new[] { 0 }; }
                    if (c.MethodName == "Add") { rows.Add((LeaveApplication)c.Args[0]); return null; }
                    if (c.MethodName == "Merge") { rows[rows.IndexOf((LeaveApplication)c.Args[0])] = (LeaveApplication)c.Args[1]; return null; }
                    if (c.MethodName == "Get") { var found = rows.SingleOrDefault(x => x.Id == (Guid)c.Args[0]); return ((MethodInfo)c.MethodBase).IsGenericMethod ? (found == null ? null : (object)Map(found)) : found; }
                    if (c.MethodName == "AllMatching" || c.MethodName == "AllMatchingPaged") {
                        var selected = rows.Where(((ISpecification<LeaveApplication>)c.Args[0]).SatisfiedBy().Compile()).ToList();
                        if (c.MethodName == "AllMatching") return selected;
                        return new PageCollectionInfo<LeaveApplicationDTO> { PageIndex = (int)c.Args[1], PageSize = (int)c.Args[2], ItemsCount = selected.Count,
                            PageCollection = selected.Skip((int)c.Args[1] * (int)c.Args[2]).Take((int)c.Args[2]).Select(Map).ToList() };
                    }
                }
                throw new Exception("Unexpected " + p.Name + "." + c.MethodName);
            });
        }).ToArray());
        var forged = new LeaveApplicationDTO { Id = Guid.NewGuid(), EmployeeId = Guid.NewGuid(), LeaveTypeId = policy.Id,
            DurationStartDate = DateTime.Today.AddDays(3), DurationEndDate = DateTime.Today.AddDays(4), Reason = "Annual leave",
            Status = 2, Balance = 999, CreatedBy = "forged", FileName = "private-file" };
        var created = leave.AddOwnLeaveApplication(forged, header);
        Check(created.EmployeeId == entity.Id && lockedEmployee == entity.Id, "Forged employee cannot redirect write or employee lock");
        Check(created.Id != forged.Id && created.Status == 1 && rows.Single().CreatedBy == "portal-user", "Create ignores client identity, status and audit actor");
        Check(created.Balance == 28 && created.FileName == null && created.NotificationPending, "Create computes balance and ignores file path");
        forged.Id = created.Id; forged.DurationEndDate = DateTime.Today.AddDays(5);
        Check(leave.UpdateOwnLeaveApplication(forged, header), "Own pending edit succeeds without administrative permission");
        Check(rows.Single().EmployeeId == entity.Id && rows.Single().Status == 1 && rows.Single().Balance == 27 && rows.Single().FileName == null, "Edit retains identity/status and recalculates balance");
        var foreign = LeaveApplicationFactory.CreateLeaveApplication(Guid.NewGuid(), policy.Id, new Domain.MainBoundedContext.ValueObjects.Duration(DateTime.Today, DateTime.Today.AddDays(1)), "Foreign", 0, null, null, null, null, null);
        foreign.Status = 1; rows.Add(foreign);
        var page = leave.FindOwnLeaveApplications(0, 1, header);
        Check(page.ItemsCount == 1 && page.PageCollection.Single().Id == created.Id, "Paging filters employee before count and page");
        leave.MarkOwnLeaveNotificationQueued(created.Id, header);
        Check(!rows.Single(x => x.Id == created.Id).NotificationPending, "Own submission notification can be marked queued");
        foreign.NotificationPending = true; leave.MarkOwnLeaveNotificationQueued(foreign.Id, header);
        Check(foreign.NotificationPending, "Another employee's notification cannot be changed");
        Check(leave.FindOwnLeaveTypes(header).Count == 1, "Eligible policies visible without administrative permission");
        employee.IsLocked = true;
        Denied(() => leave.FindOwnLeaveApplications(0, 20, header), "Locked employee cannot list leave");
        Denied(() => leave.AddOwnLeaveApplication(forged, header), "Locked employee cannot submit leave");
        employee.IsLocked = false;
        Console.WriteLine("PASS: " + checks + " HR portal identity, payload isolation, paging and notification assertions.");
    }
}
