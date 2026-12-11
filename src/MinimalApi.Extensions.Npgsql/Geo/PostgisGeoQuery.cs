using System.Collections;
using System.Text;
using System.Text.RegularExpressions;
using Npgsql;

namespace MinimalApi.Extensions.Npgsql.Geo;

internal sealed partial class PostgisGeoQuery : IPostgisGeoQuery
{
    // 同一套标识符白名单（见 NpgsqlCacheOptions / NpgsqlMessageQueueOptions）：
    // schema、表名、列名不匹配就抛，注入在拼进 SQL 之前就被挡掉，而不是之后再解析。
    private static readonly Regex IdentifierRegex = IdentifierRegexImpl();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex IdentifierRegexImpl();

    private const string EmptyFeatureCollection = """{"type":"FeatureCollection","features":[]}""";

    public async Task<byte[]> GetGeoBufferAsync(
        string connectionString,
        string table,
        string geomColumn,
        string schema = "public",
        string[]? columns = null,
        IReadOnlyList<GeoFilter>? filters = null,
        double[]? bbox = null,
        int? limit = null,
        bool centroid = false,
        CancellationToken cancellationToken = default)
    {
        CheckArgs(connectionString, schema, table, geomColumn);
        var (sql, parameters) = BuildGeoBufSql(schema, table, geomColumn, columns, filters, bbox, limit, centroid);
        return await ExecuteScalarAsync(connectionString, sql, parameters, cancellationToken) as byte[] ?? [];
    }

    public async Task<string> GetGeoJsonAsync(
        string connectionString,
        string table,
        string geomColumn,
        string schema = "public",
        string? idColumn = null,
        string[]? columns = null,
        IReadOnlyList<GeoFilter>? filters = null,
        double[]? bbox = null,
        int? limit = null,
        bool centroid = false,
        CancellationToken cancellationToken = default)
    {
        CheckArgs(connectionString, schema, table, geomColumn);
        var (sql, parameters) = BuildGeoJsonSql(schema, table, geomColumn, idColumn, columns, filters, bbox, limit, centroid);
        return await ExecuteScalarAsync(connectionString, sql, parameters, cancellationToken) as string ?? EmptyFeatureCollection;
    }

    public async Task<byte[]> GetMvtBufferAsync(
        string connectionString,
        string table,
        string geomColumn,
        int z,
        int x,
        int y,
        string schema = "public",
        string[]? columns = null,
        IReadOnlyList<GeoFilter>? filters = null,
        bool centroid = false,
        CancellationToken cancellationToken = default)
    {
        CheckArgs(connectionString, schema, table, geomColumn);
        var (sql, parameters) = BuildMvtSql(schema, table, geomColumn, z, x, y, columns, filters, centroid);
        return await ExecuteScalarAsync(connectionString, sql, parameters, cancellationToken) as byte[] ?? [];
    }

    private static void CheckArgs(string connectionString, string schema, string table, string geomColumn)
    {
        connectionString.ThrowIfNullOrWhiteSpace(nameof(connectionString));
        schema.ThrowIfNullOrWhiteSpace(nameof(schema));
        table.ThrowIfNullOrWhiteSpace(nameof(table));
        geomColumn.ThrowIfNullOrWhiteSpace(nameof(geomColumn));
    }

    internal static (string Sql, List<NpgsqlParameter> Parameters) BuildGeoBufSql(
        string schema,
        string table,
        string geomColumn,
        string[]? columns,
        IReadOnlyList<GeoFilter>? filters,
        double[]? bbox,
        int? limit,
        bool centroid)
    {
        var parameters = new List<NpgsqlParameter>();
        var (from, where) = BuildFromWhere(schema, table, geomColumn, filters, bbox, parameters);

        var sql = $"""
            SELECT ST_AsGeobuf(q, 'geom')
            FROM (SELECT ST_Transform({GeomExpr(geomColumn, centroid)}, 4326) AS geom{BuildProjection(columns, true)} FROM {from}{where}{BuildLimit(limit)}) AS q
            """;

        return (sql, parameters);
    }

