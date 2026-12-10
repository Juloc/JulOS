using Base.Ui;

namespace JulOS.Backup;

/// <summary>
/// The recovery key as it is shown ONCE: the text with a button that copies it and a link that downloads it as a small text file the SERVER wrote into the address (<see cref="Html.SetTextFile"/>), so the download works without script.
/// The key lives only in this answer; the answer is <c>no-store</c> and nothing keeps it. Stopgap: belongs in the base next to its <c>RecoveryCodesBox</c> (CODE-07), which is internal there; handed over to the base chief chat.
/// </summary>
public sealed class RecoveryKeyBox(string appName, string date, string key) : IComponent
{
    public const string FileName = "julos-recovery-key.txt";

    /// <summary>The text of the file: the name of the app, the date and the key, nothing else that is secret.</summary>
    public static string FileText(string appName, string date, string key) => $"{appName} recovery key\n{date}\n\n{key}\n";

    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("stack"u8); h.Class("s"u8);
        h.Open(Tag.Div); h.Class("line"u8);
        new CopyText(key, "backup.key_copy").Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("cluster"u8); h.Class("end"u8);
        h.Open(Tag.A); h.Class("btn"u8); h.Class("ghost"u8); h.Set(Attr.Download, FileName); h.SetTextFile(Attr.Href, FileText(appName, date, key));
        Icon.Write(ref h, "download");
        h.Open(Tag.Span); h.T("backup.key_download"); h.Close(Tag.Span);
        h.Close(Tag.A);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }
}
