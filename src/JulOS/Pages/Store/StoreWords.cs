using Base.Ui;

namespace JulOS.Store;

/// <summary>
/// What the docker app says in two languages, picked for the language of the page: the one place (C-14), for the name of an app (<c>labels</c>) and the reason of a failed job. The language is the person's own, else the browser's, as the page's texts are. A name is only
/// ever shown: an app is recognised by its id alone, and what a job or a link stores is the plain <c>label</c>.
/// </summary>
internal static class StoreWords
{
    public static string LanguageOf(TextCatalog texts, PageContext c) => texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage).Language;

    /// <summary>The name in this language; null when the docker app gave none for it: the plain label stands then, never the other language.</summary>
    public static string? Name(AppSummary? labels, string language) => language == "de" ? labels?.De : labels?.En;

    public static DockerApp In(this DockerApp app, string language) => app with { Label = Name(app.Labels, language) ?? app.Label };

    public static InstallRow In(this InstallRow row, string language, AppSummary? labels = null) => row with { Label = Name(labels, language) ?? row.Label, Why = row.Reason?.For(language) };

    public static StoreView In(this StoreView view, string language)
    {
        InstallRow Row(InstallRow r) => r.In(language, view.Apps.FirstOrDefault(a => a.Id == r.App)?.Labels);
        return view with
        {
            Apps = [.. view.Apps.Select(a => a with { Label = Name(a.Labels, language) ?? a.Label })],
            Recent = [.. view.Recent.Select(Row)],
            Running = view.Running is null ? null : [.. view.Running.Select(Row)],
        };
    }

    public static ProposalView In(this ProposalView view, string language) =>
        view with { Label = Name(view.Labels, language) ?? view.Label, History = view.History is null ? null : [.. view.History.Select(r => r.In(language, view.Labels))] };
}
