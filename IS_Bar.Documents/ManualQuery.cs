using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace IS_Bar.Documents;

internal sealed partial class ManualQuery
{
    private readonly string[] tokens;
    private readonly List<object> parameters = [];
    private int position;

    private ManualQuery(string sql)
    {
        if (sql.Length > 4_000)
            throw new FormatException("Максимальная длина запроса — 4000 символов.");

        var parsed = TokenPatternMatches(sql).ToArray();
        if (parsed.Any(match => match.Groups["invalid"].Success))
            throw new FormatException("В запросе есть неподдерживаемый символ или незакрытая кавычка.");

        tokens = parsed.Select(match => match.Value).ToArray();
    }

    [GeneratedRegex(@"\G\s+|\G(?:'(?:''|[^'])*'|[a-zA-Z_][a-zA-Z_0-9]*|-?\d+(?:\.\d+)?|<=|>=|<>|!=|[*,;=<>])|\G(?<invalid>.)",
        RegexOptions.Singleline)]
    private static partial Regex FullTokenPattern();

    private static IEnumerable<Match> TokenPatternMatches(string sql) =>
        FullTokenPattern().Matches(sql).Cast<Match>().Where(match => !string.IsNullOrWhiteSpace(match.Value));

    private string? Current => position < tokens.Length ? tokens[position] : null;

    internal static ReportQuery Build(string sql, IReadOnlyList<ReportDefinition> sources) =>
        new ManualQuery(sql).Parse(sources);

    private bool Take(string expected)
    {
        if (!string.Equals(Current, expected, StringComparison.OrdinalIgnoreCase))
            return false;
        position++;
        return true;
    }

    private void Require(string expected)
    {
        if (!Take(expected))
            throw new FormatException($"Ожидалось {expected.ToUpperInvariant()}.");
    }

    private string ReadToken()
    {
        string token = Current ?? throw new FormatException("Запрос закончился раньше ожидаемого.");
        position++;
        return token;
    }

    private ReportQuery Parse(IReadOnlyList<ReportDefinition> sources)
    {
        Require("select");
        bool all = Take("*");
        var projection = new List<string>();
        if (!all)
        {
            do
            {
                projection.Add(ReadToken());
            } while (Take(","));
        }

        Require("from");
        string source = ReadToken();
        var report = sources.SingleOrDefault(item =>
            string.Equals(item.QueryName, source, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Source, source, StringComparison.OrdinalIgnoreCase))
            ?? throw new FormatException("Выберите доступный отчёт и используйте его имя из примера запроса.");

        string columns = all
            ? string.Join(", ", report.Columns.Select(column => column.Name))
            : string.Join(", ", projection.Select(token => FindColumn(report, token).Name));
        if (projection.Distinct(StringComparer.OrdinalIgnoreCase).Count() != projection.Count)
            throw new FormatException("Один столбец можно выбрать только один раз.");

        var sql = new StringBuilder($"SELECT {columns} FROM public.{report.Source}");
        if (Take("where"))
        {
            sql.Append(" WHERE ");
            AddCondition(sql, report);
            while (Take("and"))
            {
                sql.Append(" AND ");
                AddCondition(sql, report);
            }
        }

        if (Take("order"))
        {
            Require("by");
            sql.Append(" ORDER BY ");
            do
            {
                sql.Append(FindColumn(report, ReadToken()).Name);
                if (Take("desc"))
                    sql.Append(" DESC");
                else if (Take("asc"))
                    sql.Append(" ASC");

                if (!Take(","))
                    break;
                sql.Append(", ");
            } while (true);
        }

        int limit = ReportAccess.MaximumRows + 1;
        if (Take("limit") &&
            (!int.TryParse(ReadToken(), NumberStyles.None, CultureInfo.InvariantCulture, out limit) ||
             limit < 1 || limit > ReportAccess.MaximumRows))
        {
            throw new FormatException($"Укажите LIMIT от 1 до {ReportAccess.MaximumRows}.");
        }
        sql.Append(FormattableString.Invariant($" LIMIT {limit}"));

        Take(";");
        if (Current is not null)
            throw new FormatException("Поддерживается один SELECT с WHERE, ORDER BY и LIMIT.");

        return new ReportQuery(sql.ToString(), parameters, report);
    }

    private static ReportColumn FindColumn(ReportDefinition report, string name) =>
        report.Columns.SingleOrDefault(column => string.Equals(column.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? throw new FormatException($"Столбец «{name}» отсутствует в выбранном представлении.");

    private void AddCondition(StringBuilder sql, ReportDefinition report)
    {
        var column = FindColumn(report, ReadToken());
        sql.Append(column.Name);
        if (Take("is"))
        {
            sql.Append(Take("not") ? " IS NOT NULL" : " IS NULL");
            Require("null");
            return;
        }

        string comparison = ReadToken().ToUpperInvariant();
        switch (comparison)
        {
            case "=" or "<>" or "!=" or "<" or "<=" or ">" or ">=":
                break;
            case "LIKE" or "ILIKE" when !column.IsNumber:
                break;
            default:
                throw new FormatException("Используйте оператор сравнения или IS NULL.");
        }

        string token = ReadToken();
        object value;
        if (column.IsNumber)
        {
            if (!decimal.TryParse(token, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out decimal number))
            {
                throw new FormatException("Для числового столбца укажите число. Дробная часть отделяется точкой.");
            }
            value = number;
        }
        else
        {
            if (!token.StartsWith('\''))
                throw new FormatException("Текстовое значение должно быть в одинарных кавычках.");
            value = token[1..^1].Replace("''", "'");
        }

        sql.Append($" {comparison} @p{parameters.Count}");
        parameters.Add(value);
    }
}
