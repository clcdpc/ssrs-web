using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Formatters;
using SsrsPortal.Services;

namespace SsrsPortal.Controllers;

internal sealed class SessionJsonOutputFormatter(SystemTextJsonOutputFormatter json) : IOutputFormatter
{
    public bool CanWriteResult(OutputFormatterCanWriteContext context) =>
        context.HttpContext.Features.Get<SessionLease>() != null && json.CanWriteResult(context);

    public async Task WriteAsync(OutputFormatterWriteContext context)
    {
        var http = context.HttpContext;
        var cancellation = http.Features.GetRequiredFeature<SessionLease>().Cancellation;
        var encoding = json.SelectCharacterEncoding(context);
        http.Response.ContentType = MediaType.ReplaceEncoding(context.ContentType, encoding);

        // Keep MVC's negotiation and JSON options. Both encodings must release the
        // session lease when cancellation interrupts a blocked response write.
        if (encoding.CodePage == Encoding.UTF8.CodePage)
        {
            // A cancelled first write must leave the response clean for the error middleware.
            await JsonSerializer.SerializeAsync(http.Response.Body, context.Object, json.SerializerOptions, cancellation);
            return;
        }
        await using var stream = Encoding.CreateTranscodingStream(http.Response.Body, encoding, Encoding.UTF8, leaveOpen: true);
        await JsonSerializer.SerializeAsync(stream, context.Object, json.SerializerOptions, cancellation);
        await stream.FlushAsync(cancellation);
    }
}
