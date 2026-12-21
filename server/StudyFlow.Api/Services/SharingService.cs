using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StudyFlow.Api.Contracts;
using StudyFlow.Api.Data;
using StudyFlow.Api.Options;

namespace StudyFlow.Api.Services;

public enum SharingFailure
{
    None,

    /// <summary>La cuenta autenticada ya no existe (401).</summary>
    UnknownAccount,

    /// <summary>Publicación inexistente o no visible (indistinguibles: 404).</summary>
    NotFound,

    /// <summary>El Id de la publicación pertenece a otra cuenta.</summary>
    Conflict,

    PostLimit,

    /// <summary>Un logro de la vitrina no tiene publicación del autor.</summary>
    NotShared,

    /// <summary>Reacción a una publicación propia.</summary>
    OwnPost
}

public sealed record SharingResult<T>(T? Value, SharingFailure Failure)
    where T : class
{
    public static SharingResult<T> Success(T value) => new(value, SharingFailure.None);

    public static SharingResult<T> Fail(SharingFailure failure) => new(null, failure);
}

/// <summary>Publicación ya validada (<c>InputValidator.ValidateNewPost</c>) lista para guardar.</summary>
public sealed record NewPost(
    Guid Id,
    SharedPostKind Kind,
    string? AchievementId,
    DateOnly? WeekStart,
    int? GoalMinutes,
    DateTime OccurredAtUtc);

/// <summary>Resultado de publicar: <see cref="Created"/> es <c>false</c> si ya existía (mismo Id o misma clave natural).</summary>
public sealed record CreatePostOutcome(PostDto Post, bool Created);

public interface ISharingService
{
    /// <summary>
    /// Publica de forma idempotente: si ya hay una publicación propia con ese Id o con la misma clave natural (logro o
    /// semana), la devuelve sin crear otra. Fallos: <see cref="SharingFailure.Conflict"/> (Id de otra cuenta),
    /// <see cref="SharingFailure.PostLimit"/> y <see cref="SharingFailure.UnknownAccount"/>.
    /// </summary>
    Task<SharingResult<CreatePostOutcome>> CreatePostAsync(Guid accountId, NewPost post, CancellationToken cancellationToken);

    /// <summary>
    /// Publicaciones propias, más recientes primero: todas las de logro y las metas más recientes
    /// (<see cref="SharingOptions.RecentWeeklyGoals"/>); <paramref name="kind"/> filtra por tipo.
    /// </summary>
    Task<PostsResponse> GetMyPostsAsync(Guid accountId, SharedPostKind? kind, CancellationToken cancellationToken);

    /// <summary>Idempotente. Borra la publicación propia, sus reacciones y su entrada en la vitrina en una transacción.</summary>
    Task DeletePostAsync(Guid accountId, Guid postId, CancellationToken cancellationToken);

    /// <summary>
    /// Sustituye la vitrina (Id ya validados: conocidos, sin repetidos y como mucho <see cref="ShowcaseItem.MaxItems"/>).
    /// Fallos: <see cref="SharingFailure.NotShared"/> y <see cref="SharingFailure.UnknownAccount"/>.
    /// </summary>
    Task<SharingResult<ShowcaseResponse>> SetShowcaseAsync(
        Guid accountId, IReadOnlyList<string> achievementIds, CancellationToken cancellationToken);

    /// <summary>Vitrina y logros compartidos de una amistad actual sin bloqueos; <c>null</c> en cualquier otro caso.</summary>
    Task<FriendProfileResponse?> GetFriendProfileAsync(Guid accountId, Guid friendId, CancellationToken cancellationToken);

