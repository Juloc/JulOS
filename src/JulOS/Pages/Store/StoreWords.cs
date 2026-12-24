using Base.Ui;

namespace JulOS.Store;

/// <summary>What the docker app says in two languages, picked for the language of the page: the one place (C-14). The language is the person's own, else the browser's, as the page's texts are.</summary>
internal static class StoreWords
{
    public static string LanguageOf(TextCatalog texts, PageContext c) => texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage).Language;

    public static InstallRow In(this InstallRow row, string language) => row with { Why = row.Reason?.For(language) };

    public static StoreView In(this StoreView view, string language) =>
        view with { Recent = [.. view.Recent.Select(r => r.In(language))], Running = view.Running is null ? null : [.. view.Running.Select(r => r.In(language))] };

    public static ProposalView In(this ProposalView view, string language) => view with { History = view.History is null ? null : [.. view.History.Select(r => r.In(language))] };
}
