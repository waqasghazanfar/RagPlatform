using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace LocalRag.SyncState;

public sealed class SyncStateDesignTimeDbContextFactory : IDesignTimeDbContextFactory<SyncStateDbContext>
{
    public SyncStateDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("LOCALRAG_STATE_DESIGN_CONNECTION")
            ?? "Host=localhost;Database=localrag;Username=localrag";
        var options = new DbContextOptionsBuilder<SyncStateDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        return new SyncStateDbContext(options);
    }
}
