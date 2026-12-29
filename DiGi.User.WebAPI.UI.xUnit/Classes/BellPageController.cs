using Microsoft.AspNetCore.Mvc;

namespace DiGi.User.WebAPI.UI.xUnit
{
    /// <summary>
    /// A page of the host, open to a visitor with no session: the pages the library ships all send such a visitor to sign in, so none of them shows what its header partials render then.
    /// </summary>
    public class BellPageController : Controller
    {
        /// <summary>
        /// Renders the host's page inside the host's layout.
        /// </summary>
        /// <returns>The view.</returns>
        [HttpGet("/bell-page")]
        public IActionResult Index()
        {
            return View("BellPage");
        }
    }
}
