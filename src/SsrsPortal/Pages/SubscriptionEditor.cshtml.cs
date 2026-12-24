using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SsrsPortal.Core;
using SsrsPortal.Services;
using SsrsPortal.Subscriptions;

namespace SsrsPortal.Pages;

public sealed class SubscriptionEditorModel(SubscriptionOptions options, CatalogService catalog,
    SubscriptionService service, SubscriptionDrafts drafts) : PageModel
{
    public CatalogReport Report { get; private set; } = null!;
    public BreadcrumbNavigation Breadcrumbs { get; private set; } = new([]);
    public Guid Key { get; private set; }
    public bool Editing { get; private set; }
    public string? Email { get; private set; }

    public async Task<IActionResult> OnGetAsync(string mode, Guid key, CancellationToken ct)
    {
        if (!options.Enabled || mode is not ("new" or "edit")) { return NotFound(); }
        Key = key;
        Editing = mode == "edit";
        var owner = SubscriptionOwner.FromPrincipal(User);
        Email = owner.UserEmail;
        var reportId = Editing
            ? (await catalog.ResolvePathAsync((await service.GetAsync(key, owner, ct)).Definition.ReportPath, ct)).Id
            : drafts.Get(owner, key).ReportId;
        (Report, Breadcrumbs) = await catalog.WorkspaceAsync(reportId, ct);
        return Page();
    }
}
