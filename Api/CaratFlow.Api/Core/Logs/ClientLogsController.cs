using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Core.Logs
{
    public class ClientLogsController : Controller
    {
        public IActionResult Index()
        {
            return View();
        }
    }
}
