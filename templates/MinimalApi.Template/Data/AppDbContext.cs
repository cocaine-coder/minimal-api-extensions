using Microsoft.EntityFrameworkCore;
using MinimalApi.Extensions.EFCore;

namespace MinimalApi.Template.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options);

// 池化 DbContext 会被复用，需要按请求重置的状态在这里覆盖（如租户 Id）
public class AppDbContextScopedFactory(IDbContextFactory<AppDbContext> pooledFactory)
    : DbContextScopedFactory<AppDbContext>(pooledFactory);
