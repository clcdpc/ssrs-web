using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SsrsPortal.Core;
using SsrsPortal.Services;
using SsrsPortal.Subscriptions;

namespace SsrsPortal.Controllers;

[ApiController]
[Authorize(Policy = "Staff")]
[Route("api/subscriptions")]
public sealed class SubscriptionsController(SubscriptionOptions options, IServiceProvider services) : ControllerBase
{
    private SubscriptionService Service => services.GetRequiredService<SubscriptionService>();
    private ISubscriptionStore Store => services.GetRequiredService<ISubscriptionStore>();
    private SubscriptionOwner CurrentOwner()
    {
        if (!options.Enabled) { throw new PortalException("notfound", 404); }
        return SubscriptionOwner.FromPrincipal(User);
    }
    private async Task<SubscriptionOwner> Owner(CancellationToken ct)
    {
        var owner = CurrentOwner();
        await Store.TouchAsync(owner, ct);
        return owner;
    }
    [HttpGet]
    public async Task<SubscriptionView[]> List(CancellationToken ct) => (await StoreForList(ct)).Select(r => r.View).ToArray();
    private async Task<SubscriptionRow[]> StoreForList(CancellationToken ct)
    {
        var owner = await Owner(ct);
        return await Store.ListAsync(owner, ct);
    }
    [HttpGet("{id:guid}")]
    public async Task<SubscriptionView> Get(Guid id, [FromQuery] string? reportPath, CancellationToken ct) =>
        await Service.GetForEditAsync(id, await Owner(ct), reportPath, ct);
    [HttpPost]
    public async Task<SubscriptionView> Create(SubscriptionWrite input, CancellationToken ct) => await Service.CreateAsync(await Owner(ct), input.Definition, ct);
    [HttpPut("{id:guid}")]
    public async Task<SubscriptionView> Update(Guid id, SubscriptionWrite input, CancellationToken ct) => await Service.UpdateAsync(id, await Owner(ct), input, ct);
    [HttpPost("{id:guid}/state")]
    public async Task<SubscriptionView> State(Guid id, SubscriptionState input, CancellationToken ct) => await Service.StateAsync(id, await Owner(ct), input, false, ct);
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, [FromQuery] int revision, CancellationToken ct)
    {
        await Service.StateAsync(id, await Owner(ct), new(false, revision), true, ct);
        return NoContent();
    }
    [HttpGet("{id:guid}/history")]
    public async Task<SubscriptionExecution[]> History(Guid id, CancellationToken ct)
    {
        var owner = await Owner(ct);
        await Service.GetAsync(id, owner, ct);
        return await Store.HistoryAsync(id, owner, ct);
    }
    [HttpPost("drafts")]
    public async Task<Guid> Draft(SubscriptionDraft draft, SubscriptionDrafts drafts, CatalogService catalog, CancellationToken ct)
    {
        var owner = await Owner(ct);
        await catalog.ResolveAsync(draft.ReportId, ct);
        return drafts.Add(owner, draft);
    }

    [HttpGet("drafts/{key:guid}")]
    [HttpGet("drafts/{key:guid}/report/{revision:int}")]
    public async Task<SubscriptionDraft> ReadDraft(Guid key, [FromRoute] int? revision, SubscriptionDrafts drafts, CatalogService catalog, CancellationToken ct)
    {
        var draft = drafts.Get(await Owner(ct), key, revision);
        await catalog.ResolveAsync(draft.ReportId, ct);
        return draft;
    }

    [HttpPost("drafts/{key:guid}/report/{revision:int}")]
    public async Task<IActionResult> UpdateReportDraft(Guid key, int revision, SubscriptionDraft draft,
        SubscriptionDrafts drafts, CatalogService catalog, CancellationToken ct)
    {
        var owner = CurrentOwner();
        await catalog.ResolveAsync(draft.ReportId, ct);
        drafts.UpdateReport(owner, key, revision, draft);
        return NoContent();
    }

    [HttpPost("parameters")]
    public async Task<ParameterForm> Parameters(SubscriptionDefinition input, CancellationToken ct)
    {
        await Owner(ct);
        return await Service.PreviewParametersAsync(input, ct);
    }
    [HttpPost("schedule")]
    public async Task<object> Schedule(SubscriptionSchedule input, CancellationToken ct)
    {
        await Owner(ct);
        return new { nextDueUtc = Service.PreviewSchedule(input) };
    }
}
