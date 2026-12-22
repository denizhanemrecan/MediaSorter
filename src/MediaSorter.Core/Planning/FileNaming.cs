using System.Globalization;
using System.Text;

namespace MediaSorter.Core.Planning;

public enum DateNameStyle
{
    DayFirst,
    LongMonth,
    YearFirst
}

public sealed record FileNaming(DateNameStyle Style = DateNameStyle.DayFirst, bool WithTime = true, string Text = "")
{
    public const int MaxTextLength = 40;

    public string NameFor(DateTime date, bool hasTime)
    {
        var day = date.ToString(DayFormat, CultureInfo.InvariantCulture);
        var time = WithTime && hasTime ? date.ToString(" HH.mm", CultureInfo.InvariantCulture) : "";
        return $"{SafeText} {day}{time}".TrimStart();
    }

    private string DayFormat => Style switch
    {
        DateNameStyle.LongMonth => "dd MMMM yyyy",
        DateNameStyle.YearFirst => "yyyy-MM-dd",
        _ => "dd MMM yyyy"
    };

    private string SafeText
    {
        get
        {
            var text = LayoutTemplate.Sanitize(Text.Normalize(NormalizationForm.FormC));
            if (text.Length <= MaxTextLength)
                return text;
            int end = char.IsHighSurrogate(text[MaxTextLength - 1]) ? MaxTextLength - 1 : MaxTextLength;
            return text[..end].TrimEnd('.', ' ');
        }
    }
}
