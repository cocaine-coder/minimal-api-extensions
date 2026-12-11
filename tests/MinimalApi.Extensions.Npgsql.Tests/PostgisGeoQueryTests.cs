using Npgsql;
using Xunit;

namespace MinimalApi.Extensions.Npgsql.Tests;

using MinimalApi.Extensions.Npgsql.Geo;

/// <summary>
/// SQL 生成层测试，不需要真库：断言拼出来的 SQL 文本与下发的参数。
/// 重点是"值永远只出现在参数里、标识符必须过白名单"这两条注入防线。
/// </summary>
public class PostgisGeoQueryTests
{
    [Fact]
    public void BuildGeoBufSql_LikeFilter_KeepsValueCaseAndParameterizesIt()
    {
        var (sql, ps) = Build(schema: "public", table: "poi", columns: null,
            filters: [new GeoFilter("name", GeoFilterOp.Like, "scc%")]);

        Assert.Contains("\"name\" LIKE @p0", sql);
        Assert.DoesNotContain("scc%", sql);
        Assert.Single(ps);
        Assert.Equal("@p0", ps[0].ParameterName);
        Assert.Equal("scc%", ps[0].Value);
    }

    [Theory]
    [InlineData(GeoFilterOp.Ge, ">=")]
    [InlineData(GeoFilterOp.Le, "<=")]
    [InlineData(GeoFilterOp.Ne, "<>")]
    [InlineData(GeoFilterOp.Gt, ">")]
    public void BuildGeoBufSql_MultiCharOperator_EmitsOneOperator(GeoFilterOp op, string text)
    {
        var (sql, ps) = Build(filters: [new GeoFilter("age", op, 10)]);

        Assert.Contains($"\"age\" {text} @p0", sql);
        Assert.DoesNotContain("> =", sql);
        Assert.DoesNotContain("< =", sql);
        Assert.DoesNotContain("< >", sql);
        Assert.Equal(10, ps[0].Value);
    }

    [Fact]
    public void BuildGeoBufSql_SameColumnTwice_UsesDistinctParameterNames()
    {
        var (sql, ps) = Build(filters: [
            new GeoFilter("age", GeoFilterOp.Gt, 10),
            new GeoFilter("age", GeoFilterOp.Lt, 20),
        ]);

        Assert.Contains("\"age\" > @p0 AND \"age\" < @p1", sql);
        Assert.Equal(2, ps.Select(static p => p.ParameterName).Distinct().Count());
    }

    [Fact]
    public void BuildGeoBufSql_IsNullFilter_IsEmittedInsteadOfDropped()
    {
        var (sql, ps) = Build(filters: [new GeoFilter("deleted_at", GeoFilterOp.IsNull)]);

        Assert.Contains("WHERE \"deleted_at\" IS NULL", sql);
        Assert.Empty(ps);
    }

    [Theory]
    [InlineData(GeoFilterOp.Eq, "IS NULL")]
    [InlineData(GeoFilterOp.Ne, "IS NOT NULL")]
    public void BuildGeoBufSql_NullValueComparison_BecomesNullTest(GeoFilterOp op, string text)
    {
        var (sql, ps) = Build(filters: [new GeoFilter("owner_id", op, null)]);

        Assert.Contains($"\"owner_id\" {text}", sql);
        Assert.Empty(ps);
    }

    [Fact]
    public void BuildGeoBufSql_InFilter_ExpandsToParameterList()
    {
        var (sql, ps) = Build(filters: [new GeoFilter("level", GeoFilterOp.In, new[] { 1, 2, 3 })]);

        Assert.Contains("\"level\" IN (@p0,@p1,@p2)", sql);
        Assert.Equal(3, ps.Count);
    }

    [Fact]
    public void BuildGeoBufSql_InFilterWithScalar_Rejects()
    {
        Assert.Throws<ArgumentException>(() =>
            Build(filters: [new GeoFilter("name", GeoFilterOp.In, "abc")]));
    }

