namespace MinimalApi.Extensions.Npgsql.Geo;

/// <summary>
/// PostGIS tile / GeoJSON reader. Filter values are always parameterized and identifiers are
/// validated as plain SQL identifiers, so caller-supplied filters cannot inject SQL.
/// 过滤条件全部参数化、标识符（schema/表/列）经白名单校验，调用方传入的条件无法注入 SQL。
/// </summary>
public interface IPostgisGeoQuery
{
    /// <summary>
    /// get mapbox-vector-tiles buffer
    /// 获取mapbox矢量切片buffer
    /// </summary>
    /// <param name="connectionString"></param>
    /// <param name="table">name of table</param>
    /// <param name="geomColumn">name of geometry column</param>
    /// <param name="z">{z}</param>
    /// <param name="x">{x}</param>
    /// <param name="y">{y}</param>
    /// <param name="schema">default: public</param>
    /// <param name="columns">eg: ["id", "name"]</param>
    /// <param name="filters">AND-joined conditions, eg: [new GeoFilter("name", GeoFilterOp.Like, "scc%")]</param>
    /// <param name="centroid">default false</param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    Task<byte[]> GetMvtBufferAsync(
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
        CancellationToken cancellationToken = default);

    /// <summary>
    /// get GeoBuf
    /// 获取GeoBuf格式的数据
    /// </summary>
    /// <param name="connectionString"></param>
    /// <param name="table">name of table</param>
    /// <param name="geomColumn">name of geometry column</param>
    /// <param name="schema">default: public</param>
    /// <param name="columns">eg: ["id", "name"]</param>
    /// <param name="filters">AND-joined conditions, eg: [new GeoFilter("name", GeoFilterOp.Like, "scc%")]</param>
    /// <param name="bbox">[minX, minY, maxX, maxY] in EPSG:4326 (lon/lat); uses the spatial index</param>
    /// <param name="limit">max features, positive; null = unlimited</param>
    /// <param name="centroid">default false</param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    Task<byte[]> GetGeoBufferAsync(
        string connectionString,
        string table,
        string geomColumn,
        string schema = "public",
        string[]? columns = null,
        IReadOnlyList<GeoFilter>? filters = null,
        double[]? bbox = null,
        int? limit = null,
        bool centroid = false,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// get GeoJson
    /// 获取GeoJson
    /// </summary>
    /// <param name="connectionString"></param>
    /// <param name="table">name of table</param>
    /// <param name="geomColumn">name of geometry column</param>
    /// <param name="schema">default: public</param>
    /// <param name="idColumn">name of id column</param>
    /// <param name="columns">eg: ["id", "name"]; without them properties is null / 不传时 properties 为 null</param>
    /// <param name="filters">AND-joined conditions, eg: [new GeoFilter("name", GeoFilterOp.Like, "scc%")]</param>
    /// <param name="bbox">[minX, minY, maxX, maxY] in EPSG:4326 (lon/lat); uses the spatial index</param>
    /// <param name="limit">max features, positive; null = unlimited</param>
    /// <param name="centroid">default false</param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    Task<string> GetGeoJsonAsync(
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
        CancellationToken cancellationToken = default);
}
