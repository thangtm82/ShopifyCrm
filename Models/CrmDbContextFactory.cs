using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ShopifyCrm.Models;

public sealed class CrmDbContextFactory : IDesignTimeDbContextFactory<CrmDbContext>
{
    public CrmDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("SHOPIFYCRM_DESIGN_CONNECTION")
            ?? throw new InvalidOperationException("SHOPIFYCRM_DESIGN_CONNECTION is required for EF design-time commands.");
        var options = new DbContextOptionsBuilder<CrmDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        return new CrmDbContext(options);
    }
}
