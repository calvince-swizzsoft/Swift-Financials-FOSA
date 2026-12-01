using System.Web;
using System.Web.Http;

namespace SwiftFinancials.TransportApi
{
    public class WebApiApplication : HttpApplication
    {
        protected void Application_Start()
        {
            GlobalConfiguration.Configure(config =>
            {
                config.Formatters.Remove(config.Formatters.XmlFormatter);
                config.MapHttpAttributeRoutes();
            });
        }
    }
}
