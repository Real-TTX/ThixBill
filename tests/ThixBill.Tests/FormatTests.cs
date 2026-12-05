using ThixBill.Core.Billing;
using ThixBill.Core.Documents;
using ThixBill.Core.Files;
using ThixBill.Core.Models;

namespace ThixBill.Tests;

/// <summary>The library format (names, numbers, journals) and the arithmetic of documents, without a library.</summary>
public sealed class FormatTests
{
    [Fact]
    public void Paths_follow_what_a_record_is()
    {
        var date = new DateOnly(2026, 12, 5);
        var id = Guid.Parse("1a2b3c4d-0000-0000-0000-000000000000");
        Assert.Equal("Kunden/K-0007 Beispiel GmbH.json", LibraryLayout.PathOf(new Customer { Number = "K-0007", Name = "Beispiel GmbH" }));
        Assert.Equal("Rechnungen/2026/RE-2026-0001 Müller & Söhne.json",
            LibraryLayout.PathOf(new BillDocument { Number = "RE-2026-0001", Status = DocumentStatus.Open, Date = date, Recipient = new Recipient { Name = "Müller & Söhne" } }));
        Assert.Equal("Rechnungen/Entwürfe/2026-12-05 Beispiel 1a2b3c.json",
            LibraryLayout.PathOf(new BillDocument { Id = id, Date = date, Recipient = new Recipient { Name = "Beispiel" } }));
        Assert.Equal("Angebote/2026/AN-2026-0003 Stadt.json",
            LibraryLayout.PathOf(new BillDocument { Type = DocumentType.Quote, Number = "AN-2026-0003", Status = DocumentStatus.Accepted, Date = date, Recipient = new Recipient { Name = "Stadt" } }));
        Assert.Equal("Ausgaben/2026/2026-12-05 Telekom.json", LibraryLayout.PathOf(new Expense { Date = date, Supplier = "Telekom" }));
        Assert.Equal("Ausgaben/2026/2026-12-05 Telekom - Beleg 2.pdf", LibraryLayout.ReceiptPathOf("Ausgaben/2026/2026-12-05 Telekom.json", 2, ".PDF"));
        Assert.Equal("Rechnungen/2026/RE-2026-0001 Beispiel.pdf", LibraryLayout.PdfOf("Rechnungen/2026/RE-2026-0001 Beispiel.json"));
    }

    [Theory]
    [InlineData("A/B: C*?", "A B C")]
    [InlineData("Ende.  ", "Ende")]
    [InlineData("  ", "00000000")]
    [InlineData("Tab\tund\nZeile", "Tab und Zeile")]
    public void Names_are_safe_on_every_file_system(string text, string expected) => Assert.Equal(expected, LibraryLayout.SafeName(text, Guid.Empty));

    [Fact]
    public void The_counter_of_a_pattern_is_read_from_the_numbers_of_its_period()
    {
        var regex = NumberClaims.CounterRegex("RE-{YYYY}-{NNNN}", new DateOnly(2026, 5, 1));
        Assert.Equal("0017", regex.Match("RE-2026-0017").Groups[1].Value);
        Assert.DoesNotMatch(regex, "RE-2025-0017");
        var monthly = NumberClaims.CounterRegex("{YY}{MM}-{NNN}", new DateOnly(2026, 5, 1));
        Assert.Matches(monthly, "2605-004");
        Assert.DoesNotMatch(monthly, "2604-004");
        Assert.Equal("2026-05", NumberPattern.PeriodKey("{YYYY}{MM}{NN}", new DateOnly(2026, 5, 1)));
        Assert.NotNull(NumberPattern.Problem("RE-{YYYY}"));
        Assert.Null(NumberPattern.Problem("K-{NNNN}"));
    }

