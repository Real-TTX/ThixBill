using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ThixBill.Core.Billing;

namespace ThixBill.Core.Files;

/// <summary>Who took a number: the record, the computer, when (the content of a claim file, readable for people).</summary>
public sealed record NumberClaim(string Number, Guid RecordId, string Device, DateTimeOffset Time);

/// <summary>
/// The numbers of a library (<c>.thixbill/numbers/&lt;range&gt;/&lt;number&gt;</c>). A number is taken by making its file exclusively (<see cref="FileMode.CreateNew"/>):
/// the file system – also the SMB server of a NAS – lets exactly one computer make it, so two computers that issue at the same moment never get the same
/// number; the second one takes the next. The files stay forever (a given number is never given again); the counter of a period is the highest number of
/// the pattern that has a file or stands on a document.
/// </summary>
public static class NumberClaims
{
    public const string InvoiceRange = "rechnungen";
    public const string QuoteRange = "angebote";
    public const string CustomerRange = "kunden";
    public const string RecurringRange = "serien";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Takes the next number of the pattern for <paramref name="date"/>: above every claim of the period and every number of <paramref name="inUse"/> (numbers on
    /// documents that came without a claim, e.g. copied in by hand).
    /// </summary>
    public static string Claim(string root, string range, string pattern, DateOnly date, Guid recordId, string device, IEnumerable<string> inUse, DateTimeOffset now)
    {
        var directory = Path.Combine(LibraryLayout.NumbersDirectory(root), range);
        Directory.CreateDirectory(directory);
        var counter = CounterRegex(pattern, date);
        var highest = 0L;
        foreach (var name in Directory.EnumerateFiles(directory).Select(Path.GetFileName).Concat(inUse))
        {
            if (name is not null && counter.Match(name) is { Success: true } match && long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            {
                highest = Math.Max(highest, value);
            }
        }

        for (var next = highest + 1; next < highest + 10_000; next++)
        {
            var number = NumberPattern.Format(pattern, date, next);
            var path = Path.Combine(directory, LibraryLayout.SafeName(number, Guid.Empty));
            try
            {
                using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                stream.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new NumberClaim(number, recordId, device, now), Options) + "\n"));
                return number;
            }
            catch (IOException) when (File.Exists(path))
            {
                // another computer took it a moment ago: the next one
            }
        }

        throw new IOException($"Für das Muster „{pattern}“ ist keine Nummer mehr frei.");
    }

    /// <summary>Gives a number back that was taken for a document which then could not be written (the claim of that record only).</summary>
    public static void Release(string root, string range, string number, Guid recordId)
    {
        var path = Path.Combine(LibraryLayout.NumbersDirectory(root), range, LibraryLayout.SafeName(number, Guid.Empty));
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<NumberClaim>(File.ReadAllText(path)) is { } claim && claim.RecordId == recordId)
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // the number stays taken: a gap, never a number given twice
        }
    }

    /// <summary>The numbers of the pattern for a date: the text around the counter as it is, the counter as digits.</summary>
    public static Regex CounterRegex(string pattern, DateOnly date)
    {
        var marker = NumberPattern.Format(pattern, date, 0);
        var counterToken = Regex.Match(pattern, @"\{N+\}").Value;
        var width = counterToken.Length - 2;
        var before = NumberPattern.Format(pattern[..pattern.IndexOf(counterToken, StringComparison.Ordinal)], date, 0);
        var after = marker[(before.Length + width)..];
        return new Regex("^" + Regex.Escape(before) + @"(\d+)" + Regex.Escape(after) + "$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    }
}
