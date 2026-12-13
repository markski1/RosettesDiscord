using Dapper;
using Discord;
using MySqlConnector;
using Rosettes.Core;
using Rosettes.Database;

namespace Rosettes.Modules.Engine;

public static class PollEngine
{
    private static readonly StripedLocks ResultLocks = new();

    public static async Task<bool> AddPoll(ulong id, Poll poll)
    {
        using var db = DatabasePool.GetConnection();

        const string sql = """
                           INSERT INTO polls (id, question, option1, option2, option3, option4)
                           VALUES(@Id, @Question, @Option1, @Option2, @Option3, @Option4)
                           """;

        try
        {
            return await db.ExecuteAsync(sql, new { id, poll.Question, poll.Option1, poll.Option2, poll.Option3, poll.Option4 }) == 1;
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage("sql-addPoll", $"sqlException code {ex.Message}");
            return false;
        }
    }

    internal static async Task RemoveUnpublishedPoll(ulong id)
    {
        using var db = DatabasePool.GetConnection();
        const string sql = "DELETE FROM polls WHERE id = @id AND count1 = 0 AND count2 = 0 AND count3 = 0 AND count4 = 0";
        await db.ExecuteAsync(sql, new { id });
    }

    public static async Task<string> VoteInPoll(ulong userId, IUserMessage pollMessage, string option)
    {
        if (!int.TryParse(option, out var optionNumber) || optionNumber is < 1 or > 4)
        {
            return "There was an error counting your vote.";
        }

        ulong pollId = pollMessage.Id;
        try
        {
            using var db = DatabasePool.GetConnection();
            await db.OpenAsync();
            await using var transaction = await db.BeginTransactionAsync();
            const string insertVote = "INSERT INTO poll_votes (user_id, poll_id) VALUES (@userId, @pollId)";
            await db.ExecuteAsync(insertVote, new { userId, pollId }, transaction);

            string column = $"count{optionNumber}";
            string update = $"UPDATE polls SET {column} = {column} + 1 WHERE id = @pollId";
            if (await db.ExecuteAsync(update, new { pollId }, transaction) != 1)
            {
                await transaction.RollbackAsync();
                return "This poll is no longer available.";
            }
            await transaction.CommitAsync();
        }
        catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
        {
            return "You have already voted in this poll.";
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage("sql-voteInPoll", $"Transaction failed: {ex.Message}");
            return "Sorry, there was an error adding your vote.";
        }

        // Read inside the lock so a queued edit always uses the latest committed totals.
        var resultLock = ResultLocks[pollId];
        await resultLock.WaitAsync();
        try
        {
            using var db = DatabasePool.GetConnection();
            const string sql = "SELECT question, option1, option2, option3, option4, count1, count2, count3, count4 FROM polls WHERE id=@pollId";
            var poll = await db.QuerySingleAsync<Poll>(sql, new { pollId });
            await pollMessage.ModifyAsync(msg => msg.Components = poll.BuildButtons());
            return "Your vote has been counted.";
        }
        catch (Exception ex)
        {
            Global.GenerateErrorMessage("poll-results", $"Cannot update poll {pollId}: {ex.Message}");
            return "Your vote was counted, but the results could not be updated.";
        }
        finally
        {
            resultLock.Release();
        }
    }
}

public record Poll(
    string Question,
    string Option1,
    string Option2,
    string Option3,
    string Option4,
    uint Count1,
    uint Count2,
    uint Count3,
    uint Count4
)
{
    public MessageComponent BuildButtons()
    {
        static string Label(string option, uint votes)
        {
            return $"{option} - {votes} {(votes == 1 ? "vote" : "votes")}";
        }

        var buttons = new ComponentBuilder()
            .WithButton(Label(Option1, Count1), "1", ButtonStyle.Secondary, emote: new Emoji("1️⃣"), row: 0)
            .WithButton(Label(Option2, Count2), "2", ButtonStyle.Secondary, emote: new Emoji("2️⃣"), row: 1);
        if (Option3 != "NOT_PROVIDED")
            buttons.WithButton(Label(Option3, Count3), "3", ButtonStyle.Secondary, emote: new Emoji("3️⃣"), row: 2);
        if (Option4 != "NOT_PROVIDED")
            buttons.WithButton(Label(Option4, Count4), "4", ButtonStyle.Secondary, emote: new Emoji("4️⃣"), row: 3);
        return buttons.Build();
    }
}
