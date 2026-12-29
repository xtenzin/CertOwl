using System.Linq;
using CertOwl.Core.Abstractions;
using Microsoft.AspNetCore.Mvc;

namespace CertOwl.Controllers;

/// <summary>Certificate issuers available for the per-domain issuer selection (rule 39); the list comes from the platform registry.</summary>
[ApiController]
[Route("v1/api/[controller]")]
public class IssuersController : ControllerBase
{
    private readonly IPlatformRegistry _registry;

    public IssuersController(IPlatformRegistry registry)
    {
        _registry = registry;
    }

    // GET /v1/api/Issuers
    [HttpGet]
    public IActionResult List()
    {
        var items = _registry.Providers<IIssuer>().Select(name => new { Name = name }).ToList();
        return Ok(new { code = "SUCCESS", message = "ok", data = new { items, total = items.Count } });
    }
}
