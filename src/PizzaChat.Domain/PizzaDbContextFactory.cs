using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace PizzaChat.Domain;

/// <summary>Lets the dotnet-ef tool build the model when it writes a migration. The app does not use it.</summary>
internal sealed class PizzaDbContextFactory : IDesignTimeDbContextFactory<PizzaDbContext>
{
    public PizzaDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<PizzaDbContext>().UseSqlite("Data Source=slicehouse.db").Options);
}
