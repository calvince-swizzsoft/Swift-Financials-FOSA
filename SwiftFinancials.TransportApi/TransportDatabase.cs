using System;
using System.Configuration;
using System.Data.SqlClient;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Web;
using System.Web.Http.Filters;
using Infrastructure.Data.MainBoundedContext.UnitOfWork;

namespace SwiftFinancials.TransportApi
{
    internal static class TransportDatabase
    {
        internal static BoundedContextUnitOfWork Open()
        {
            const string connectionName = "SwiftFin_Dev";
            var connection = ConfigurationManager.ConnectionStrings[connectionName];
            if (connection == null)
            {
                var existingConfig = Path.GetFullPath(Path.Combine(HttpRuntime.AppDomainAppPath, "..", "WebApplication1", "Web.config"));
                if (File.Exists(existingConfig))
                {
                    var map = new ExeConfigurationFileMap { ExeConfigFilename = existingConfig };
                    connection = ConfigurationManager.OpenMappedExeConfiguration(map, ConfigurationUserLevel.None)
                        .ConnectionStrings.ConnectionStrings[connectionName];
                }
            }

            if (connection == null || string.IsNullOrWhiteSpace(connection.ConnectionString))
                throw new TransportError(HttpStatusCode.ServiceUnavailable, "database_unavailable");

            return new BoundedContextUnitOfWork(connection.ConnectionString);
        }
    }

    internal sealed class TransportError : Exception
    {
        internal TransportError(HttpStatusCode status, string code) : base(code)
        {
            Status = status;
            Code = code;
        }

        internal HttpStatusCode Status { get; }
        internal string Code { get; }

        internal static TransportError Reject(string code) => new TransportError((HttpStatusCode)422, code);
    }

    internal sealed class TransportErrorFilter : ExceptionFilterAttribute
    {
        public override void OnException(HttpActionExecutedContext context)
        {
            var error = context.Exception as TransportError;
            if (error != null)
            {
                context.Response = context.Request.CreateResponse(error.Status,
                    new { code = error.Code, message = error.Code.Replace('_', ' ') });
                return;
            }

            for (var cause = context.Exception; cause != null; cause = cause.InnerException)
            {
                if (cause is SqlException || cause is TimeoutException || cause is ConfigurationErrorsException)
                {
                    context.Response = context.Request.CreateResponse(HttpStatusCode.ServiceUnavailable,
                        new { code = "database_unavailable" });
                    return;
                }
            }
        }
    }
}
