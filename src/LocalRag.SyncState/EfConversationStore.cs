using System.Text.Json;
using LocalRag.Shared;
using Microsoft.EntityFrameworkCore;

namespace LocalRag.SyncState;

public sealed class EfConversationStore(IDbContextFactory<SyncStateDbContext> contextFactory)
    : IConversationStore
{
    public async Task<Guid> CreateAsync(
        string userId,
        string title,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        var now = DateTimeOffset.UtcNow;
        var conversation = new Conversation
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Title = title,
            CreatedUtc = now,
            UpdatedUtc = now,
        };

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return conversation.Id;
    }

    public async Task<ConversationSnapshot?> GetAsync(
        Guid conversationId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var conversation = await db.Conversations
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.Id == conversationId && item.UserId == userId,
                cancellationToken)
            .ConfigureAwait(false);
        if (conversation is null)
        {
            return null;
        }

        var messages = await db.ConversationMessages
            .AsNoTracking()
            .Where(message => message.ConversationId == conversationId)
            .OrderBy(message => message.CreatedUtc)
            .ThenBy(message => message.Id)
            .Select(message => new
            {
                message.Role,
                message.Content,
                message.CitationsJson,
                message.CreatedUtc,
                message.TokenCount,
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return new ConversationSnapshot(
            conversation.Id,
            conversation.Title,
            conversation.CreatedUtc,
            conversation.UpdatedUtc,
            messages.Select(message => new ConversationMessageSnapshot(
                message.Role,
                message.Content,
                JsonSerializer.Deserialize<IReadOnlyList<Citation>>(message.CitationsJson)
                    ?? throw new InvalidOperationException("Stored conversation citations could not be deserialized."),
                message.CreatedUtc,
                message.TokenCount)).ToArray());
    }

    public async Task AppendMessageAsync(
        Guid conversationId,
        string userId,
        ChatRole role,
        string content,
        IReadOnlyList<Citation>? citations = null,
        int? tokenCount = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        ArgumentNullException.ThrowIfNull(content);
        if (role is not ChatRole.User and not ChatRole.Assistant)
        {
            throw new ArgumentOutOfRangeException(nameof(role), "Only user and assistant messages can be persisted.");
        }

        if (tokenCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tokenCount));
        }

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var conversation = await db.Conversations
            .SingleOrDefaultAsync(
                item => item.Id == conversationId && item.UserId == userId,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("The conversation does not exist or is not accessible to this user.");

        var now = DateTimeOffset.UtcNow;
        db.ConversationMessages.Add(new ConversationMessage
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId,
            Role = role,
            Content = content,
            CitationsJson = JsonSerializer.Serialize(citations ?? Array.Empty<Citation>()),
            TokenCount = tokenCount,
            CreatedUtc = now,
        });
        conversation.UpdatedUtc = now;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> DeleteExpiredAsync(
        DateTimeOffset olderThanUtc,
        CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.Conversations
            .Where(conversation => conversation.UpdatedUtc < olderThanUtc)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
