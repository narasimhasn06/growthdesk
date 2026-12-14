namespace GrowthDesk.Crm.Api.Intake;

/// Maps CSV columns to lead fields by their header. Covers a Follow Up Boss people export (First Name,
/// Last Name, Email 1, Phone 1, Stage, Lead Source, Assigned To, Tags, Background), a Google Contacts export
/// (E-mail 1 - Value, Phone 1 - Value, Organization 1 - Name) and plain Google Sheets headers (Name, Email, Phone).
public static class ImportMapping
{
    public const int MaxRows = 1000;

    private static readonly (string Field, string[] Headers)[] Columns =
    [
        ("First name", ["First Name", "Firstname", "First", "Given Name"]),
        ("Last name", ["Last Name", "Lastname", "Last", "Surname", "Family Name"]),
        ("Name", ["Name", "Full Name", "Contact Name", "Contact"]),
        ("Email", ["Email", "Email 1", "Email Address", "E-mail", "Primary Email", "E-mail 1 - Value", "Email 1 - Value"]),
        ("Phone", ["Phone", "Phone 1", "Phone Number", "Mobile", "Mobile Phone", "Cell", "Phone 1 - Value", "Telephone"]),
        ("Company", ["Company", "Company Name", "Organization", "Organisation", "Organization 1 - Name"]),
        ("Tags", ["Tags", "Tag", "Labels"]),
        ("Stage", ["Stage", "Status", "Lead Stage", "Lead Status"]),
        ("Pipeline", ["Pipeline"]),
        ("Source", ["Source", "Lead Source"]),
        ("Assigned to", ["Assigned To", "Assigned Agent", "Owner", "Agent"]),
        ("Title", ["Lead Title", "Deal", "Deal Name", "Opportunity"]),
        ("Value", ["Value", "Deal Value", "Price", "Budget", "Amount"]),
        ("Notes", ["Notes", "Background", "Message", "Description", "Comments"]),
    ];

    public sealed record Mapped(IReadOnlyList<IntakeLead> Leads, IReadOnlyList<string> MappedColumns, IReadOnlyList<string> IgnoredColumns);

    public static Mapped Read(CsvTable table)
    {
        if (table.Rows.Count > MaxRows)
            throw new FormatException($"The file has {table.Rows.Count} rows; import up to {MaxRows} at a time.");

        var index = Columns.ToDictionary(c => c.Field, c => table.Column(c.Headers));
        if (index["Email"] < 0 && index["Phone"] < 0)
            throw new FormatException("No Email or Phone column found. Name the columns Email and Phone (or Email 1, Phone 1).");
        if (index["First name"] < 0 && index["Name"] < 0 && index["Email"] < 0)
            throw new FormatException("No name column found. Use First Name and Last Name, or Name.");

        var used = index.Where(kv => kv.Value >= 0).ToDictionary(kv => kv.Value, kv => kv.Key);
        var mapped = used.OrderBy(kv => kv.Key).Select(kv => $"{table.Headers[kv.Key]} → {kv.Value}").ToList();
        var ignored = table.Headers.Where((_, i) => !used.ContainsKey(i)).Where(h => h.Length > 0).ToList();

        string? Cell(string[] row, string field)
        {
            var i = index[field];
            if (i < 0 || i >= row.Length) return null;
            var v = row[i].Trim();
            return v.Length == 0 ? null : v.Length > 2000 ? v[..2000] : v;
        }

        var leads = table.Rows
            .Where(r => r.Any(c => c.Trim().Length > 0))
            .Select(r => new IntakeLead
            {
                FirstName = Cell(r, "First name"),
                LastName = Cell(r, "Last name"),
                FullName = Cell(r, "Name"),
                Email = Cell(r, "Email"),
                Phone = Cell(r, "Phone"),
                Company = Cell(r, "Company"),
                Tags = [.. TagList.Split(Cell(r, "Tags")?.Replace(":::", ","))],
                Stage = Cell(r, "Stage"),
                Pipeline = Cell(r, "Pipeline"),
                Source = Cell(r, "Source"),
                AssignTo = Cell(r, "Assigned to"),
                Title = Cell(r, "Title"),
                Value = IntakeAdapters.ParseMoney(Cell(r, "Value")),
                Notes = Cell(r, "Notes"),
            })
            .ToList();
        return new Mapped(leads, mapped, ignored);
    }
}
