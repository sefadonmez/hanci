using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Hanci.Infrastructure.Data;

/// <summary>Sadece "dotnet ef migrations" komutları için. Gerçek bağlantı Server'ın ayarlarından gelir.</summary>
public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<HanciDbContext>
{
    public HanciDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<HanciDbContext>();
        HanciDbContextOptions.Configure(options, "Host=localhost;Database=hanci;Username=hanci;Password=design-time");
        return new HanciDbContext(options.Options);
    }
}

public static class HanciDbContextOptions
{
    public static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options.UseNpgsql(connectionString, o => o.MigrationsHistoryTable("__ef_migrations"))
               .UseSnakeCaseNamingConvention();
}