    [Fact]
    public void BuildGeoBufSql_GreaterThanWithNullValue_Rejects()
    {
        Assert.Throws<ArgumentException>(() =>
            Build(filters: [new GeoFilter("age", GeoFilterOp.Gt, null)]));
    }

    [Theory]
    [InlineData("""a"; DROP TABLE b; --""")]
    [InlineData("'; --")]
    [InlineData("a b")]
    [InlineData("a.b")]
    [InlineData("")]
    public void Identifiers_RejectAnythingOutsideTheWhitelist(string identifier)
    {
        Assert.Throws<ArgumentException>(() => Build(table: identifier));
        Assert.Throws<ArgumentException>(() => Build(geomColumn: identifier));
        Assert.Throws<ArgumentException>(() => Build(columns: [identifier]));
        Assert.Throws<ArgumentException>(() => Build(filters: [new GeoFilter(identifier, GeoFilterOp.Eq, 1)]));
    }

    [Fact]
    public void BuildGeoBufSql_WithoutFilters_HasNoWhereClause()
    {
        var (sql, _) = Build();

        Assert.DoesNotContain("WHERE", sql);
    }

    [Fact]
    public void BuildGeoBufSql_Centroid_WrapsGeometryColumn()
    {
        var (sql, _) = Build(centroid: true);

        Assert.Contains("ST_Transform(ST_Centroid(\"geom\"), 4326)", sql);
    }

    [Fact]
    public void BuildGeoBufSql_Bbox_TransformsEnvelopeIntoDataSridAndKeepsIndexUsable()
    {
        var (sql, ps) = Build(bbox: [116.1, 39.8, 116.5, 40.1]);

        Assert.Contains("""ST_Intersects("geom", ST_Transform(ST_MakeEnvelope(@p0, @p1, @p2, @p3, 4326), srid))""", sql);
        Assert.Contains("""(SELECT ST_SRID("geom") AS srid FROM "public"."poi" LIMIT 1) a""", sql);
        Assert.DoesNotContain("116.1", sql);
        Assert.Equal(4, ps.Count);
        Assert.Equal(39.8, ps[1].Value);
    }

    [Fact]
    public void BuildGeoBufSql_BboxParametersComeBeforeFilterParameters()
    {
        var (sql, ps) = Build(bbox: [1.0, 2.0, 3.0, 4.0], filters: [new GeoFilter("pop", GeoFilterOp.Ge, 100)]);

        Assert.Contains("srid)) AND \"pop\" >= @p4", sql);
        Assert.Equal(5, ps.Count);
    }

