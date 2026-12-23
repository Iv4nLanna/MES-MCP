using System.Data.Common;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using TubeMes.Api.Data;

namespace TubeMes.Api;

public sealed record ProcedureSection(string SopId, string SopTitle, int Section, string Heading, string Text)
{
    public string Ref => $"{SopId} §{Section}";
}

/// <summary>
/// The plant's operating procedures (fictional SOPs, Markdown files embedded in this assembly) and their search.
/// Retrieval is PostgreSQL full-text search: a weighted tsvector per section (heading A, body B), a GIN index, and an
/// OR query of the question's words ranked by ts_rank. For a few dozen short sections written in the operators' own
/// words (reason codes, machine names) this finds the right section without an embedding model, an extra service or
/// any API call, and it runs in the database the MES already has. pgvector would be the next step for a large corpus.
/// </summary>
public sealed partial class Procedures(MesDb db)
{
    private const string Schema = """
        CREATE TABLE IF NOT EXISTS sop_sections (
            sop_id    text NOT NULL,
            section   int  NOT NULL,
            sop_title text NOT NULL,
            heading   text NOT NULL,
            body      text NOT NULL,
            tsv tsvector GENERATED ALWAYS AS (setweight(to_tsvector('english', heading), 'A') || setweight(to_tsvector('english', body), 'B')) STORED,
            PRIMARY KEY (sop_id, section));
        CREATE INDEX IF NOT EXISTS sop_sections_tsv ON sop_sections USING gin (tsv);
        """;

    /// <summary>Parses every embedded SOP into sections: "# SOP-02 · Title", then "## 3. Heading" blocks.</summary>
    public static IReadOnlyList<ProcedureSection> Load()
    {
        var asm = typeof(Procedures).Assembly;
        var sections = new List<ProcedureSection>();
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.StartsWith("procedures/", StringComparison.Ordinal)).Order())
        {
            using var reader = new StreamReader(asm.GetManifestResourceStream(name)!);
            var lines = reader.ReadToEnd().Replace("\r", "").Split('\n');
            var title = TitleLine().Match(lines.First(l => l.StartsWith("# ", StringComparison.Ordinal)));
            if (!title.Success) throw new InvalidOperationException($"{name}: first heading must look like '# SOP-01 · Title'.");
            int? number = null; string heading = ""; var body = new List<string>();
            void Flush()
            {
                if (number is { } n) sections.Add(new(title.Groups[1].Value, title.Groups[2].Value.Trim(), n, heading, string.Join(" ", body).Trim()));
                body.Clear();
            }
            foreach (var line in lines)
            {
                var m = SectionLine().Match(line);
                if (m.Success) { Flush(); number = int.Parse(m.Groups[1].Value); heading = m.Groups[2].Value.Trim(); }
                else if (number is not null && line.Trim().Length > 0) body.Add(line.Trim());
            }
            Flush();
        }
        return sections;
    }

    /// <summary>Creates the table if needed and reloads every section (reference data, like the reason catalog).</summary>
    public async Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        await db.Database.ExecuteSqlRawAsync(Schema, ct);
        var sections = Load();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("DELETE FROM sop_sections", ct);
        foreach (var s in sections)
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO sop_sections (sop_id, section, sop_title, heading, body) VALUES ({s.SopId}, {s.Section}, {s.SopTitle}, {s.Heading}, {s.Text})", ct);
        await tx.CommitAsync(ct);
    }

    public async Task<object> SearchAsync(string? q, int? top, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(q) || q.Trim().Length < 2 || q.Length > 300)
            throw ApiException.BadRequest("INVALID_QUERY", "q must be 2 to 300 characters.", "q", hint: "Ask in plain words, e.g. 'impeder overheating what to do'.");
        var n = top ?? 4;
        if (n is < 1 or > 8) throw ApiException.BadRequest("INVALID_TOP", "top must be between 1 and 8.", "top");

        // Words only (letters/digits), OR-ed: operators ask in sentences, and any matching word should count.
        var words = Words().Matches(q.ToLowerInvariant()).Select(m => m.Value).Where(w => w.Length >= 2).Distinct().Take(24).ToList();
        var results = new List<object>();
        if (words.Count > 0)
        {
            var conn = db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT sop_id, sop_title, section, heading, body, ts_rank(tsv, q, 1) AS rank
                FROM sop_sections, to_tsquery('english', @q) AS q
                WHERE tsv @@ q
                ORDER BY rank DESC, sop_id, section
                LIMIT @top
                """;
            Add(cmd, "q", string.Join(" | ", words));
            Add(cmd, "top", n);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var s = new ProcedureSection(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.GetString(4));
                results.Add(new { @ref = s.Ref, sop_id = s.SopId, sop_title = s.SopTitle, section = s.Section, heading = s.Heading, text = s.Text, score = Math.Round(r.GetFloat(5), 4) });
            }
        }
        return new
        {
            query = q,
            results,
            note = results.Count == 0
                ? "No procedure section matched. Try other words (machine, reason code, symptom)."
                : "Fictional plant procedures, best match first (PostgreSQL full-text search). Cite a section by its ref, e.g. SOP-02 §3.",
        };
    }

    public static object List() => Load().GroupBy(s => (s.SopId, s.SopTitle)).Select(g => new
    {
        sop_id = g.Key.SopId,
        title = g.Key.SopTitle,
        sections = g.Select(s => new { section = s.Section, heading = s.Heading }),
    });

    private static void Add(DbCommand cmd, string name, object value)
    {
        var p = cmd.CreateParameter(); p.ParameterName = name; p.Value = value; cmd.Parameters.Add(p);
    }

    [GeneratedRegex(@"^#\s+(SOP-\d+)\s*·\s*(.+)$")] private static partial Regex TitleLine();
    [GeneratedRegex(@"^##\s+(\d+)\.\s+(.+)$")] private static partial Regex SectionLine();
    [GeneratedRegex(@"[a-z0-9]+")] private static partial Regex Words();
}
