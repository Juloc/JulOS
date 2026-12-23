using System.Text.RegularExpressions;

namespace JulOS.People;

/// <summary>
/// The old addresses of the people lead to the people app: the base's list, person page, "add person" and member's invitation, and JulOS's former <c>/invite</c>. A redirect only (the page it leads to checks who may see it); the base's dialogs under
/// <c>/people/{id}/...</c> (block, delete, history, role, new link) stay, and they return through here. <c>/invite/&lt;token&gt;</c> is the link a person was sent and is untouched.
/// </summary>
public static partial class PeopleRedirects
{
    [GeneratedRegex("^/people/([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Person();

    /// <summary>Where a visit to <paramref name="path"/> goes, or null when it stays. Pure.</summary>
    public static string? To(string path) => path switch
    {
        "/people" => "/persons",
        "/people/new" or "/people/invite" or "/invite" => "/persons/invite",
        _ => Person().Match(path) is { Success: true } m ? "/persons/" + m.Groups[1].Value : null,
    };

    public static Task Run(HttpContext ctx, RequestDelegate next)
    {
        if (HttpMethods.IsGet(ctx.Request.Method) && To(ctx.Request.Path.Value ?? "") is { } to)
        {
            ctx.Response.StatusCode = StatusCodes.Status303SeeOther;
            ctx.Response.Headers.Location = to;
            return Task.CompletedTask;
        }
        return next(ctx);
    }
}
