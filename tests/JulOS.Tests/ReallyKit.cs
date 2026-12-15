using System.Net;
using System.Text.RegularExpressions;

namespace JulOS.Tests;

/// <summary>
/// "Really?" of a critical step as a test sees it (AUTH-15, base decision 762): a post to a service with a <c>StepUp</c> that no press confirmed is answered with the same page and the question; the press posts the
/// form of the question (its hidden fields, the purpose in <c>_confirms</c> and the session's form token). The same two checks as the base's own kit (<c>IsReally</c>, <c>PressReallyAsync</c>), for the hosts of these tests.
/// </summary>
internal static partial class ReallyKit
{
    /// <summary>Whether an answer is the question of a critical step: the same page, status 200, the form of the question, no redirect.</summary>
    public static bool IsReally(HttpStatusCode status, string html) => status == HttpStatusCode.OK && html.Contains("id=\"really-form\"", StringComparison.Ordinal);

    /// <summary>The address and the fields of the form of the question, as the browser posts them (the token the form writes included).</summary>
    public static (string Action, (string, string)[] Fields) Question(string html)
    {
        var form = FormOf().Match(html);
        Assert.True(form.Success, "the answer holds no question (no form with id really-form)");
        var action = WebUtility.HtmlDecode(ActionOf().Match(form.Value).Groups[1].Value);
        var fields = InputOf().Matches(form.Groups[1].Value)
            .Select(m => (Name: Attr(m.Value, "name"), Value: Attr(m.Value, "value")))
            .Where(f => f.Name.Length > 0)
            .ToArray();
        return (action, fields);
    }

    /// <summary>The purpose a question is for (its <c>_confirms</c> field).</summary>
    public static string PurposeOf(string html) => Question(html).Fields.FirstOrDefault(f => f.Item1 == "_confirms").Item2 ?? "";

    private static string Attr(string tag, string name) => WebUtility.HtmlDecode(Regex.Match(tag, " " + name + "=\"([^\"]*)\"").Groups[1].Value);

    [GeneratedRegex("<form[^>]*id=\"really-form\"[^>]*>(.*?)</form>", RegexOptions.Singleline)]
    private static partial Regex FormOf();

    [GeneratedRegex("action=\"([^\"]*)\"")]
    private static partial Regex ActionOf();

    [GeneratedRegex("<input[^>]*>")]
    private static partial Regex InputOf();
}
