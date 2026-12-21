using System.Globalization;

namespace Base.Ui;

/// <summary>
/// The month under the notices in the popover of the taskbar's clock (decision 817): the weeks of the current month in the person's zone, Monday first, today marked. A real table, written by the server; it holds no entries (the
/// calendar app has its own page), it is for "what day is it". The words are the base's own (<c>fmt.weekday.n</c>, <c>fmt.month.n</c>).
/// </summary>
internal static class DeskCalendar
{
    public static void Write(ref Html h)
    {
        var now = TimeZoneInfo.ConvertTime(h.Context.Now, h.Context.Zone);
        var today = DateOnly.FromDateTime(now.DateTime);
        var first = new DateOnly(today.Year, today.Month, 1);
        var lead = ((int)first.DayOfWeek + 6) % 7;                        // Monday first
        var days = DateTime.DaysInMonth(today.Year, today.Month);
        var weeks = (lead + days + 6) / 7;
        h.Open(Tag.Section); h.Class("d-cal"u8); h.AttrT(Attr.AriaLabel, "desk.calendar");
        h.Open(Tag.H3); h.Class("d-cal-t"u8); h.T("fmt.month." + today.Month.ToString(CultureInfo.InvariantCulture)); h.Text(" "); h.Text(today.Year.ToString(CultureInfo.InvariantCulture)); h.Close(Tag.H3);
        h.Open(Tag.Table); h.Class("d-calt"u8);
        h.Open(Tag.Thead); h.Open(Tag.Tr);
        for (var i = 1; i <= 7; i++) { h.Open(Tag.Th); h.Set(Attr.Scope, "col"); h.T("fmt.weekday." + i.ToString(CultureInfo.InvariantCulture)); h.Close(Tag.Th); }
        h.Close(Tag.Tr); h.Close(Tag.Thead);
        h.Open(Tag.Tbody);
        for (var w = 0; w < weeks; w++)
        {
            h.Open(Tag.Tr);
            for (var i = 0; i < 7; i++)
            {
                var n = w * 7 + i - lead + 1;
                h.Open(Tag.Td);
                if (n >= 1 && n <= days)
                {
                    if (n == today.Day) { h.Class("today"u8); h.Set(Attr.AriaCurrent, "date"); }
                    h.Number(n);
                }
                h.Close(Tag.Td);
            }
            h.Close(Tag.Tr);
        }
        h.Close(Tag.Tbody); h.Close(Tag.Table);
        h.Close(Tag.Section);
    }
}
