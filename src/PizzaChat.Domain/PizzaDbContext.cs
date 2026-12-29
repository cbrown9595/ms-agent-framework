using Microsoft.EntityFrameworkCore;

namespace PizzaChat.Domain;

public sealed class PizzaDbContext(DbContextOptions<PizzaDbContext> options) : DbContext(options)
{
    public DbSet<MenuItem> MenuItems => Set<MenuItem>();

    public DbSet<ShopFact> ShopFacts => Set<ShopFact>();

    public DbSet<Order> Orders => Set<Order>();

    public DbSet<ChatSessionRecord> ChatSessions => Set<ChatSessionRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MenuItem>(item => item.Property(i => i.Size).HasConversion<string>());

        modelBuilder.Entity<ShopFact>(fact => fact.HasIndex(f => f.Topic).IsUnique());

        modelBuilder.Entity<Order>(order =>
        {
            order.Property(o => o.Status).HasConversion<string>();
            order.Ignore(o => o.Total);
            order.HasIndex(o => o.Phone);
            order.HasIndex(o => o.ConfirmationKey).IsUnique();
        });

        modelBuilder.Entity<OrderLine>().Property(l => l.Size).HasConversion<string>();
    }
}