    /// <summary>
    /// Publicaciones propias y de amistades actuales sin bloqueo, de más reciente a más antigua por
    /// <c>(CreatedAtUtc, Id)</c>, a partir de <paramref name="before"/> (excluido).
    /// </summary>
    Task<FeedResponse> GetFeedAsync(Guid accountId, FeedCursor? before, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Pone o sustituye la reacción de la cuenta. Fallos: <see cref="SharingFailure.NotFound"/> (inexistente o no
    /// visible), <see cref="SharingFailure.OwnPost"/> y <see cref="SharingFailure.UnknownAccount"/>.
    /// </summary>
    Task<SharingResult<ReactionSummaryDto>> SetReactionAsync(
        Guid accountId, Guid postId, ReactionType type, CancellationToken cancellationToken);

    /// <summary>Retira la reacción de la cuenta (idempotente). Fallo: <see cref="SharingFailure.NotFound"/>.</summary>
    Task<SharingResult<ReactionSummaryDto>> RemoveReactionAsync(Guid accountId, Guid postId, CancellationToken cancellationToken);

    /// <summary>
    /// Borra las publicaciones, la vitrina y las reacciones de la cuenta (también las suyas en publicaciones ajenas).
    /// No abre transacción: el llamador debe ejecutarlo dentro de la misma que el borrado de la cuenta.
    /// </summary>
    Task DeleteSharingDataAsync(Guid accountId, CancellationToken cancellationToken);
}

/// <summary>
/// Publicaciones, vitrina, perfil de amistades, actividad y reacciones. Los duplicados los impiden los índices únicos
/// (Id, clave natural de la publicación y clave de la reacción); ante una violación de unicidad por peticiones
/// simultáneas se relee y se responde como si ya existiera. El límite de publicaciones es orientativo (se cuenta sin
/// bloquear filas), como los de <see cref="FriendsService"/>.
/// </summary>
public sealed partial class SharingService(
    AppDbContext db,
    IOptions<SharingOptions> options,
    TimeProvider timeProvider,
    ILogger<SharingService> logger) : ISharingService
{
    /// <summary>Intentos al sustituir la vitrina ante otra sustitución simultánea.</summary>
    private const int MaxShowcaseAttempts = 3;

    public async Task<SharingResult<CreatePostOutcome>> CreatePostAsync(
        Guid accountId, NewPost post, CancellationToken cancellationToken)
    {
        var existing = await FindExistingAsync(accountId, post, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return existing;
        }

        var count = await db.SharedPosts.CountAsync(p => p.AuthorId == accountId, cancellationToken).ConfigureAwait(false);
        if (count >= options.Value.MaxPostsPerAccount)
        {
            return SharingResult<CreatePostOutcome>.Fail(SharingFailure.PostLimit);
        }

        var entity = new SharedPost
        {
            Id = post.Id,
            AuthorId = accountId,
            Kind = post.Kind,
            AchievementId = post.AchievementId,
            WeekStart = post.WeekStart,
            GoalMinutes = post.GoalMinutes,
            OccurredAtUtc = post.OccurredAtUtc,
            CreatedAtUtc = UtcNow()
        };

        db.SharedPosts.Add(entity);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (DbErrors.IsUniqueViolation(ex))
        {
            // Otra petición guardó a la vez el mismo Id o la misma clave natural: se responde con la existente.
            db.ChangeTracker.Clear();
            return await FindExistingAsync(accountId, post, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Violación de unicidad al publicar sin publicación existente.", ex);
        }
        catch (DbUpdateException ex) when (DbErrors.IsForeignKeyViolation(ex))
        {
            db.ChangeTracker.Clear();
            return SharingResult<CreatePostOutcome>.Fail(SharingFailure.UnknownAccount);
        }
        finally
        {
            db.ChangeTracker.Clear();
        }

        LogPostCreated(entity.Id, accountId, entity.Kind);
        return SharingResult<CreatePostOutcome>.Success(new CreatePostOutcome(ToDto(entity), Created: true));
    }

    public async Task<PostsResponse> GetMyPostsAsync(
        Guid accountId, SharedPostKind? kind, CancellationToken cancellationToken)
    {
        var items = new List<PostRow>();
        if (kind is null or SharedPostKind.Achievement)
        {
            items.AddRange(await QueryPosts(accountId, SharedPostKind.Achievement)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false));
        }

        if (kind is null or SharedPostKind.WeeklyGoal)
        {
            // Las más recientes por semana (no por fecha de publicación: una meta antigua puede publicarse tarde).
            items.AddRange(await db.SharedPosts
                .AsNoTracking()
                .Where(p => p.AuthorId == accountId && p.Kind == SharedPostKind.WeeklyGoal)
                .OrderByDescending(p => p.WeekStart)
                .Take(options.Value.RecentWeeklyGoals)
                .Select(p => new PostRow(p.Id, p.Kind, p.AchievementId, p.WeekStart, p.GoalMinutes, p.OccurredAtUtc, p.CreatedAtUtc))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false));
        }

        return new PostsResponse(items
            .OrderByDescending(p => p.CreatedAtUtc)
            .ThenByDescending(p => p.Id)
            .Select(ToDto)
            .ToList());
    }

    public async Task DeletePostAsync(Guid accountId, Guid postId, CancellationToken cancellationToken)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        var deleted = await strategy.ExecuteAsync(
            ct => DeletePostInTransactionAsync(accountId, postId, ct),
            cancellationToken).ConfigureAwait(false);

        if (deleted)
        {
            LogPostDeleted(postId, accountId);
        }
    }

