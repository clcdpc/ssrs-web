using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc.Filters;
using SsrsPortal.Security;
using SsrsPortal.Services;

namespace SsrsPortal.Controllers;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class SessionExecutionAttribute : Attribute, IAsyncResourceFilter
{
    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        var http = context.HttpContext;
        var sessions = http.RequestServices.GetRequiredService<SessionStore>();
        var slots = http.RequestServices.GetRequiredService<ConcurrencyLimiter>();
        using var lease = await sessions.AcquireAsync((string)context.RouteData.Values["token"]!,
            StaffAuthorization.Owner(http.User), http.RequestAborted, slots, requestHasDeadline: true);
        http.Features.Set(lease);
        try { await next(); }
        finally { http.Features.Set<SessionLease>(null); }
    }
}
