using Base.Ui;

namespace JulOS.Start;

/// <summary>A row of <see cref="ChoiceChecks"/>: the value it posts, its title (the data's own word) and the line under it (a component, so the person's language is the writer's), and whether it starts ticked.</summary>
public readonly record struct ChoiceCheck(string Value, string Title, IComponent? Line = null, bool On = false);

/// <summary>
/// STOPGAP until the base has it: the base's <c>ChoiceTiles</c> are radio tiles of two to four, its <c>CheckList</c> is a list of one-line boxes, and the guided setup's step "apps" needs several tiles with a title and a line that are ticked, as many as the store has. These are the
/// same classes (<c>choices</c>, <c>choice</c>, <c>choice-title</c>, <c>choice-line</c>), so the kit's own style tints a ticked tile (<c>.choice:has(input:checked)</c>); the boxes share ONE name and are real check boxes, so it works without script, with a keyboard and with a screen reader.
/// Reported to the base chief with the finish of this slice (C-14): when the base has a multiple choice with a line, this is replaced by it.
/// </summary>
public sealed class ChoiceChecks(string name, string labelKey, FormState state, ChoiceCheck[] rows) : IComponent
{
    /// <summary>The ticked values of a posted group, each checked against the rows that were offered, in the order of the rows, once each; a value no row offers is no tick.</summary>
    public static IReadOnlyList<string> Read(FormData form, string name, IReadOnlyList<ChoiceCheck> allowed)
    {
        var posted = form.GetAll(name);
        return [.. allowed.Where(a => posted.Contains(a.Value)).Select(a => a.Value)];
    }

    public void Write(ref Html h)
    {
        var entered = state.Values(name, null);
        var posted = state.Entered;
        var error = state.Error(name);
        var id = "f-" + name;
        h.Open(Tag.Div); h.Class("field"u8); if (error is not null) h.Class("invalid"u8);
        h.Open(Tag.Span); h.Class("field-label"u8); h.T(labelKey); h.Close(Tag.Span);
        h.Open(Tag.Div); h.Class("choices"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, labelKey);
        if (error is not null) { h.Set(Attr.AriaInvalid, "true"); h.Set(Attr.AriaDescribedBy, id + "-error"); }
        foreach (var row in rows)
        {
            var on = posted ? entered.Contains(row.Value) : row.On;
            h.Open(Tag.Label); h.Class("choice"u8);
            h.Open(Tag.Input); h.Set(Attr.Type, "checkbox"); h.Set(Attr.NameOf, name); h.Set(Attr.Value, row.Value); if (on) h.Flag(Attr.Checked);
            h.Open(Tag.Span); h.Class("choice-title"u8); h.Text(row.Title); h.Close(Tag.Span);
            if (row.Line is { } line) { h.Open(Tag.Span); h.Class("choice-line"u8); line.Write(ref h); h.Close(Tag.Span); }
            h.Close(Tag.Label);
        }
        h.Close(Tag.Div);
        if (error is not null)
        {
            var key = "form.error." + error;
            if (!h.Texts.Has(key)) key = "form.error.invalid";
            h.Open(Tag.P); h.Class("field-error"u8); h.Set(Attr.Id, id + "-error"); Icon.Write(ref h, Ic.Alert);
            h.Open(Tag.Span); h.T(key); h.Close(Tag.Span);
            h.Close(Tag.P);
        }
        h.Close(Tag.Div);
    }
}
