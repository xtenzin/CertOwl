using System.Linq;
using CertOwl.Services;
using Microsoft.AspNetCore.Mvc;

namespace CertOwl.Controllers;

/// <summary>Supported DNS providers, offered for selection when creating/editing a DNS credential config.</summary>
[ApiController]
[Route("v1/api/dns-providers")]
public class DnsProvidersController : ControllerBase
{
    // GET /v1/api/dns-providers
    [HttpGet]
    public IActionResult List()
    {
        var items = DnsProviderRegistry.All.Select(p => new { Name = p.ProviderKey, p.DisplayName }).ToList();
        return Ok(new { code = "SUCCESS", message = "ok", data = new { items, total = items.Count } });
    }
}
