using System.Web.Http;

namespace SwiftFinancials.TransportApi.Controllers
{
    public class HealthController : ApiController
    {
        [HttpGet, Route("api/transport/v1/health")]
        public IHttpActionResult Get()
        {
            return Ok(new { status = "ok" });
        }
    }
}
