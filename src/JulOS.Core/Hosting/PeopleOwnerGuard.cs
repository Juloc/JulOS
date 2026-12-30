using Base.Accounts;
using Base.Data;
using Base.Service;
using Base.Ui;
using Npgsql;

namespace JulOS.Hub;

/// <summary>
/// The middleware of the owner rule on the base's <c>/people</c> pages (<see cref="PeopleOwnerRule"/>, decisions 18 and 122, decision 131). The base has no hook before a change of a person (<c>IPersonChanged</c> comes after the commit and
/// <c>PeopleService</c> is sealed), so the guard stands in front of the pages, between <c>UseBase</c> and <c>MapBase</c>: a POST under <c>/people</c> that gives the role admin or touches the owner or an administrator is answered 403 for anybody
/// who is not the pinned owner, and the owner's own account is held to the same (no lowering of their role, no block, no deletion of themself), before the page, the "Really?" step or any service runs. The session is read the way a second process reads it (<see cref="SessionReader"/>: no rotation, no cookie). A body that is no small form is refused for
/// a person who is not the owner (the base's own limit for these pages is 4 kB). JulOS and the sign-in service both call it: what only the owner may do is the same at both doors.
/// </summary>
public static class PeopleOwnerGuard
{
    /// <summary>The longest form that the guard reads: the pages take 4 kB at most (<c>MaxBody</c>).</summary>
    public const int MaxForm = 8192;

    public static WebApplication UsePeopleOwnerRule(this WebApplication app)
    {
        var db = app.Services.GetRequiredService<NpgsqlDataSource>();
        var cookieApp = app.Services.GetRequiredService<AppId>();
        var reader = new SessionReader(db);
        app.Use(async (ctx, next) =>
        {
            var request = ctx.Request;
            if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method) || PeopleOwnerRule.StepOf(request.Path.Value ?? "") is not { } step)
            {
                await next(ctx);
                return;
            }

            // who asks: no session, no owner (the page answers a person who is not signed in, as it always did)
            var who = await reader.ResolveAsync(request, cookieApp, ctx.RequestAborted);
            if (who is null) { await next(ctx); return; }
            var owner = await db.ScalarAsync<bool>(PeopleOwnerRule.IsOwnerSql, ctx.RequestAborted, who.UserId);
            var self = step.Target == who.UserId;
            if (owner && !self) { await next(ctx); return; }          // the owner on any other account; on their own they are held to the rest of this method

            // the role the form asks for: read only here and only from a small form; what cannot be read is refused (never guessed)
            string? role = null;
            if (step.GivesRole)
            {
                if (!request.HasFormContentType || request.ContentLength is not { } length || length > MaxForm) { await Refuse(ctx); return; }
                request.EnableBuffering();
                var asked = (await request.ReadFormAsync(ctx.RequestAborted))["role"];
                // a role named twice: for another person it counts as the strongest (admin); for the owner's own account as the weakest (which of the two the page takes is not the guard's to guess)
                role = owner
                    ? asked.FirstOrDefault(v => !string.Equals(v?.Trim(), Roles.Admin, StringComparison.OrdinalIgnoreCase)) ?? asked.FirstOrDefault()
                    : asked.Any(v => string.Equals(v?.Trim(), Roles.Admin, StringComparison.OrdinalIgnoreCase)) ? Roles.Admin : asked.FirstOrDefault();
                if (request.Body.CanSeek) request.Body.Position = 0;
            }
            var powerful = false;
            if (!owner && step.Target is { } target)
            {
                var rows = await db.QueryAsync(PeopleOwnerRule.TargetSql, r => r.GetBoolean(0) || r.GetBoolean(1), ctx.RequestAborted, target);
                powerful = rows.Count == 1 && rows[0];
            }
            if (PeopleOwnerRule.Refuses(step, role, owner, powerful, self)) { await Refuse(ctx); return; }
            await next(ctx);
        });
        return app;
    }

    private static Task Refuse(HttpContext ctx) =>
        ctx.RequestServices.GetRequiredService<ErrorPages>().WriteAsync(ctx, 403, 0, "Only the owner may do this.");
}