    internal static (string Sql, List<NpgsqlParameter> Parameters) BuildGeoJsonSql(
        string schema,
        string table,
        string geomColumn,
        string? idColumn,
        string[]? columns,
        IReadOnlyList<GeoFilter>? filters,
        double[]? bbox,
        int? limit,
        bool centroid)
    {
        var parameters = new List<NpgsqlParameter>();
        var (from, where) = BuildFromWhere(schema, table, geomColumn, filters, bbox, parameters);
        var id = idColumn is not null ? $",{Quote(idColumn, nameof(idColumn))} AS id" : "";
        // 不传 columns 时不能留空 SELECT 列表，properties 直接给 JSON null（GeoJSON 规范允许）
        var projection = BuildProjection(columns, false);
        var properties = projection.Length > 0
            ? $"(SELECT row_to_json(t) FROM (SELECT {projection}) AS t)"
            : "NULL::json";

        var sql = $"""
            SELECT row_to_json(fc)
            FROM (SELECT 'FeatureCollection' AS type, COALESCE(array_to_json(array_agg(f)), '[]'::json) AS features
                  FROM (SELECT 'Feature' AS type{id}, ST_AsGeoJSON({GeomExpr(geomColumn, centroid)})::json AS geometry, {properties} AS properties
                        FROM {from}{where}{BuildLimit(limit)}) AS f
                   ) AS fc
            """;

        return (sql, parameters);
    }

    internal static (string Sql, List<NpgsqlParameter> Parameters) BuildMvtSql(
        string schema,
        string table,
        string geomColumn,
        int z,
        int x,
        int y,
        string[]? columns,
        IReadOnlyList<GeoFilter>? filters,
        bool centroid)
    {
        var parameters = new List<NpgsqlParameter>();
        var column = Quote(geomColumn, nameof(geomColumn));
        var tableRef = TableRef(schema, table);
        var conditions = BuildConditions(filters, parameters);
        var tileFilter = conditions.Length > 0 ? $" AND {conditions}" : "";

        // 相交判断走原始列（质心只用于投影），否则 ST_Centroid 包在列上会让 GiST 索引失效；
        // 代价是"质心在本瓦片内、但几何本身不碰本瓦片"的凹形要素被跳过——它本来就不该标在这块图上。
        var sql = $"""
            WITH mvt_geom AS (
                SELECT ST_AsMVTGeom(ST_Transform({GeomExpr(geomColumn, centroid)}, 3857), ST_TileEnvelope({z}, {x}, {y})) AS geom{BuildProjection(columns, true)}
                FROM {tableRef}, {SridRef(tableRef, column)}
                WHERE ST_Intersects({column}, ST_Transform(ST_TileEnvelope({z}, {x}, {y}), srid)){tileFilter}
            )
            SELECT ST_AsMVT(mvt_geom.*, @mvt_layer, 4096, 'geom') AS mvt FROM mvt_geom
            """;

        // 图层名是字符串字面量位置，同样走参数，表名不裸拼进引号里
        parameters.Add(new NpgsqlParameter("@mvt_layer", table));
        return (sql, parameters);
    }

    /// <summary>
    /// FROM 目标与 WHERE 文本：bbox 存在时额外挂上 srid 子查询，让外包框转成数据坐标系后仍能用几何列上的索引。
    /// </summary>
    private static (string From, string Where) BuildFromWhere(
        string schema,
        string table,
        string geomColumn,
        IReadOnlyList<GeoFilter>? filters,
        double[]? bbox,
        List<NpgsqlParameter> parameters)
    {
        var column = Quote(geomColumn, nameof(geomColumn));
        var tableRef = TableRef(schema, table);
        var bboxCondition = BuildBboxCondition(bbox, column, parameters);
        var filterCondition = BuildConditions(filters, parameters);
        var conditions = string.Join(" AND ", new[] { bboxCondition, filterCondition }.Where(static s => s.Length > 0));

        var from = bboxCondition.Length > 0 ? $"{tableRef}, {SridRef(tableRef, column)}" : tableRef;
        var where = conditions.Length > 0 ? $" WHERE {conditions}" : "";
        return (from, where);
    }

    private static string SridRef(string tableRef, string column)
        => $"(SELECT ST_SRID({column}) AS srid FROM {tableRef} LIMIT 1) a";

    private static string BuildBboxCondition(double[]? bbox, string column, List<NpgsqlParameter> parameters)
    {
        if (bbox is null)
            return "";

        if (bbox is not [var minX, var minY, var maxX, var maxY])
            throw new ArgumentException("bbox must be [minX, minY, maxX, maxY] in EPSG:4326 (lon/lat).", nameof(bbox));

        var envelope = $"ST_MakeEnvelope({AddParameter(parameters, minX)}, {AddParameter(parameters, minY)}, {AddParameter(parameters, maxX)}, {AddParameter(parameters, maxY)}, 4326)";
        return $"ST_Intersects({column}, ST_Transform({envelope}, srid))";
    }

    private static string BuildLimit(int? limit)
    {
        if (limit is null)
            return "";

        if (limit.Value <= 0)
            throw new ArgumentException("limit must be positive.", nameof(limit));

        return $" LIMIT {limit.Value}";
    }

