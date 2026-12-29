using System.Globalization;

namespace Scatto.Core;

/// <summary>Italiano se Windows è in italiano, altrimenti inglese. Si usa ovunque senza prefisso: vedi Directory.Build.props.</summary>
public static class Lang
{
    static readonly CultureInfo ItalianFormats = CultureInfo.GetCultureInfo("it-IT");

    /// <summary>Lo cambiano solo i test. Un testo non va mai in un campo statico: potrebbe nascere nella lingua sbagliata.</summary>
    public static bool Italian { get; internal set; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "it";

    public static string T(string italian, string english) => Italian ? italian : english;

    /// <summary>Un nome tra virgolette.</summary>
    public static string Quoted(string name) => T($"«{name}»", $"“{name}”");

    public static string Number(long number) => number.ToString("N0", Formats);

    /// <summary>In inglese valgono i formati scelti dall'utente in Windows: l'inglese lo usa chiunque.</summary>
    public static CultureInfo Formats => Italian ? ItalianFormats : CultureInfo.CurrentCulture;

    public static string ShortDate(DateTime date) => date.ToString(Italian ? "dd/MM/yyyy" : "d", FormatsFor(date));
    public static string ShortTime(DateTime date) => date.ToString(Italian ? "HH:mm" : "t", FormatsFor(date));

    /// <summary>Alcuni calendari coprono pochi anni: fuori da quelli, una data non si potrebbe scrivere.</summary>
    static CultureInfo FormatsFor(DateTime date) =>
        Formats.DateTimeFormat.Calendar is var calendar && date >= calendar.MinSupportedDateTime && date <= calendar.MaxSupportedDateTime ? Formats : CultureInfo.InvariantCulture;
}
