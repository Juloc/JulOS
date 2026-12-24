using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Service;
using Base.Web;

namespace JulOS.Tests;

/// <summary>
/// What a browser does after the callback of a sign-in through the hub. For a person the app does not know yet the callback sets no session and leads to <see cref="HubPaths.Continue"/> with the cookie of the waiting sign-in, and that door
/// makes the person and the session (an app that does not ask, <c>BaseAppOptions.HubAsksFirst</c>, and no proof of an older account: nobody is asked). A person the app knows gets the session at the callback.
/// </summary>
internal static class HubAnswer
{
    /// <summary>Gives the app's session cookie (<c>name=value</c>, or null when none was made) and whether the sign-in went through the continue door.</summary>
    public static async Task<(string? Session, bool Continued)> FinishAsync(HttpClient app, string appId, HttpResponseMessage callback, string flowCookie)
    {
        var sessionName = Cookies.SessionName(new AppId(appId), https: true) + "=";
        var jar = new Dictionary<string, string>();
        string? Session(HttpResponseMessage response)
        {
            string? session = null;
            if (!response.Headers.TryGetValues("Set-Cookie", out var all)) return null;
            foreach (var line in all)
            {
                var pair = line.Split(';')[0];
                var (name, value) = (pair[..pair.IndexOf('=')], pair[(pair.IndexOf('=') + 1)..]);
                if (value.Length == 0 || line.Contains("max-age=0", StringComparison.OrdinalIgnoreCase)) jar.Remove(name);
                else jar[name] = value;
                if (pair.StartsWith(sessionName) && value.Length > 0) session = pair;
            }
            return session;
        }

        jar[flowCookie.Split('=', 2)[0]] = flowCookie.Split('=', 2)[1];
        var made = Session(callback);
        var moved = Regex.Match(await callback.Content.ReadAsStringAsync(), "http-equiv=\"refresh\" content=\"0;url=([^\"]*)\"");
        if (!moved.Success || moved.Groups[1].Value != HubPaths.Continue) return (made, false);
        Assert.Null(made);          // no session before the continue door
        using var request = new HttpRequestMessage(HttpMethod.Get, HubPaths.Continue);
        request.Headers.Add("Cookie", string.Join("; ", jar.Select(c => c.Key + "=" + c.Value)));
        request.Headers.Add("Accept", "text/html");
        using var next = await app.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);          // on into the app, not to the question of /sign-in/join
        return (Session(next), true);
    }
}
