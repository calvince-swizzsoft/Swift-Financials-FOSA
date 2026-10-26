using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using Application.MainBoundedContext.DTO;
using Application.MainBoundedContext.DTO.HumanResourcesModule;
using Application.MainBoundedContext.HumanResourcesModule.Services;
using Domain.MainBoundedContext.HumanResourcesModule.Aggregates.PaySlipAgg;
using Domain.MainBoundedContext.HumanResourcesModule.Aggregates.SalaryCardAgg;
using Domain.Seedwork.Specification;
using Infrastructure.Crosscutting.Framework.Utils;
using Numero3.EntityFramework.Interfaces;

static class PortalPaySlipSecurityTests
{
    class Proxy : RealProxy
    {
        readonly Func<IMethodCallMessage, object> call;
        public Proxy(Type type, Func<IMethodCallMessage, object> handler) : base(type) { call = handler; }
        public override IMessage Invoke(IMessage message) {
            var c = (IMethodCallMessage)message;
            try { return new ReturnMessage(call(c), null, 0, c.LogicalCallContext, c); }
            catch (Exception e) { return new ReturnMessage(e, c); }
        }
    }
    static object Stub(Type t, Func<IMethodCallMessage, object> f) => new Proxy(t, f).GetTransparentProxy();
    static int checks;
    static void Check(bool value, string label) { if (!value) throw new Exception(label); checks++; }
    static PaySlip Slip(Guid employee, byte status) {
        var slip = new PaySlip { Status = status };
        slip.ChangeCurrentIdentity(Guid.NewGuid(), Guid.NewGuid(), "test", DateTime.Today);
        typeof(PaySlip).GetProperty("SalaryCard").SetValue(slip, new SalaryCard { EmployeeId = employee });
        return slip;
    }
    public static void Run()
    {
        var employee = Guid.NewGuid();
        var own = Slip(employee, (byte)PaySlipStatus.Posted);
        var foreign = Slip(Guid.NewGuid(), (byte)PaySlipStatus.Posted);
        var pending = Slip(employee, (byte)PaySlipStatus.Pending);
        var rows = new[] { own, foreign, pending };
        bool denied = false;
        int reads = 0;
        var scope = Stub(typeof(IDbContextReadOnlyScope), c => null);
        var constructor = typeof(PaySlipAppService).GetConstructors().Single();
        var service = (PaySlipAppService)constructor.Invoke(constructor.GetParameters().Select(p => Stub(p.ParameterType, c => {
            if (p.Name == "employeeAppService") {
                if (denied) throw new UnauthorizedAccessException("Unlinked or locked employee.");
                return new EmployeeDTO { Id = employee };
            }
            if (p.Name == "dbContextScopeFactory") return scope;
            if (p.Name == "paySlipRepository") {
                reads++;
                var predicate = ((ISpecification<PaySlip>)c.Args[0]).SatisfiedBy().Compile();
                var matches = rows.Where(predicate).ToList();
                if (c.MethodName == "AllMatchingPaged") {
                    Check((int)c.Args[1] == 0 && (int)c.Args[2] == 20, "Paging reaches repository");
                    Check(!(bool)c.Args[4], "History newest first");
                    return new PageCollectionInfo<PaySlipDTO> { ItemsCount = matches.Count,
                        PageCollection = matches.Select(x => new PaySlipDTO { Id = x.Id }).ToList() };
                }
                return matches;
            }
            return null;
        })).ToArray());
        var header = new ServiceHeader { ApplicationUserEmployeeId = employee, ApplicationUserName = "employee" };
        var history = service.FindOwnPostedPaySlips(0, 20, header);
        Check(history.ItemsCount == 1 && history.PageCollection.Single().Id == own.Id, "History excludes foreign and pending payslips");
        Check(service.FindOwnPostedPaySlip(foreign.Id, header) == null, "Foreign details hidden");
        Check(service.FindOwnPostedPaySlip(pending.Id, header) == null, "Pending details hidden");
        Check(service.FindOwnPostedPaySlip(Guid.NewGuid(), header) == null, "Missing details hidden");
        Check(service.FindOwnPostedPaySlipEntries(foreign.Id, header) == null, "Foreign entries hidden");
        Check(service.FindOwnPostedPaySlipEntries(pending.Id, header) == null, "Pending entries hidden");
        foreach (var size in new[] { 0, 101 }) {
            try { service.FindOwnPostedPaySlips(0, size, header); throw new Exception("Invalid paging accepted"); }
            catch (ArgumentOutOfRangeException) { checks++; }
        }
        denied = true;
        var before = reads;
        foreach (Action call in new Action[] {
            () => service.FindOwnPostedPaySlips(0, 20, header),
            () => service.FindOwnPostedPaySlip(own.Id, header),
            () => service.FindOwnPostedPaySlipEntries(own.Id, header) }) {
            try { call(); throw new Exception("Unlinked employee accepted"); }
            catch (UnauthorizedAccessException) { checks++; }
        }
        Check(before == reads, "Unauthorized caller never reads payroll repository");
        Console.WriteLine("Portal payslip security: " + checks + " checks passed.");
    }
}
