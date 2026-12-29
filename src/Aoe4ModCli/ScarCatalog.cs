using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace Aoe4ModCli
{
    internal sealed class ScarCatalog
    {
        private const int DocLimit = 8 * 1024 * 1024;
        private const string Identifier = @"[A-Za-z_][A-Za-z_0-9]*(?:\.[A-Za-z_][A-Za-z_0-9]*)*";
        private static readonly Regex ApiFunction = new Regex(@"^(" + Identifier + @")\s*\(([^)]*)\)\s*(?:RETURNS:\s*(.*?)\s*=>\s*(.*))?$");
        private static readonly Regex ApiConstant = new Regex(@"^(" + Identifier + @")(?:[ \t]+(.*))?$");
        private static readonly Regex Anchor = Bounded(@"<a\s+name=""(" + Identifier + @")""></a>");
        private static readonly Regex Table = Bounded(@"<table\b[^>]*>(.*?)</table>");
        private static readonly Regex Signature = Bounded(@"<span class=""function"">(.*?)</td>");
        private static readonly Regex Paragraph = Bounded(@"<p>(.*?)</p>");
        private static readonly Regex Tag = Bounded(@"<[^>]+>");
        private static readonly Regex Whitespace = Bounded(@"\s+");
        private readonly List<Evidence> evidence = new List<Evidence>();
        private readonly List<string> sources = new List<string>();

        internal ScarCatalog(string game)
        {
            var docs = Path.Combine(game, "scardocs");
            ProjectOutput.CheckPath(docs);
            foreach (var file in GameModeQueries.Walk(docs).Where(p => p.EndsWith(".api", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                ReadApi(file, "scardocs/" + file.Substring(docs.Length + 1).Replace('\\', '/'));
            const string html = "scardocs/html/function_list.htm";
            var htmlPath = Path.Combine(game, html);
            ProjectOutput.CheckPath(htmlPath);
            if (File.Exists(htmlPath)) ReadHtml(htmlPath, html);
            if (evidence.Count == 0)
                throw new InvalidDataException("No supported installed ScarDoc data found under " + docs);
        }

        internal object Query(Command cmd)
        {
            var term = cmd.Args[0];
            var groups = evidence.Where(e => (cmd.Kind == null || e.Kind == cmd.Kind) &&
                    (cmd.Exact ? e.Name.Equals(term, StringComparison.Ordinal) :
                        term == "*" || e.Name.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0))
                .GroupBy(e => new { e.Name, e.Kind })
                .OrderBy(g => g.Key.Name, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.Key.Name, StringComparer.Ordinal)
                .ThenBy(g => g.Key.Kind, StringComparer.Ordinal).ToArray();
            var results = groups.Skip(cmd.Offset).Take(cmd.Limit).Select(g => new
            {
                name = g.Key.Name, kind = g.Key.Kind,
                documentation = g.Select(e => new { source = e.Source, line = e.Line, signature = e.Signature,
                    returns = e.Returns, description = e.Description }).ToArray()
            }).ToArray();
            int next = cmd.Offset + results.Length;
            return new { query = term, exact = cmd.Exact, sources, total = groups.Length, offset = cmd.Offset,
                has_more = next < groups.Length, next_offset = next < groups.Length ? (int?)next : null, results };
        }

        private void ReadApi(string file, string source)
        {
            using (var reader = new StringReader(GameModeQueries.ReadText(file, DocLimit)))
            {
                string row;
                int line = 0;
                while ((row = reader.ReadLine()) != null)
                {
                    line++;
                    row = row.Trim();
                    if (row.Length == 0 || row[0] == '#') continue;
                    var f = ApiFunction.Match(row);
                    if (f.Success)
                    {
                        string name = f.Groups[1].Value;
                        evidence.Add(new Evidence(name, "function", source, line, name + "(" + f.Groups[2].Value.Trim() + ")",
                            OrNull(f.Groups[3].Value.Trim()), OrNull(f.Groups[4].Value.Trim())));
                    }
                    else
                    {
                        var c = ApiConstant.Match(row);
                        if (c.Success && !file.EndsWith("ScarFunctions.api", StringComparison.OrdinalIgnoreCase))
                            evidence.Add(new Evidence(c.Groups[1].Value, "constant", source, line, null, null, OrNull(c.Groups[2].Value.Trim())));
                    }
                }
            }
            sources.Add(source);
        }

        private void ReadHtml(string file, string source)
        {
            var text = GameModeQueries.ReadText(file, DocLimit);
            int previous = evidence.Count;
            var anchors = Anchor.Matches(text);
            for (int i = 0; i < anchors.Count; i++)
            {
                var a = anchors[i];
                int start = a.Index + a.Length;
                int end = i + 1 < anchors.Count ? anchors[i + 1].Index : text.Length;
                var table = Table.Match(text.Substring(start, end - start));
                if (!table.Success) continue;
                string body = table.Groups[1].Value;
                var signature = Signature.Match(body);
                if (!signature.Success) continue;
                string name = a.Groups[1].Value;
                string declaration = Plain(signature.Groups[1].Value);
                if (declaration.IndexOf(name + "(", StringComparison.Ordinal) < 0) continue;
                var description = Paragraph.Matches(body).Cast<Match>().Select(p => Plain(p.Groups[1].Value)).Where(p => p.Length > 0);
                evidence.Add(new Evidence(name, "function", source + "#" + name, null, declaration, null,
                    OrNull(string.Join("\n", description))));
            }
            if (evidence.Count == previous) throw new InvalidDataException("Unrecognized installed ScarDoc function list: " + file);
            sources.Add(source);
        }

        private static Regex Bounded(string pattern) =>
            new Regex(pattern, RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        private static string OrNull(string value) => value.Length == 0 ? null : value;
        private static string Plain(string value) => Whitespace.Replace(WebUtility.HtmlDecode(Tag.Replace(value, "")), " ").Trim();

        private sealed class Evidence
        {
            internal readonly string Name, Kind, Source, Signature, Returns, Description;
            internal readonly int? Line;
            internal Evidence(string name, string kind, string source, int? line, string signature, string returns, string description)
            {
                Name = name; Kind = kind; Source = source; Line = line; Signature = signature; Returns = returns; Description = description;
            }
        }
    }
}
