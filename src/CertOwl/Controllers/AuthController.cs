using Microsoft.AspNetCore.Mvc;

namespace CertOwl.Controllers;

/// <summary>Login page. Serves only the page; the API KEY is validated by the page script calling the API and kept in the browser's sessionStorage.</summary>
[Route("ui")]
public class AuthController : Controller
{
    // GET: /ui/login
    [HttpGet("login")]
    public IActionResult Login()
    {
        return View();
    }
}