    /// <summary>
    /// AND-joined condition text, values appended to <paramref name="parameters"/> as @p0, @p1, …
    /// 以 AND 连接的条件文本，值按 @p0、@p1… 追加进参数列表。
    /// </summary>
    internal static string BuildConditions(IReadOnlyList<GeoFilter>? filters, List<NpgsqlParameter> parameters)
    {
        if (filters is not { Count: > 0 })
            return "";

        var sb = new StringBuilder();
        for (var i = 0; i < filters.Count; i++)
        {
            if (i > 0)
                sb.Append(" AND ");

            AppendCondition(sb, filters[i], parameters);
        }

        return sb.ToString();
    }

    private static void AppendCondition(StringBuilder sb, GeoFilter filter, List<NpgsqlParameter> parameters)
    {
        var column = Quote(filter.Column, "filters");

        switch (filter.Op)
        {
            case GeoFilterOp.IsNull:
                sb.Append(column).Append(" IS NULL");
                return;
            case GeoFilterOp.NotNull:
                sb.Append(column).Append(" IS NOT NULL");
                return;
            case GeoFilterOp.In:
                AppendIn(sb, column, filter.Value, parameters);
                return;
        }

        if (filter.Value is null)
        {
            // 与 EF Core 一致：值为 null 的等值比较翻成 IS [NOT] NULL，否则在 SQL 里恒不成立
            if (filter.Op == GeoFilterOp.Eq)
                sb.Append(column).Append(" IS NULL");
            else if (filter.Op == GeoFilterOp.Ne)
                sb.Append(column).Append(" IS NOT NULL");
            else
                throw new ArgumentException($"GeoFilterOp.{filter.Op} requires a value.", "filters");

            return;
        }

        sb.Append(column).Append(' ').Append(OperatorText(filter.Op)).Append(' ').Append(AddParameter(parameters, filter.Value));
    }

    private static void AppendIn(StringBuilder sb, string column, object? value, List<NpgsqlParameter> parameters)
    {
        const string message = "GeoFilterOp.In requires a non-empty collection of scalar values, e.g. new[] { 1, 2 }.";
        if (value is string || value is not IEnumerable values)
            throw new ArgumentException(message, "filters");

        var names = new List<string>();
        foreach (var item in values)
            names.Add(AddParameter(parameters, item ?? DBNull.Value));

        if (names.Count == 0)
            throw new ArgumentException(message, "filters");

        sb.Append(column).Append(" IN (").Append(string.Join(',', names)).Append(')');
    }

    private static string AddParameter(List<NpgsqlParameter> parameters, object value)
    {
        var name = $"@p{parameters.Count}";
        parameters.Add(new NpgsqlParameter(name, value));
        return name;
    }

    private static string OperatorText(GeoFilterOp op) => op switch
    {
        GeoFilterOp.Eq => "=",
        GeoFilterOp.Ne => "<>",
        GeoFilterOp.Gt => ">",
        GeoFilterOp.Ge => ">=",
        GeoFilterOp.Lt => "<",
        GeoFilterOp.Le => "<=",
        GeoFilterOp.Like => "LIKE",
        _ => throw new ArgumentException($"Unsupported GeoFilterOp.{op}.", "filters"),
    };

    private static string TableRef(string schema, string table) => $"{Quote(schema, nameof(schema))}.{Quote(table, nameof(table))}";

    private static string GeomExpr(string geomColumn, bool centroid)
    {
        var column = Quote(geomColumn, nameof(geomColumn));
        return centroid ? $"ST_Centroid({column})" : column;
    }

    private static string BuildProjection(string[]? columns, bool leadingComma)
    {
        if (columns is not { Length: > 0 })
            return "";

        var list = string.Join(',', columns.Select(static c => Quote(c, "columns")));
        return leadingComma ? "," + list : list;
    }

    private static string Quote(string identifier, string paramName)
    {
        if (!IdentifierRegex.IsMatch(identifier))
            throw new ArgumentException($"'{identifier}' must be a plain SQL identifier (letters, digits, underscore).", paramName);

        return $"\"{identifier}\"";
    }

    private static async Task<object?> ExecuteScalarAsync(string connectionString, string sql, List<NpgsqlParameter> parameters, CancellationToken cancellationToken)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(cancellationToken);
        await using var cmd = new NpgsqlCommand(sql, conn);

        if (parameters.Count > 0)
            cmd.Parameters.AddRange(parameters.ToArray());

        // 空表/空切片时聚合结果为 NULL，交由调用方兜底，不再强转 DBNull
        return await cmd.ExecuteScalarAsync(cancellationToken);
    }
}
