using System.Text;
using SsrsPortal.Core;
using SsrsPortal.Services;
using SsrsPortal.Soap;

namespace SsrsPortal.Subscriptions;

public sealed record PreparedSubscriptionReport(string Name, string? Link, RenderOutput? Attachment);
public interface ISubscriptionReportRunner
{
    Task<PreparedSubscriptionReport> PrepareAsync(SubscriptionDefinition definition, CancellationToken ct);
}

public sealed class SubscriptionReportRunner(CatalogService catalog, ParameterService parameters, SsrsClient soap,
    SubscriptionOptions options, PortalOptions portal) : ISubscriptionReportRunner
{
    public async Task<(CatalogReport Report, string? Link, ParameterValue[] Effective)> ResolveAsync(SubscriptionDefinition definition, CancellationToken ct)
    {
        var report = await catalog.ResolvePathAsync(definition.ReportPath, ct);
        var explicitValues = definition.Parameters.Where(p => !p.Value.UseDefault)
            .ToDictionary(p => p.Key, p => p.Value.Values, StringComparer.Ordinal);
        var resolved = await parameters.ResolveSubscriptionAsync(report, new(explicitValues, Initial: true), ct);
        if (definition.Parameters.Keys.Any(k => !resolved.Form.Fields.Any(f => f.Name == k)))
        { throw new SubscriptionValidationException("A subscription input is hidden or no longer available."); }
        string? link = null;
        if (definition.Delivery != "attachment")
        {
            // DefaultValuesQueryBased describes queries only. A non-query default
            // can still be an expression such as Now() or User!UserID. Management
            // metadata cannot establish that any hidden default is a literal.
            if (resolved.Metadata.Any(p => p.Hidden))
            { throw new SubscriptionValidationException("This report has internal inputs whose defaults cannot be reproduced safely in a link. Choose attachment only."); }
            link = Link(report, resolved.Form.Values);
        }
        return (report, link, resolved.ExecutionValues);
    }
    internal string Link(CatalogReport report, Dictionary<string, string?[]> values)
    {
        var pairs = new List<string>();
        foreach (var (name, selections) in values)
        {
            foreach (var value in selections)
            {
                pairs.Add(Uri.EscapeDataString(name + (value == null ? ":isnull" : "")) + "=" + Uri.EscapeDataString(value ?? "true"));
            }
        }
        var query = string.Join('&', pairs);
        var target = ReportUrl.For(report) + (query.Length == 0 ? "" : "?" + query);
        if (Encoding.UTF8.GetByteCount(query) > portal.MaxReportLinkQueryBytes || Encoding.UTF8.GetByteCount(target) > portal.MaxReportLinkUrlBytes)
        { throw new SubscriptionValidationException("The resolved report link exceeds the configured URL limit. Choose attachment only or fewer inputs."); }
        var parsed = ReportLinkQuery.Parse(query, portal);
        if (parsed.Errors.Length > 0 || parsed.Values.Count != values.Count ||
            values.Any(p => !parsed.Values.TryGetValue(p.Key, out var selected) || !selected.SequenceEqual(p.Value)))
        {
            throw new SubscriptionValidationException("These inputs cannot be reproduced in a report link. Choose fewer or shorter inputs, or attachment only.", "report-link-inputs");
        }
        return options.PortalBaseUrl.TrimEnd('/') + target;
    }
    public async Task<PreparedSubscriptionReport> PrepareAsync(SubscriptionDefinition definition, CancellationToken ct)
    {
        var resolved = await ResolveAsync(definition, ct);
        await catalog.ResolvePathAsync(definition.ReportPath, ct);
        var info = await soap.LoadAsync(resolved.Report.Path, ct);
        if (info.CredentialsRequired) { throw new PortalException("credentials", 400); }
        var executionId = info.ExecutionId;
        if (resolved.Effective.Length > 0) { info = await soap.SetAsync(executionId, resolved.Effective, ct); }
        if (info.ExecutionId != executionId || info.CredentialsRequired || info.ParametersRequired) { throw new PortalException("values", 400); }
        RenderOutput? attachment = null;
        if (definition.Delivery != "link")
        {
            var format = OutputFormat.All[definition.Format];
            attachment = await soap.RenderAsync(executionId, format.Soap, 1, ct, includeFailureContent: false);
            ExecutionService.ValidateExport(attachment, format);
            if (attachment.Bytes.Length > options.MaxAttachmentBytes) { throw new SubscriptionValidationException("The report attachment exceeds the configured email limit."); }
        }
        await catalog.ResolvePathAsync(definition.ReportPath, ct);
        return new(resolved.Report.Name, resolved.Link, attachment);
    }
}