    [Fact]
    public void BuildGeoBufSql_WithoutBbox_HasNoSridSubquery()
    {
        var (sql, _) = Build(filters: [new GeoFilter("pop", GeoFilterOp.Ge, 100)]);

        Assert.DoesNotContain("srid", sql);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    public void BuildGeoBufSql_BboxWithWrongLength_Rejects(int count)
    {
        var bbox = Enumerable.Repeat(1.0, count).ToArray();

        Assert.Throws<ArgumentException>(() => Build(bbox: bbox));
    }

    [Fact]
    public void BuildGeoBufSql_LimitAppendedInsideSubquery()
    {
        var (sql, ps) = Build(limit: 500);

        Assert.Contains("""FROM "public"."poi" LIMIT 500) AS q""", sql);
        Assert.Empty(ps);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void BuildGeoBufSql_NonPositiveLimit_Rejects(int limit)
    {
        Assert.Throws<ArgumentException>(() => Build(limit: limit));
    }

    [Fact]
    public void BuildGeoJsonSql_WithoutColumns_EmitsNullProperties()
    {
        var (sql, _) = PostgisGeoQuery.BuildGeoJsonSql("public", "poi", "geom", null, null, null, null, null, false);

        Assert.Contains("NULL::json AS properties", sql);
        Assert.DoesNotContain("(SELECT )", sql);
    }

    [Fact]
    public void BuildGeoJsonSql_WithIdAndColumns_KeepsIdentifierCase()
    {
        var (sql, ps) = PostgisGeoQuery.BuildGeoJsonSql("gis", "Poi", "Geom", "Code", ["Name"],
            [new GeoFilter("Name", GeoFilterOp.Eq, "Beijing")], null, null, false);

        Assert.Contains("\"gis\".\"Poi\"", sql);
        Assert.Contains(",\"Code\" AS id", sql);
        Assert.Contains("ST_AsGeoJSON(\"Geom\")::json", sql);
        Assert.Contains("(SELECT row_to_json(t) FROM (SELECT \"Name\") AS t) AS properties", sql);
        Assert.Equal("Beijing", Assert.Single(ps).Value);
    }

    [Fact]
    public void BuildGeoJsonSql_BboxAndLimit_BothApplyToTheFeatureSubquery()
    {
        var (sql, ps) = PostgisGeoQuery.BuildGeoJsonSql("public", "poi", "geom", null, ["name"],
            [new GeoFilter("pop", GeoFilterOp.Gt, 10)], [0.0, 0.0, 1.0, 1.0], 100, false);

        Assert.Contains("ST_MakeEnvelope(@p0, @p1, @p2, @p3, 4326)", sql);
        Assert.Contains("srid)) AND \"pop\" > @p4 LIMIT 100) AS f", sql);
        Assert.Equal(5, ps.Count);
    }

    [Fact]
    public void BuildMvtSql_LayerNameIsParameterized()
    {
        var (sql, ps) = PostgisGeoQuery.BuildMvtSql("public", "poi", "geom", 5, 10, 12, null, null, false);

        Assert.Contains("ST_AsMVT(mvt_geom.*, @mvt_layer, 4096, 'geom')", sql);
        Assert.DoesNotContain("'poi'", sql);
        Assert.Equal("poi", ps[^1].Value);
    }

    [Fact]
    public void BuildMvtSql_AppendsFilterAfterTilePredicate()
    {
        var (sql, ps) = PostgisGeoQuery.BuildMvtSql("public", "poi", "geom", 5, 10, 12, ["Id"],
            [new GeoFilter("pop", GeoFilterOp.Ge, 100)], false);

        Assert.Contains("ST_TileEnvelope(5, 10, 12)", sql);
        Assert.Contains("srid)) AND \"pop\" >= @p0", sql);
        Assert.Contains(",\"Id\"", sql);
        Assert.Equal(100, Assert.Single(ps[..^1]).Value);
    }

    [Fact]
    public void BuildMvtSql_Centroid_ProjectsCentroidButIntersectsOnRawColumn()
    {
        var (sql, _) = PostgisGeoQuery.BuildMvtSql("public", "poi", "geom", 3, 3, 5, null, null, true);

        Assert.Contains("ST_AsMVTGeom(ST_Transform(ST_Centroid(\"geom\"), 3857)", sql);
        Assert.Contains("ST_SRID(\"geom\")", sql);
        // 相交判断不能包住列，否则每个瓦片请求都退化成全表扫
        Assert.Contains("""ST_Intersects("geom", ST_Transform(ST_TileEnvelope(3, 3, 5), srid))""", sql);
        Assert.DoesNotContain("ST_Intersects(ST_Centroid", sql);
    }

    private static (string Sql, List<NpgsqlParameter> Parameters) Build(
        string schema = "public",
        string table = "poi",
        string geomColumn = "geom",
        string[]? columns = null,
        IReadOnlyList<GeoFilter>? filters = null,
        double[]? bbox = null,
        int? limit = null,
        bool centroid = false)
        => PostgisGeoQuery.BuildGeoBufSql(schema, table, geomColumn, columns, filters, bbox, limit, centroid);
}
