using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace StudyFlow.Api.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options)
{
    // Las fechas se guardan en UTC y se leen siempre con Kind = Utc (SQL Server y SQLite lo pierden).
    private static readonly ValueConverter<DateTime, DateTime> UtcConverter =
        new(v => v.ToUniversalTime(), v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private static readonly ValueConverter<DateTime?, DateTime?> NullableUtcConverter =
        new(v => v.HasValue ? v.Value.ToUniversalTime() : v,
            v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);

    public DbSet<RefreshSession> RefreshSessions => Set<RefreshSession>();

    public DbSet<EmailCode> EmailCodes => Set<EmailCode>();

    public DbSet<Invitation> Invitations => Set<Invitation>();

    public DbSet<FriendRequest> FriendRequests => Set<FriendRequest>();

    public DbSet<Friendship> Friendships => Set<Friendship>();

    public DbSet<Block> Blocks => Set<Block>();

    public DbSet<Report> Reports => Set<Report>();

    public DbSet<SharedPost> SharedPosts => Set<SharedPost>();

    public DbSet<PostReaction> PostReactions => Set<PostReaction>();

    public DbSet<ShowcaseItem> ShowcaseItems => Set<ShowcaseItem>();

    public DbSet<Challenge> Challenges => Set<Challenge>();

    public DbSet<ChallengeParticipant> ChallengeParticipants => Set<ChallengeParticipant>();

    public DbSet<ChallengeContribution> ChallengeContributions => Set<ChallengeContribution>();

    public DbSet<StudyRoom> StudyRooms => Set<StudyRoom>();

    public DbSet<StudyRoomRun> StudyRoomRuns => Set<StudyRoomRun>();

    public DbSet<StudyRoomParticipant> StudyRoomParticipants => Set<StudyRoomParticipant>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<AppUser>(user =>
        {
            user.Property(u => u.DisplayName)
                .HasMaxLength(AppUser.DisplayNameMaxStorageLength)
                .IsRequired();
            user.Property(u => u.CreatedAtUtc).HasConversion(UtcConverter);
            // Las filas existentes reciben true en la migración. El centinela es true para que EF no omita un
            // false explícito en un INSERT (con el centinela por defecto, false se trataría como "sin valor").
            user.Property(u => u.AcceptsFriendRequests)
                .HasDefaultValue(true)
                .HasSentinel(true);
        });

        builder.Entity<RefreshSession>(session =>
        {
            session.ToTable("RefreshSessions");
            session.HasKey(s => s.Id);
            session.Property(s => s.Id).ValueGeneratedNever();

            session.Property(s => s.TokenHash)
                .HasMaxLength(RefreshSession.TokenHashLength)
                .IsFixedLength()
                .IsRequired();
            session.HasIndex(s => s.TokenHash).IsUnique();

            session.Property(s => s.DeviceName).HasMaxLength(RefreshSession.DeviceNameMaxLength);
            session.Property(s => s.SecurityStampDigest)
                .HasMaxLength(RefreshSession.SecurityStampDigestLength)
                .IsFixedLength()
                .IsUnicode(false);
            session.Property(s => s.CreatedAtUtc).HasConversion(UtcConverter);
            session.Property(s => s.ExpiresAtUtc).HasConversion(UtcConverter);
            session.Property(s => s.RevokedAtUtc)
                .HasConversion(NullableUtcConverter)
                .IsConcurrencyToken();
            session.Property(s => s.ReplacedBySessionId).IsConcurrencyToken();

            session.HasIndex(s => s.UserId);
            session.HasIndex(s => s.FamilyId);

            session.HasOne(s => s.User)
                .WithMany()
                .HasForeignKey(s => s.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<EmailCode>(code =>
        {
            code.ToTable("EmailCodes");
            code.HasKey(c => c.Id);
            code.Property(c => c.Id).ValueGeneratedNever();
            code.Property(c => c.Purpose).HasConversion<int>();
            // Hex en minúsculas de SHA-256: char(64) en SQL Server.
            code.Property(c => c.CodeHash)
                .HasMaxLength(EmailCode.CodeHashLength)
                .IsFixedLength()
                .IsUnicode(false)
                .IsRequired();
            code.Property(c => c.CreatedAtUtc).HasConversion(UtcConverter);
            code.Property(c => c.ExpiresAtUtc).HasConversion(UtcConverter);
            code.Property(c => c.WindowStartedAtUtc).HasConversion(UtcConverter);

            // Un código activo por cuenta y finalidad.
            code.HasIndex(c => new { c.UserId, c.Purpose }).IsUnique();

            code.HasOne(c => c.User)
                .WithMany()
                .HasForeignKey(c => c.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        ConfigureSocial(builder);
    }

    /// <summary>
    /// Invitaciones, solicitudes y amistades. Las tablas con dos FK a <c>AspNetUsers</c> usan
    /// <see cref="DeleteBehavior.Restrict"/> (SQL Server no admite varias rutas de cascada): antes de borrar
    /// una cuenta hay que borrar sus datos sociales (<c>IFriendsService.DeleteSocialDataAsync</c>).
    /// </summary>
    private static void ConfigureSocial(ModelBuilder builder)
    {
        builder.Entity<Invitation>(invitation =>
        {
            invitation.ToTable("Invitations");
            invitation.HasKey(i => i.OwnerId);

            invitation.Property(i => i.CodeHash)
                .HasMaxLength(Invitation.CodeHashLength)
                .IsFixedLength()
                .IsRequired();
            invitation.HasIndex(i => i.CodeHash).IsUnique();

            invitation.Property(i => i.CreatedAtUtc).HasConversion(UtcConverter);
            invitation.Property(i => i.ExpiresAtUtc).HasConversion(UtcConverter);

            invitation.HasOne(i => i.Owner)
                .WithOne()
                .HasForeignKey<Invitation>(i => i.OwnerId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<FriendRequest>(request =>
        {
            request.ToTable("FriendRequests");
            request.HasKey(r => r.Id);
            request.Property(r => r.Id).ValueGeneratedNever();
            request.Property(r => r.CreatedAtUtc).HasConversion(UtcConverter);

            // Una solicitud pendiente por pareja, en cualquier sentido.
            request.HasIndex(r => new { r.UserLowId, r.UserHighId }).IsUnique();
            request.HasIndex(r => r.SenderId);
            request.HasIndex(r => r.RecipientId);

            request.HasOne(r => r.Sender)
                .WithMany()
                .HasForeignKey(r => r.SenderId)
                .OnDelete(DeleteBehavior.Restrict);
            request.HasOne(r => r.Recipient)
                .WithMany()
                .HasForeignKey(r => r.RecipientId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Friendship>(friendship =>
        {
            friendship.ToTable("Friendships");
            // Una amistad por pareja: la clave es la pareja ordenada.
            friendship.HasKey(f => new { f.UserLowId, f.UserHighId });
            friendship.HasIndex(f => f.UserHighId);
            friendship.Property(f => f.CreatedAtUtc).HasConversion(UtcConverter);

            friendship.HasOne(f => f.UserLow)
                .WithMany()
                .HasForeignKey(f => f.UserLowId)
                .OnDelete(DeleteBehavior.Restrict);
            friendship.HasOne(f => f.UserHigh)
                .WithMany()
                .HasForeignKey(f => f.UserHighId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        ConfigureSafety(builder);
        ConfigureSharing(builder);
        ConfigureChallenges(builder);
        ConfigureRooms(builder);
    }

    /// <summary>
    /// Bloqueos y reportes. Todas las FK a <c>AspNetUsers</c> son <see cref="DeleteBehavior.Restrict"/>: al borrar
    /// una cuenta, sus bloqueos se borran y sus reportes se anonimizan antes (<c>DeleteSocialDataAsync</c>).
    /// </summary>
    private static void ConfigureSafety(ModelBuilder builder)
    {
        builder.Entity<Block>(block =>
        {
            block.ToTable("Blocks");
            block.HasKey(b => new { b.BlockerId, b.BlockedId });
            block.HasIndex(b => b.BlockedId);
            block.Property(b => b.CreatedAtUtc).HasConversion(UtcConverter);

            block.HasOne(b => b.Blocker)
                .WithMany()
                .HasForeignKey(b => b.BlockerId)
                .OnDelete(DeleteBehavior.Restrict);
            block.HasOne(b => b.Blocked)
                .WithMany()
                .HasForeignKey(b => b.BlockedId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Report>(report =>
        {
            report.ToTable("Reports");
            report.HasKey(r => r.Id);
            report.Property(r => r.Id).ValueGeneratedNever();

            report.Property(r => r.ReportedDisplayName)
                .HasMaxLength(AppUser.DisplayNameMaxStorageLength)
                .IsRequired();
            report.Property(r => r.Reason).HasMaxLength(Report.ReasonMaxLength).IsRequired();
            report.Property(r => r.Comment).HasMaxLength(Report.CommentMaxLength);
            report.Property(r => r.Status).HasMaxLength(Report.StatusMaxLength).IsRequired();
            report.Property(r => r.ResolutionNote).HasMaxLength(Report.ResolutionNoteMaxLength);
            report.Property(r => r.CreatedAtUtc).HasConversion(UtcConverter);
            report.Property(r => r.ResolvedAtUtc).HasConversion(NullableUtcConverter);

            // Como mucho un reporte abierto por emisor y cuenta reportada, aunque lleguen peticiones simultáneas.
            // Los anonimizados (FK nula) quedan fuera: SQL Server trata los NULL como iguales en un índice único.
            // Los corchetes son válidos en SQL Server y en SQLite.
            report.HasIndex(r => new { r.ReporterId, r.ReportedId })
                .IsUnique()
                .HasFilter("[Status] = 'open' AND [ReporterId] IS NOT NULL AND [ReportedId] IS NOT NULL")
                .HasDatabaseName("IX_Reports_ReporterId_ReportedId_Open");
            report.HasIndex(r => r.ReporterId);
            report.HasIndex(r => r.ReportedId);
            report.HasIndex(r => r.Status);

            report.HasOne(r => r.Reporter)
                .WithMany()
                .HasForeignKey(r => r.ReporterId)
                .OnDelete(DeleteBehavior.Restrict);
            report.HasOne(r => r.Reported)
                .WithMany()
                .HasForeignKey(r => r.ReportedId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    /// <summary>
    /// Publicaciones, reacciones y vitrina (etapa 3). <c>SharedPosts</c> y <c>ShowcaseItems</c> tienen cascada desde la
    /// cuenta; <c>PostReactions</c> la tiene desde la publicación y no desde la cuenta (SQL Server no admite dos rutas
    /// de cascada): las reacciones propias se borran a mano antes de borrar la cuenta.
    /// </summary>
    private static void ConfigureSharing(ModelBuilder builder)
    {
        builder.Entity<SharedPost>(post =>
        {
            post.ToTable("SharedPosts");
            post.HasKey(p => p.Id);
            post.Property(p => p.Id).ValueGeneratedNever();
            post.Property(p => p.Kind).HasConversion<byte>();
            post.Property(p => p.AchievementId).HasMaxLength(SharedPost.AchievementIdMaxLength);
            post.Property(p => p.OccurredAtUtc).HasConversion(UtcConverter);
            post.Property(p => p.CreatedAtUtc).HasConversion(UtcConverter);

            // Una publicación por logro y autor, y una de meta por semana y autor, aunque lleguen peticiones
            // simultáneas con Id distintos. Los corchetes son válidos en SQL Server y en SQLite.
            post.HasIndex(p => new { p.AuthorId, p.AchievementId })
                .IsUnique()
                .HasFilter("[Kind] = 1 AND [AchievementId] IS NOT NULL")
                .HasDatabaseName("IX_SharedPosts_AuthorId_AchievementId_Achievement");
            post.HasIndex(p => new { p.AuthorId, p.WeekStart })
                .IsUnique()
                .HasFilter("[Kind] = 2 AND [WeekStart] IS NOT NULL")
                .HasDatabaseName("IX_SharedPosts_AuthorId_WeekStart_WeeklyGoal");
            // Orden de la actividad (y desempate estable del cursor).
            post.HasIndex(p => new { p.CreatedAtUtc, p.Id })
                .IsDescending(true, true)
                .HasDatabaseName("IX_SharedPosts_CreatedAtUtc_Id");
            post.HasIndex(p => p.AuthorId);

            post.HasOne(p => p.Author)
                .WithMany()
                .HasForeignKey(p => p.AuthorId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<PostReaction>(reaction =>
        {
            reaction.ToTable("PostReactions");
            reaction.HasKey(r => new { r.PostId, r.UserId });
            reaction.HasIndex(r => r.UserId);
            reaction.Property(r => r.Type).HasConversion<byte>();
            reaction.Property(r => r.CreatedAtUtc).HasConversion(UtcConverter);

            reaction.HasOne(r => r.Post)
                .WithMany()
                .HasForeignKey(r => r.PostId)
                .OnDelete(DeleteBehavior.Cascade);
            reaction.HasOne(r => r.User)
                .WithMany()
                .HasForeignKey(r => r.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ShowcaseItem>(item =>
        {
            item.ToTable("ShowcaseItems", t => t.HasCheckConstraint(
                "CK_ShowcaseItems_Position", $"[Position] >= 0 AND [Position] < {ShowcaseItem.MaxItems}"));
            item.HasKey(i => new { i.UserId, i.Position });
            item.Property(i => i.AchievementId).HasMaxLength(SharedPost.AchievementIdMaxLength).IsRequired();
            item.HasIndex(i => new { i.UserId, i.AchievementId }).IsUnique();

            item.HasOne(i => i.User)
                .WithMany()
                .HasForeignKey(i => i.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    /// <summary>
    /// Retos cooperativos (etapa 4). Participantes y contribuciones tienen cascada desde el reto; ninguna FK a
    /// <c>AspNetUsers</c> la tiene: al borrar una cuenta, <c>IChallengesService.DeleteChallengeDataAsync</c> borra o
    /// anonimiza antes sus filas.
    /// </summary>
    private static void ConfigureChallenges(ModelBuilder builder)
    {
        builder.Entity<Challenge>(challenge =>
        {
            challenge.ToTable("Challenges");
            challenge.HasKey(c => c.Id);
            challenge.Property(c => c.Id).ValueGeneratedNever();
            challenge.Property(c => c.Title).HasMaxLength(Challenge.TitleMaxStorageLength).IsRequired();
            challenge.Property(c => c.TimeZoneId).HasMaxLength(Challenge.TimeZoneIdMaxLength).IsRequired();
            challenge.Property(c => c.CancelReason).HasMaxLength(Challenge.CancelReasonMaxLength);
            challenge.Property(c => c.StartUtc).HasConversion(UtcConverter);
            challenge.Property(c => c.EndUtc).HasConversion(UtcConverter);
            challenge.Property(c => c.SubmissionClosesUtc).HasConversion(UtcConverter);
            challenge.Property(c => c.CreatedAtUtc).HasConversion(UtcConverter);
            challenge.Property(c => c.CancelledAtUtc).HasConversion(NullableUtcConverter);
            challenge.Property(c => c.ConsolidatedAtUtc).HasConversion(NullableUtcConverter);

            challenge.HasIndex(c => c.OrganizerId);

            challenge.HasOne(c => c.Organizer)
                .WithMany()
                .HasForeignKey(c => c.OrganizerId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ChallengeParticipant>(participant =>
        {
            participant.ToTable("ChallengeParticipants");
            participant.HasKey(p => new { p.ChallengeId, p.Id });
            participant.Property(p => p.Id).ValueGeneratedNever();
            participant.Property(p => p.State).HasConversion<byte>();
            participant.Property(p => p.DisplayNameSnapshot)
                .HasMaxLength(AppUser.DisplayNameMaxStorageLength)
                .IsRequired();
            participant.Property(p => p.InvitedAtUtc).HasConversion(UtcConverter);
            participant.Property(p => p.JoinedAtUtc).HasConversion(NullableUtcConverter);
            participant.Property(p => p.LeftAtUtc).HasConversion(NullableUtcConverter);

            // Una fila por cuenta y reto aunque lleguen invitaciones simultáneas. Las anonimizadas (cuenta borrada)
            // quedan fuera. Los corchetes son válidos en SQL Server y en SQLite.
            participant.HasIndex(p => new { p.ChallengeId, p.AccountId })
                .IsUnique()
                .HasFilter("[AccountId] IS NOT NULL")
                .HasDatabaseName("IX_ChallengeParticipants_ChallengeId_AccountId");
            participant.HasIndex(p => p.AccountId);

            participant.HasOne(p => p.Challenge)
                .WithMany()
                .HasForeignKey(p => p.ChallengeId)
                .OnDelete(DeleteBehavior.Cascade);
            participant.HasOne(p => p.Account)
                .WithMany()
                .HasForeignKey(p => p.AccountId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ChallengeContribution>(contribution =>
        {
            contribution.ToTable("ChallengeContributions");
            contribution.HasKey(c => new { c.ChallengeId, c.UserId, c.SessionId });
            contribution.Property(c => c.StartedAtUtc).HasConversion(UtcConverter);
            contribution.Property(c => c.ReceivedAtUtc).HasConversion(UtcConverter);

            contribution.HasIndex(c => new { c.ChallengeId, c.UserId, c.DeviceId });
            contribution.HasIndex(c => c.UserId);

            contribution.HasOne(c => c.Challenge)
                .WithMany()
                .HasForeignKey(c => c.ChallengeId)
                .OnDelete(DeleteBehavior.Cascade);
            contribution.HasOne(c => c.User)
                .WithMany()
                .HasForeignKey(c => c.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    /// <summary>
    /// Salas de estudio (etapa 5). Tramos y participantes tienen cascada desde la sala; ninguna FK a
    /// <c>AspNetUsers</c> la tiene: al borrar una cuenta, <c>IRoomsService.DeleteRoomDataAsync</c> borra antes sus filas.
    /// </summary>
    private static void ConfigureRooms(ModelBuilder builder)
    {
        builder.Entity<StudyRoom>(room =>
        {
            room.ToTable("StudyRooms");
            room.HasKey(r => r.Id);
            room.Property(r => r.Id).ValueGeneratedNever();
            room.Property(r => r.EndReason).HasMaxLength(StudyRoom.EndReasonMaxLength);
            room.Property(r => r.CodeHash)
                .HasMaxLength(StudyRoom.CodeHashLength)
                .IsFixedLength();
            room.Property(r => r.CreatedAtUtc).HasConversion(UtcConverter);
            room.Property(r => r.StartedAtUtc).HasConversion(NullableUtcConverter);
            room.Property(r => r.EndedAtUtc).HasConversion(NullableUtcConverter);
            room.Property(r => r.CodeExpiresAtUtc).HasConversion(UtcConverter);

            // Un código vigente por sala; las terminadas lo liberan. Los corchetes son válidos en SQL Server y en SQLite.
            room.HasIndex(r => r.CodeHash)
                .IsUnique()
                .HasFilter("[CodeHash] IS NOT NULL")
                .HasDatabaseName("IX_StudyRooms_CodeHash");
            room.HasIndex(r => r.OrganizerId);
            // Borrado perezoso de las salas terminadas.
            room.HasIndex(r => r.EndedAtUtc);

            room.HasOne(r => r.Organizer)
                .WithMany()
                .HasForeignKey(r => r.OrganizerId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<StudyRoomRun>(run =>
        {
            run.ToTable("StudyRoomRuns");
            run.HasKey(r => new { r.RoomId, r.Index });
            run.Property(r => r.Index).ValueGeneratedNever();
            run.Property(r => r.StartUtc).HasConversion(UtcConverter);
            run.Property(r => r.EndUtc).HasConversion(NullableUtcConverter);

            // Como máximo un tramo abierto por sala, aunque lleguen dos reanudaciones a la vez.
            run.HasIndex(r => r.RoomId)
                .IsUnique()
                .HasFilter("[EndUtc] IS NULL")
                .HasDatabaseName("IX_StudyRoomRuns_RoomId_Open");

            run.HasOne(r => r.Room)
                .WithMany()
                .HasForeignKey(r => r.RoomId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<StudyRoomParticipant>(participant =>
        {
            participant.ToTable("StudyRoomParticipants");
            participant.HasKey(p => new { p.RoomId, p.AccountId });
            participant.Property(p => p.DisplayNameSnapshot)
                .HasMaxLength(AppUser.DisplayNameMaxStorageLength)
                .IsRequired();
            participant.Property(p => p.JoinedAtUtc).HasConversion(UtcConverter);
            participant.Property(p => p.LeftAtUtc).HasConversion(NullableUtcConverter);
            participant.Property(p => p.LastSeenUtc).HasConversion(NullableUtcConverter);

            // Salas en las que la cuenta está dentro (límite de una sala abierta, comprobado en transacción).
            participant.HasIndex(p => new { p.AccountId, p.LeftAtUtc, p.Removed })
                .HasDatabaseName("IX_StudyRoomParticipants_AccountId_Inside");

            participant.HasOne(p => p.Room)
                .WithMany()
                .HasForeignKey(p => p.RoomId)
                .OnDelete(DeleteBehavior.Cascade);
            participant.HasOne(p => p.Account)
                .WithMany()
                .HasForeignKey(p => p.AccountId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
