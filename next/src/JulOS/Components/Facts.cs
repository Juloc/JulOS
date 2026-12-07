using Base.Ui;

namespace JulOS;

/// <summary>
/// A list of facts, name at the left and value at the right, drawn by the base's own <c>facts</c> classes (the same markup the base writes for the facts of a person). STOPGAP: belongs in the base (CODE-07), whose own copies (<c>Values</c>, and the private <c>Facts</c> of
/// the person page) are internal; the base chief chat is told with the report of step 3c. When the base has a public part, switch to it and remove this.
/// </summary>
public sealed class Facts(params (string KeyText, IComponent Value)[] facts) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Dl); h.Class("facts"u8);
        foreach (var (k, v) in facts)
        {
            h.Open(Tag.Dt); h.T(k); h.Close(Tag.Dt);
            h.Open(Tag.Dd); v.Write(ref h); h.Close(Tag.Dd);
        }
        h.Close(Tag.Dl);
    }
}
