using Application.Seedwork;
using Infrastructure.Crosscutting.Framework.Logging;
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Web.Hosting;
using System.Web.Http.ExceptionHandling;

namespace WebApplication1.ApiErrors
{
    public sealed class ApiExceptionLogger : ExceptionLogger
    {
        private static readonly object FileLock = new object();
        private const string LoggedKey = "SwiftFinancials.ExceptionLogged";

        public override void Log(ExceptionLoggerContext context)
        {
            if (context != null) LogFailure(context.Request, context.Exception);
        }

        public static void LogFailure(HttpRequestMessage request, Exception exception)
        {
            if (exception == null || exception is MakerCheckerViolationException) return;
            var apiException = exception as ApiException;
            if (apiException != null && (int)apiException.StatusCode < 500) return;
            if (request != null && request.Properties.ContainsKey(LoggedKey)) return;
            if (request != null) request.Properties[LoggedKey] = true;

            var correlationId = CorrelationIdHandler.GetCorrelationId(request);
            var method = request != null && request.Method != null ? request.Method.Method : "UNKNOWN";
            // Never log request bodies, authorization headers, or query strings.
            var path = request != null && request.RequestUri != null ? request.RequestUri.AbsolutePath : "UNKNOWN";
            var code = apiException != null ? apiException.ErrorCode : ErrorCodes.InternalError;
            var entry = string.Format("{0:o} CorrelationId={1} Method={2} Path={3} ErrorCode={4}{5}{6}{5}",
                DateTime.UtcNow, correlationId, method, path, code, Environment.NewLine, exception);

            // A durable diagnostic destination independent of Serilog sink configuration.
            try
            {
                var directory = HostingEnvironment.MapPath("~/App_Data/ApiErrors")
                    ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "App_Data", "ApiErrors");
                lock (FileLock)
                {
                    Directory.CreateDirectory(directory);
                    File.AppendAllText(Path.Combine(directory, "api-errors-" + DateTime.UtcNow.ToString("yyyyMMdd") + ".log"), entry);
                }
            }
            catch (Exception loggingException)
            {
                System.Diagnostics.Trace.TraceError("API diagnostic file could not be written: {0}", loggingException);
            }

            // Logging must never replace the original API failure with a logging failure.
            try
            {
                var logger = LoggerFactory.CreateLog();
                if (logger != null)
                    logger.LogError("Unhandled API exception CorrelationId={CorrelationId} Method={Method} Path={Path} ErrorCode={ErrorCode}",
                        exception, correlationId, method, path, code);
            }
            catch (Exception loggingException)
            {
                System.Diagnostics.Trace.TraceError("Configured API logger failed: {0}", loggingException);
            }
            System.Diagnostics.Trace.TraceError("{0}", entry);
        }
    }
}