    public async Task<SharingResult<ShowcaseResponse>> SetShowcaseAsync(
        Guid accountId, IReadOnlyList<string> achievementIds, CancellationToken cancellationToken)
    {
        if (!await AreSharedAsync(accountId, achievementIds, cancellationToken).ConfigureAwait(false))
        {
            return SharingResult<ShowcaseResponse>.Fail(SharingFailure.NotShared);
        }

        var strategy = db.Database.CreateExecutionStrategy();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var shared = await strategy.ExecuteAsync(
                    ct => ReplaceShowcaseInTransactionAsync(accountId, achievementIds, ct),
                    cancellationToken).ConfigureAwait(false);
                return shared
                    ? SharingResult<ShowcaseResponse>.Success(new ShowcaseResponse(achievementIds.ToList()))
                    : SharingResult<ShowcaseResponse>.Fail(SharingFailure.NotShared);
            }
            catch (Exception ex) when (attempt < MaxShowcaseAttempts && DbErrors.IsUniqueViolation(ex))
            {
                // Otra sustitución simultánea de la misma vitrina: se reintenta y gana la última.
                db.ChangeTracker.Clear();
            }
            catch (Exception ex) when (DbErrors.IsForeignKeyViolation(ex))
            {
                db.ChangeTracker.Clear();
                return SharingResult<ShowcaseResponse>.Fail(SharingFailure.UnknownAccount);
            }
        }
    }

    public async Task<FriendProfileResponse?> GetFriendProfileAsync(
        Guid accountId, Guid friendId, CancellationToken cancellationToken)
    {
        if (!await SocialQueries.IsVisibleFriendAsync(db, accountId, friendId, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var displayName = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == friendId)
            .Select(u => u.DisplayName)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (displayName is null)
        {
            return null;
        }

        var achievements = (await QueryPosts(friendId, SharedPostKind.Achievement)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false))
            .Select(ToDto)
            .ToList();

        var showcaseIds = await db.ShowcaseItems
            .AsNoTracking()
            .Where(i => i.UserId == friendId)
            .OrderBy(i => i.Position)
            .Select(i => i.AchievementId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Solo los logros con publicación vigente (defensa ante una retirada simultánea).
        var byAchievement = achievements.ToDictionary(p => p.AchievementId!, StringComparer.Ordinal);
        var showcase = showcaseIds
            .Where(byAchievement.ContainsKey)
            .Select(id => byAchievement[id])
            .ToList();

        return new FriendProfileResponse(friendId, displayName, showcase, achievements);
    }

    public async Task<FeedResponse> GetFeedAsync(
        Guid accountId, FeedCursor? before, int limit, CancellationToken cancellationToken)
    {
        var authorIds = await GetVisibleAuthorIdsAsync(accountId, cancellationToken).ConfigureAwait(false);

        var query = db.SharedPosts.AsNoTracking().Where(p => authorIds.Contains(p.AuthorId));
        if (before is { } cursor)
        {
            var createdAt = cursor.CreatedAtUtc;
            var id = cursor.Id;
            query = query.Where(p => p.CreatedAtUtc < createdAt || (p.CreatedAtUtc == createdAt && p.Id.CompareTo(id) < 0));
        }

        var rows = await query
            .OrderByDescending(p => p.CreatedAtUtc)
            .ThenByDescending(p => p.Id)
            .Take(limit + 1)
            .Select(p => new
            {
                Post = new PostRow(p.Id, p.Kind, p.AchievementId, p.WeekStart, p.GoalMinutes, p.OccurredAtUtc, p.CreatedAtUtc),
                p.AuthorId,
                AuthorName = p.Author!.DisplayName
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var page = rows.Take(limit).ToList();
        var summaries = await GetSummariesAsync(accountId, page.Select(r => r.Post.Id).ToList(), cancellationToken)
            .ConfigureAwait(false);

        var items = page
            .Select(r =>
            {
                var dto = ToDto(r.Post);
                return new FeedItemDto(
                    dto.Id, dto.Kind, dto.AchievementId, dto.WeekStart, dto.GoalMinutes, dto.OccurredAtUtc, dto.CreatedAtUtc,
                    new PostAuthorDto(r.AuthorId, r.AuthorName),
                    r.AuthorId == accountId,
                    summaries[r.Post.Id]);
            })
            .ToList();

        var nextCursor = rows.Count > limit
            ? new FeedCursor(page[^1].Post.CreatedAtUtc, page[^1].Post.Id).Encode()
            : null;

        return new FeedResponse(items, nextCursor);
    }

    public async Task<SharingResult<ReactionSummaryDto>> SetReactionAsync(
        Guid accountId, Guid postId, ReactionType type, CancellationToken cancellationToken)
    {
        var authorId = await FindVisibleAuthorAsync(accountId, postId, cancellationToken).ConfigureAwait(false);
        if (authorId is null)
        {
            return SharingResult<ReactionSummaryDto>.Fail(SharingFailure.NotFound);
        }

        if (authorId == accountId)
        {
            return SharingResult<ReactionSummaryDto>.Fail(SharingFailure.OwnPost);
        }

        var strategy = db.Database.CreateExecutionStrategy();
        bool stored;
        try
        {
            stored = await strategy.ExecuteAsync(
                ct => UpsertReactionInTransactionAsync(accountId, postId, authorId.Value, type, ct),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (DbErrors.IsUniqueViolation(ex))
        {
            // Otra petición de la misma cuenta guardó su reacción a la vez: esta (la última) la sustituye.
            db.ChangeTracker.Clear();
            stored = await UpdateReactionAsync(accountId, postId, type, cancellationToken).ConfigureAwait(false) > 0;
        }
        catch (Exception ex) when (DbErrors.IsForeignKeyViolation(ex))
        {
            // La publicación se retiró (o la cuenta se borró) mientras tanto.
            db.ChangeTracker.Clear();
            return SharingResult<ReactionSummaryDto>.Fail(
                await db.Users.AnyAsync(u => u.Id == accountId, cancellationToken).ConfigureAwait(false)
                    ? SharingFailure.NotFound
                    : SharingFailure.UnknownAccount);
        }

        if (!stored)
        {
            return SharingResult<ReactionSummaryDto>.Fail(SharingFailure.NotFound);
        }

        return SharingResult<ReactionSummaryDto>.Success(
            await GetSummaryAsync(accountId, postId, cancellationToken).ConfigureAwait(false));
    }

    public async Task<SharingResult<ReactionSummaryDto>> RemoveReactionAsync(
        Guid accountId, Guid postId, CancellationToken cancellationToken)
    {
        if (await FindVisibleAuthorAsync(accountId, postId, cancellationToken).ConfigureAwait(false) is null)
        {
            return SharingResult<ReactionSummaryDto>.Fail(SharingFailure.NotFound);
        }

        await db.PostReactions
            .Where(r => r.PostId == postId && r.UserId == accountId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);

        return SharingResult<ReactionSummaryDto>.Success(
            await GetSummaryAsync(accountId, postId, cancellationToken).ConfigureAwait(false));
    }

    public async Task DeleteSharingDataAsync(Guid accountId, CancellationToken cancellationToken)
    {
        await db.PostReactions
            .Where(r => r.UserId == accountId || db.SharedPosts.Any(p => p.Id == r.PostId && p.AuthorId == accountId))
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await db.ShowcaseItems
            .Where(i => i.UserId == accountId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
        await db.SharedPosts
            .Where(p => p.AuthorId == accountId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Publicación que hace innecesario crear otra: la del mismo Id (si es de otra cuenta, conflicto) o la propia con
    /// la misma clave natural. <c>null</c> si no hay ninguna.
    /// </summary>
    private async Task<SharingResult<CreatePostOutcome>?> FindExistingAsync(
        Guid accountId, NewPost post, CancellationToken cancellationToken)
    {
        var byId = await db.SharedPosts
            .AsNoTracking()
            .Where(p => p.Id == post.Id)
            .Select(p => new
            {
                p.AuthorId,
                Row = new PostRow(p.Id, p.Kind, p.AchievementId, p.WeekStart, p.GoalMinutes, p.OccurredAtUtc, p.CreatedAtUtc)
            })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (byId is not null)
        {
            return byId.AuthorId == accountId
                ? Existing(byId.Row)
                : SharingResult<CreatePostOutcome>.Fail(SharingFailure.Conflict);
        }

        var own = db.SharedPosts.AsNoTracking().Where(p => p.AuthorId == accountId && p.Kind == post.Kind);
        own = post.Kind == SharedPostKind.Achievement
            ? own.Where(p => p.AchievementId == post.AchievementId)
            : own.Where(p => p.WeekStart == post.WeekStart);

        var byKey = await own
            .Select(p => new PostRow(p.Id, p.Kind, p.AchievementId, p.WeekStart, p.GoalMinutes, p.OccurredAtUtc, p.CreatedAtUtc))
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return byKey is null ? null : Existing(byKey);

        static SharingResult<CreatePostOutcome> Existing(PostRow row) =>
            SharingResult<CreatePostOutcome>.Success(new CreatePostOutcome(ToDto(row), Created: false));
    }

    private IQueryable<PostRow> QueryPosts(Guid authorId, SharedPostKind kind) =>
        db.SharedPosts
            .AsNoTracking()
            .Where(p => p.AuthorId == authorId && p.Kind == kind)
            .OrderByDescending(p => p.CreatedAtUtc)
            .ThenByDescending(p => p.Id)
            .Select(p => new PostRow(p.Id, p.Kind, p.AchievementId, p.WeekStart, p.GoalMinutes, p.OccurredAtUtc, p.CreatedAtUtc));

    /// <summary>
    /// Borra la publicación propia, sus reacciones y su logro de la vitrina. La primera sentencia escribe (en SQLite
    /// evita el bloqueo mutuo entre transacciones). Devuelve <c>false</c> si no había nada que borrar.
    /// </summary>
    private async Task<bool> DeletePostInTransactionAsync(Guid accountId, Guid postId, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();

        var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await db.PostReactions
                .Where(r => r.PostId == postId && db.SharedPosts.Any(p => p.Id == postId && p.AuthorId == accountId))
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);
            await db.ShowcaseItems
                .Where(i => i.UserId == accountId && db.SharedPosts.Any(p => p.Id == postId
                    && p.AuthorId == accountId
                    && p.Kind == SharedPostKind.Achievement
                    && p.AchievementId == i.AchievementId))
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);
            var deleted = await db.SharedPosts
                .Where(p => p.Id == postId && p.AuthorId == accountId)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return deleted > 0;
        }
    }

    private async Task<bool> AreSharedAsync(
        Guid accountId, IReadOnlyList<string> achievementIds, CancellationToken cancellationToken)
    {
        if (achievementIds.Count == 0)
        {
            return true;
        }

        var ids = achievementIds.ToList();
        var shared = await db.SharedPosts
            .AsNoTracking()
            .Where(p => p.AuthorId == accountId && p.Kind == SharedPostKind.Achievement && ids.Contains(p.AchievementId!))
            .Select(p => p.AchievementId!)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return ids.All(id => shared.Contains(id, StringComparer.Ordinal));
    }

    /// <summary>
    /// Borra la vitrina y guarda la nueva (primero se escribe). Dentro de la transacción vuelve a comprobar que todos
    /// los logros siguen publicados; si alguno se retiró a la vez, no confirma y devuelve <c>false</c>.
    /// </summary>
    private async Task<bool> ReplaceShowcaseInTransactionAsync(
        Guid accountId, IReadOnlyList<string> achievementIds, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();

        var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            await db.ShowcaseItems
                .Where(i => i.UserId == accountId)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);

            for (var position = 0; position < achievementIds.Count; position++)
            {
                db.ShowcaseItems.Add(new ShowcaseItem
                {
                    UserId = accountId,
                    Position = position,
                    AchievementId = achievementIds[position]
                });
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            db.ChangeTracker.Clear();

            if (!await AreSharedAsync(accountId, achievementIds, cancellationToken).ConfigureAwait(false))
            {
                // Sin Commit: la vitrina anterior se conserva.
                return false;
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
    }

    /// <summary>
    /// Escribe la reacción (actualiza o inserta) y, en la misma transacción, vuelve a comprobar que la publicación
    /// sigue siendo visible: si la amistad se eliminó o hubo un bloqueo mientras tanto, no confirma y devuelve
    /// <c>false</c>. Primero se escribe y después se lee, como en <see cref="FriendsService"/>. Las violaciones de
    /// unicidad o de FK se propagan al llamador.
    /// </summary>
    private async Task<bool> UpsertReactionInTransactionAsync(
        Guid accountId, Guid postId, Guid authorId, ReactionType type, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();

        var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            if (await UpdateReactionAsync(accountId, postId, type, cancellationToken).ConfigureAwait(false) == 0)
            {
                db.PostReactions.Add(new PostReaction
                {
                    PostId = postId,
                    UserId = accountId,
                    Type = type,
                    CreatedAtUtc = UtcNow()
                });
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                db.ChangeTracker.Clear();
            }

            if (!await SocialQueries.IsVisibleFriendAsync(db, accountId, authorId, cancellationToken).ConfigureAwait(false))
            {
                // Sin Commit: la reacción se descarta.
                return false;
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
    }

    private Task<int> UpdateReactionAsync(Guid accountId, Guid postId, ReactionType type, CancellationToken cancellationToken)
    {
        var now = UtcNow();
        return db.PostReactions
            .Where(r => r.PostId == postId && r.UserId == accountId)
            .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Type, type)
                    .SetProperty(r => r.CreatedAtUtc, now),
                cancellationToken);
    }

    /// <summary>Autor de la publicación si la cuenta puede verla (propia o de una amistad sin bloqueo); si no, <c>null</c>.</summary>
    private async Task<Guid?> FindVisibleAuthorAsync(Guid accountId, Guid postId, CancellationToken cancellationToken)
    {
        var authorId = await db.SharedPosts
            .AsNoTracking()
            .Where(p => p.Id == postId)
            .Select(p => (Guid?)p.AuthorId)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (authorId is null || authorId == accountId)
        {
            return authorId;
        }

        return await SocialQueries.IsVisibleFriendAsync(db, accountId, authorId.Value, cancellationToken).ConfigureAwait(false)
            ? authorId
            : null;
    }

    /// <summary>La propia cuenta y sus amistades actuales sin bloqueo en ningún sentido (como mucho MaxFriends + 1).</summary>
    private async Task<List<Guid>> GetVisibleAuthorIdsAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var friends = await db.Friendships
            .AsNoTracking()
            .Where(f => f.UserLowId == accountId)
            .Select(f => f.UserHighId)
            .Concat(db.Friendships.Where(f => f.UserHighId == accountId).Select(f => f.UserLowId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var blocked = await db.Blocks
            .AsNoTracking()
            .Where(b => b.BlockerId == accountId || b.BlockedId == accountId)
            .Select(b => b.BlockerId == accountId ? b.BlockedId : b.BlockerId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var visible = friends.Except(blocked).ToList();
        visible.Add(accountId);
        return visible;
    }

    private async Task<ReactionSummaryDto> GetSummaryAsync(Guid accountId, Guid postId, CancellationToken cancellationToken) =>
        (await GetSummariesAsync(accountId, [postId], cancellationToken).ConfigureAwait(false))[postId];

    /// <summary>Recuentos por tipo y reacción propia de cada publicación (dos consultas para toda la página).</summary>
    private async Task<Dictionary<Guid, ReactionSummaryDto>> GetSummariesAsync(
        Guid accountId, List<Guid> postIds, CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, ReactionSummaryDto>();
        if (postIds.Count == 0)
        {
            return result;
        }

        var counts = await db.PostReactions
            .AsNoTracking()
            .Where(r => postIds.Contains(r.PostId))
            .GroupBy(r => new { r.PostId, r.Type })
            .Select(g => new { g.Key.PostId, g.Key.Type, Count = g.Count() })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var mine = await db.PostReactions
            .AsNoTracking()
            .Where(r => r.UserId == accountId && postIds.Contains(r.PostId))
            .Select(r => new { r.PostId, r.Type })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var postId in postIds)
        {
            int Count(ReactionType type) =>
                counts.FirstOrDefault(c => c.PostId == postId && c.Type == type)?.Count ?? 0;

            var own = mine.FirstOrDefault(m => m.PostId == postId);
            result[postId] = new ReactionSummaryDto(
                Count(ReactionType.Applause),
                Count(ReactionType.Cheer),
                Count(ReactionType.Fire),
                Count(ReactionType.Party),
                own is null ? null : SharingNames.ToReactionName(own.Type));
        }

        return result;
    }

    private static PostDto ToDto(SharedPost post) =>
        ToDto(new PostRow(post.Id, post.Kind, post.AchievementId, post.WeekStart, post.GoalMinutes, post.OccurredAtUtc, post.CreatedAtUtc));

    private static PostDto ToDto(PostRow row) =>
        new(row.Id, SharingNames.ToKindName(row.Kind), row.AchievementId, row.WeekStart, row.GoalMinutes,
            row.OccurredAtUtc, row.CreatedAtUtc);

    private DateTime UtcNow() => timeProvider.GetUtcNow().UtcDateTime;

    /// <summary>Proyección de una publicación (la conversión a nombres se hace en memoria).</summary>
    private sealed record PostRow(
        Guid Id,
        SharedPostKind Kind,
        string? AchievementId,
        DateOnly? WeekStart,
        int? GoalMinutes,
        DateTime OccurredAtUtc,
        DateTime CreatedAtUtc);

    [LoggerMessage(Level = LogLevel.Information, Message = "Publicación {PostId} ({Kind}) creada por {AccountId}.")]
    private partial void LogPostCreated(Guid postId, Guid accountId, SharedPostKind kind);

    [LoggerMessage(Level = LogLevel.Information, Message = "Publicación {PostId} retirada por {AccountId}.")]
    private partial void LogPostDeleted(Guid postId, Guid accountId);
}

/// <summary>Nombres del contrato JSON de los tipos de publicación y de reacción.</summary>
public static class SharingNames
{
    public static string ToKindName(SharedPostKind kind) => kind switch
    {
        SharedPostKind.Achievement => PostKinds.Achievement,
        SharedPostKind.WeeklyGoal => PostKinds.WeeklyGoal,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Tipo de publicación desconocido.")
    };

    /// <summary>Exacto, en minúsculas.</summary>
    public static SharedPostKind? ParseKind(string? name) => name switch
    {
        PostKinds.Achievement => SharedPostKind.Achievement,
        PostKinds.WeeklyGoal => SharedPostKind.WeeklyGoal,
        _ => null
    };

    public static string ToReactionName(ReactionType type) => type switch
    {
        ReactionType.Applause => ReactionTypes.Applause,
        ReactionType.Cheer => ReactionTypes.Cheer,
        ReactionType.Fire => ReactionTypes.Fire,
        ReactionType.Party => ReactionTypes.Party,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Tipo de reacción desconocido.")
    };

    /// <summary>Exacto, en minúsculas.</summary>
    public static ReactionType? ParseReaction(string? name) => name switch
    {
        ReactionTypes.Applause => ReactionType.Applause,
        ReactionTypes.Cheer => ReactionType.Cheer,
        ReactionTypes.Fire => ReactionType.Fire,
        ReactionTypes.Party => ReactionType.Party,
        _ => null
    };
}
