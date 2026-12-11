namespace MinimalApi.Extensions.Npgsql.Geo;

/// <summary>
/// A single filter condition: <c>column operator value</c>. A list of them is joined with AND.
/// Nothing is string-built: the operator comes from a fixed enum and the column is validated as a
/// plain identifier, while the value always travels as an Npgsql parameter.
/// 单个过滤条件（列 运算符 值），多个条件之间以 AND 连接。
/// 运算符是枚举白名单、列名走标识符校验、值一律作为参数下发，没有任何内容被拼进 SQL 文本。
/// </summary>
/// <param name="Column">column name, no quotes needed / 列名（不需要自己加引号）</param>
/// <param name="Op">operator / 运算符</param>
/// <param name="Value">
/// A scalar (number, string, DateTime, Guid). / 标量值（数字、字符串、DateTime、Guid）。
/// <see cref="GeoFilterOp.In"/> takes a non-empty collection such as <c>new[] { 1, 2 }</c>;
/// a null <c>Eq</c>/<c>Ne</c> value becomes <c>IS NULL</c>/<c>IS NOT NULL</c>;
/// <see cref="GeoFilterOp.IsNull"/> and <see cref="GeoFilterOp.NotNull"/> ignore it.
/// </param>
public readonly record struct GeoFilter(string Column, GeoFilterOp Op, object? Value = null);

/// <summary>
/// The only comparison operators a filter may use. / 过滤条件允许使用的运算符白名单。
/// </summary>
public enum GeoFilterOp
{
    Eq,
    Ne,
    Gt,
    Ge,
    Lt,
    Le,

    /// <summary>
    /// SQL LIKE; put the wildcards in the value (<c>"scc%"</c>). / 模式匹配，通配符写在值里。
    /// </summary>
    Like,

    /// <summary>
    /// Value must be a non-empty collection of scalars; replaces an OR-chain over one column.
    /// 值必须是非空标量集合，用来替代同一列上的 OR 串。
    /// </summary>
    In,

    IsNull,
    NotNull,
}
