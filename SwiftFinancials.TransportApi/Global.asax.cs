using System.Data.Entity;
using System.Web;
using System.Web.Http;
using Infrastructure.Data.MainBoundedContext.UnitOfWork;

namespace SwiftFinancials.TransportApi
{
    public class WebApiApplication : HttpApplication
    {
        protected void Application_Start()
        {
            Database.SetInitializer<BoundedContextUnitOfWork>(null);
            GlobalConfiguration.Configure(config =>
            {
                config.Formatters.Remove(config.Formatters.XmlFormatter);
                config.MessageHandlers.Add(new TransportAuthenticationHandler());
                config.Filters.Add(new TransportErrorFilter());
                config.MapHttpAttributeRoutes();
            });
        }
    }
}
