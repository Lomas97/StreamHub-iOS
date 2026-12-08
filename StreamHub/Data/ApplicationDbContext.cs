using Microsoft.EntityFrameworkCore;

namespace StreamHub.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : DbContext(options)
{
    public DbSet<Profile> Profiles => Set<Profile>();
    public DbSet<UserProvider> UserProviders => Set<UserProvider>();
    public DbSet<WatchlistItem> WatchlistItems => Set<WatchlistItem>();
    public DbSet<Favorite> Favorites => Set<Favorite>();
    public DbSet<WatchProgress> WatchProgress => Set<WatchProgress>();

    public DbSet<HDFullAccount> HDFullAccounts => Set<HDFullAccount>();

    public DbSet<PlaybackSession> PlaybackSessions => Set<PlaybackSession>();
    public DbSet<PersonalList> PersonalLists => Set<PersonalList>();

    public DbSet<SeriesFollow> SeriesFollows => Set<SeriesFollow>();
    public DbSet<NotificationReceipt> NotificationReceipts => Set<NotificationReceipt>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.Entity<SeriesFollow>(entity =>
        {
            entity.HasKey(row => new { row.ProfileId, row.TmdbId });
            entity.HasOne<Profile>().WithMany().HasForeignKey(row => row.ProfileId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<NotificationReceipt>(entity =>
        {
            entity.HasKey(row => new { row.ProfileId, row.NotificationId });
            entity.Property(row => row.NotificationId).HasMaxLength(80);
            entity.HasOne<Profile>().WithMany().HasForeignKey(row => row.ProfileId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<PlaybackSession>(entity =>
        {
            entity.Property(session => session.Id).HasMaxLength(32);
            entity.Property(session => session.MediaType).HasMaxLength(10).IsRequired();
            entity.HasIndex(session => new { session.ProfileId, session.LastActivity });
            entity.HasIndex(session => new { session.ProfileId, session.Id });
            entity.HasOne<Profile>().WithMany().HasForeignKey(session => session.ProfileId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<PersonalList>(entity =>
        {
            entity.Property(list => list.Name).HasMaxLength(60).IsRequired();
            entity.Property(list => list.Description).HasMaxLength(500).IsRequired();
            entity.HasIndex(list => new { list.ProfileId, list.Name }).IsUnique();
            entity.Property(list => list.SyncId).HasMaxLength(32).IsRequired();
            entity.HasIndex(list => new { list.ProfileId, list.SyncId }).IsUnique();
            entity.HasOne<Profile>().WithMany().HasForeignKey(list => list.ProfileId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<HDFullAccount>(e =>
        {
            e.HasKey(account => account.ProfileId);
            e.HasOne<Profile>().WithOne().HasForeignKey<HDFullAccount>(account => account.ProfileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Profile>(e =>
        {
            // Retain legacy columns to keep existing profile databases intact.
            e.Property<bool>("IsKids");
            e.Property<string>("PinHash");
            e.Property<string>("TraktConnection");
            e.Property(p => p.Name).HasMaxLength(50).IsRequired();
            e.Property(p => p.AvatarKey).HasMaxLength(50).IsRequired();
            e.Property(p => p.Language).HasMaxLength(10).IsRequired();
            e.Property(p => p.Region).HasMaxLength(2).IsRequired();
            e.Property(p => p.PreferredPlaybackLanguage).HasMaxLength(5);
            e.Property(p => p.SyncId).HasMaxLength(32).IsRequired();
            e.HasIndex(p => p.SyncId).IsUnique();
            e.HasIndex(p => p.Name).IsUnique();
        });

        builder.Entity<UserProvider>(e =>
        {
            e.HasKey(p => new { p.ProfileId, p.ProviderId });
            e.Property(p => p.ProviderName).HasMaxLength(100).IsRequired();
            e.HasOne(p => p.Profile).WithMany(p => p.Providers).HasForeignKey(p => p.ProfileId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<WatchlistItem>(e =>
        {
            e.Property(p => p.MediaType).HasMaxLength(10).IsRequired();
            e.HasIndex(p => new { p.ProfileId, p.TmdbId, p.MediaType }).IsUnique();
            e.HasOne(p => p.Profile).WithMany(p => p.Watchlist).HasForeignKey(p => p.ProfileId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Favorite>(e =>
        {
            e.Property(p => p.MediaType).HasMaxLength(10).IsRequired();
            e.HasIndex(p => new { p.ProfileId, p.TmdbId, p.MediaType }).IsUnique();
            e.HasOne(p => p.Profile).WithMany(p => p.Favorites).HasForeignKey(p => p.ProfileId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<WatchProgress>(e =>
        {
            e.Property(p => p.MediaType).HasMaxLength(10).IsRequired();
            e.HasIndex(p => new { p.ProfileId, p.TmdbId, p.MediaType, p.SeasonNumber, p.EpisodeNumber }).IsUnique();
            e.HasIndex(p => new { p.ProfileId, p.UpdatedAt });
            e.HasOne(p => p.Profile).WithMany(p => p.Progress).HasForeignKey(p => p.ProfileId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