    [Fact]
    public void A_claim_in_another_period_does_not_count_and_a_released_number_is_free_again()
    {
        var root = Path.Combine(Path.GetTempPath(), "thixbill-claims-" + Guid.NewGuid().ToString("N"));
        try
        {
            var owner = Guid.NewGuid();
            var first = NumberClaims.Claim(root, "r", "RE-{YYYY}-{NNNN}", new DateOnly(2025, 12, 31), owner, "A", [], DateTimeOffset.Now);
            var second = NumberClaims.Claim(root, "r", "RE-{YYYY}-{NNNN}", new DateOnly(2026, 1, 1), owner, "A", ["RE-2026-0009"], DateTimeOffset.Now);
            Assert.Equal("RE-2025-0001", first);
            Assert.Equal("RE-2026-0010", second);
            NumberClaims.Release(root, "r", second, Guid.NewGuid());
            Assert.Equal("RE-2026-0011", NumberClaims.Claim(root, "r", "RE-{YYYY}-{NNNN}", new DateOnly(2026, 1, 2), owner, "A", [], DateTimeOffset.Now));
            NumberClaims.Release(root, "r", "RE-2026-0011", owner);
            Assert.Equal("RE-2026-0011", NumberClaims.Claim(root, "r", "RE-{YYYY}-{NNNN}", new DateOnly(2026, 1, 2), owner, "A", [], DateTimeOffset.Now));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Tax_is_worked_out_once_per_rate()
    {
        var totals = InvoiceMath.Totals([new LineAmounts(3, 0.333m, 19m), new LineAmounts(1, 10m, 7m), new LineAmounts(2, 5.555m, 19m)]);
        Assert.Equal(22.11m, totals.Net);
        Assert.Equal([19m, 7m], totals.Taxes.Select(group => group.Rate));
        Assert.Equal(2.30m, totals.Taxes[0].Tax);
        Assert.Equal(0.70m, totals.Taxes[1].Tax);
        Assert.Equal(25.11m, totals.Gross);
        Assert.Equal(22.11m, InvoiceMath.Totals([new LineAmounts(3, 0.333m, 19m), new LineAmounts(1, 10m, 7m), new LineAmounts(2, 5.555m, 19m)], taxExempt: true).Gross);
    }

    [Fact]
    public void Series_count_every_date_from_the_start()
    {
        var anchor = new DateOnly(2026, 1, 31);
        Assert.Equal([new DateOnly(2026, 1, 31), new DateOnly(2026, 2, 28), new DateOnly(2026, 3, 31)], Recurrence.Upcoming(anchor, RecurrenceInterval.Monthly, anchor, 3));
        Assert.Equal((new DateOnly(2026, 2, 28), new DateOnly(2026, 3, 30)), Recurrence.Period(anchor, RecurrenceInterval.Monthly, new DateOnly(2026, 2, 28)));
    }

    [Theory]
    [InlineData("1.200,50", 1200.50)]
    [InlineData("1200,5", 1200.5)]
    [InlineData("12.5", 12.5)]
    [InlineData("1.200", 1200)]
    [InlineData("1 200,00 €", 1200)]
    public void Amounts_are_read_as_people_type_them(string text, double expected)
    {
        Assert.True(Amount.TryParse(text, out var value));
        Assert.Equal((decimal)expected, value);
    }

    [Fact]
    public void The_texts_of_a_document_fill_their_placeholders()
    {
        Assert.Equal("Bitte zahlen Sie sofort.", DocumentTexts.Expand("Bitte zahlen Sie innerhalb von {Days} Tagen.", 0, null));
        Assert.Equal("Bitte zahlen Sie innerhalb von 1 Tag.", DocumentTexts.Expand("Bitte zahlen Sie innerhalb von {Days} Tagen.", 1, null));
        Assert.Equal("Fällig am 19.12.2026 (14 Tage).", DocumentTexts.Expand("Fällig am {DueDate} ({Tage} Tage).", 14, new DateOnly(2026, 12, 19)));
        Assert.Equal("Gültig bis 04.01.2027.", DocumentTexts.ExpandQuote("Gültig bis {ValidUntil}.", new DateOnly(2027, 1, 4)));
    }

    [Fact]
    public void The_footer_leaves_out_what_the_company_does_not_have()
    {
        var columns = DocumentFooter.Columns(new Company { Name = "Nordlicht", Street = "Hafenstraße 12", PostalCode = "20457", City = "Hamburg", Iban = "DE02 1203", TaxNumber = "22/815" });
        Assert.Equal(3, columns.Count);
        Assert.Equal(["Nordlicht", "Hafenstraße 12", "20457 Hamburg"], columns[0]);
        Assert.Equal(["IBAN DE02 1203"], columns[1]);
        Assert.Equal(["Steuernummer 22/815"], columns[2]);
    }

    [Fact]
    public void Journals_are_one_file_per_computer_and_only_whole_lines_are_read()
    {
        var root = Path.Combine(Path.GetTempPath(), "thixbill-journal-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            var anna = Guid.NewGuid();
            var ben = Guid.NewGuid();
            var id = Guid.NewGuid();
            LibraryJournal.Append(root, ben, [new JournalEntry { Time = DateTimeOffset.Now, Change = JournalChange.Saved, Path = "Kunden/a.json", Id = id, Device = "BEN" }]);
            File.AppendAllText(LibraryJournal.FileOf(root, ben), "{\"t\":\"2026-");
            var (entries, offsets) = LibraryJournal.ReadNew(root, anna, new Dictionary<string, long>());
            Assert.Single(entries);
            Assert.Empty(LibraryJournal.ReadNew(root, anna, offsets).Entries);
            Assert.Empty(LibraryJournal.ReadNew(root, ben, new Dictionary<string, long>()).Entries);
            Assert.Single(LibraryJournal.HistoryOf(root, id));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
