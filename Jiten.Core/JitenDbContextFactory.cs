using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Jiten.Core;

public class JitenDbContextFactory : IDesignTimeDbContextFactory<JitenDbContext>
{
    /// <summary>Index builds on DeckWords outlast the timeout of the connection string.</summary>
    private const int MigrationTimeoutSeconds = 4 * 60 * 60;

    public JitenDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder()
                            .SetBasePath(Directory.GetCurrentDirectory())
                            .AddJsonFile("sharedsettings.json", optional: true, reloadOnChange: true)
                            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true)
                            .AddEnvironmentVariables()
                            .Build();

        var connectionString = configuration.GetConnectionString("JitenDatabase");
        var optionsBuilder = new DbContextOptionsBuilder<JitenDbContext>();
        optionsBuilder.UseNpgsql(connectionString, o => { o.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery); o.CommandTimeout(MigrationTimeoutSeconds); });

        return new JitenDbContext(optionsBuilder.Options);
    }
}