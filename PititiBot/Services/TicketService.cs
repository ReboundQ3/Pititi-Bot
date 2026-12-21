using Microsoft.Data.Sqlite;

namespace PititiBot.Services;

public class TicketService
{
    public const int MaxThreadNameLength = 100;
    private const string ClosedPrefix = "[Closed] ";

    private readonly string _connectionString;

    public TicketService(string? databasePath = null)
    {
        if (databasePath == null)
        {
            Directory.CreateDirectory("Databases");
            databasePath = Path.Combine("Databases", "tickets.db");
        }

        _connectionString = $"Data Source={databasePath}";
        InitializeDatabase();
    }

    private void InitializeDatabase()
    {
        using var connection = Open();
        var command = connection.CreateCommand();
        command.CommandText = @"
            CREATE TABLE IF NOT EXISTS TicketConfig (
                GuildId INTEGER PRIMARY KEY,
                ChannelId INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS TicketRoles (
                GuildId INTEGER NOT NULL,
                RoleId INTEGER NOT NULL,
                PRIMARY KEY (GuildId, RoleId)
            );
            CREATE TABLE IF NOT EXISTS Tickets (
                ThreadId INTEGER PRIMARY KEY,
                GuildId INTEGER NOT NULL,
                PlayerId INTEGER NOT NULL,
                CreatedAt TEXT NOT NULL,
                ClosedAt TEXT
            );
            CREATE TABLE IF NOT EXISTS TicketArchiveConfig (
                GuildId INTEGER PRIMARY KEY,
                ChannelId INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS ArchivedTickets (
                ThreadId INTEGER PRIMARY KEY
            )";
        command.ExecuteNonQuery();

        // Databases created before open-ticket tracking have no ClosedAt column yet.
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Tickets') WHERE name = 'ClosedAt'";
        if (Convert.ToInt32(command.ExecuteScalar()) == 0)
        {
            command.CommandText = "ALTER TABLE Tickets ADD COLUMN ClosedAt TEXT";
            command.ExecuteNonQuery();
        }
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    public void SetChannel(ulong guildId, ulong channelId)
    {
        using var connection = Open();
        var command = connection.CreateCommand();
        command.CommandText = "INSERT OR REPLACE INTO TicketConfig (GuildId, ChannelId) VALUES ($guildId, $channelId)";
        command.Parameters.AddWithValue("$guildId", (long)guildId);
        command.Parameters.AddWithValue("$channelId", (long)channelId);
        command.ExecuteNonQuery();
    }

    public ulong? GetChannel(ulong guildId)
    {
        using var connection = Open();
        var command = connection.CreateCommand();
        command.CommandText = "SELECT ChannelId FROM TicketConfig WHERE GuildId = $guildId";
        command.Parameters.AddWithValue("$guildId", (long)guildId);
        return command.ExecuteScalar() is long id ? (ulong)id : null;
    }

    // Returns false if the role was already configured.
    public bool AddRole(ulong guildId, ulong roleId)
    {
        using var connection = Open();
        var command = connection.CreateCommand();
        command.CommandText = "INSERT OR IGNORE INTO TicketRoles (GuildId, RoleId) VALUES ($guildId, $roleId); SELECT changes()";
        command.Parameters.AddWithValue("$guildId", (long)guildId);
        command.Parameters.AddWithValue("$roleId", (long)roleId);
        return Convert.ToInt32(command.ExecuteScalar()) > 0;
    }

    // Returns false if the role was not configured.
    public bool RemoveRole(ulong guildId, ulong roleId)
    {
        using var connection = Open();
        var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM TicketRoles WHERE GuildId = $guildId AND RoleId = $roleId";
        command.Parameters.AddWithValue("$guildId", (long)guildId);
        command.Parameters.AddWithValue("$roleId", (long)roleId);
        return command.ExecuteNonQuery() > 0;
    }

    public IReadOnlyList<ulong> GetRoles(ulong guildId)
    {
        var roles = new List<ulong>();
        using var connection = Open();
        var command = connection.CreateCommand();
        command.CommandText = "SELECT RoleId FROM TicketRoles WHERE GuildId = $guildId ORDER BY rowid";
        command.Parameters.AddWithValue("$guildId", (long)guildId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            roles.Add((ulong)reader.GetInt64(0));
        return roles;
    }

    public bool IsConfigured(ulong guildId) => GetChannel(guildId) != null && GetRoles(guildId).Count > 0;

    public void RegisterTicket(ulong guildId, ulong threadId, ulong playerId)
    {
        using var connection = Open();
        var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT OR REPLACE INTO Tickets (ThreadId, GuildId, PlayerId, CreatedAt)
            VALUES ($threadId, $guildId, $playerId, $createdAt)";
        command.Parameters.AddWithValue("$threadId", (long)threadId);
        command.Parameters.AddWithValue("$guildId", (long)guildId);
        command.Parameters.AddWithValue("$playerId", (long)playerId);
        command.Parameters.AddWithValue("$createdAt", DateTimeOffset.UtcNow.ToString("o"));
        command.ExecuteNonQuery();
    }

    public ulong? GetTicketOwner(ulong threadId)
    {
        using var connection = Open();
        var command = connection.CreateCommand();
        command.CommandText = "SELECT PlayerId FROM Tickets WHERE ThreadId = $threadId";
        command.Parameters.AddWithValue("$threadId", (long)threadId);
        return command.ExecuteScalar() is long id ? (ulong)id : null;
    }

    public void MarkClosed(ulong threadId)
    {
        using var connection = Open();
        var command = connection.CreateCommand();
        command.CommandText = "UPDATE Tickets SET ClosedAt = $closedAt WHERE ThreadId = $threadId AND ClosedAt IS NULL";
        command.Parameters.AddWithValue("$threadId", (long)threadId);
        command.Parameters.AddWithValue("$closedAt", DateTimeOffset.UtcNow.ToString("o"));
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<OpenTicket> GetOpenTickets(ulong guildId)
    {
        var tickets = new List<OpenTicket>();
        using var connection = Open();
        var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT ThreadId, PlayerId, CreatedAt FROM Tickets
            WHERE GuildId = $guildId AND ClosedAt IS NULL
            ORDER BY CreatedAt, rowid";
        command.Parameters.AddWithValue("$guildId", (long)guildId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            tickets.Add(new OpenTicket((ulong)reader.GetInt64(0), (ulong)reader.GetInt64(1), DateTimeOffset.Parse(reader.GetString(2))));
        return tickets;
    }

    public void SetArchiveChannel(ulong guildId, ulong channelId)
    {
        using var connection = Open();
        var command = connection.CreateCommand();
        command.CommandText = "INSERT OR REPLACE INTO TicketArchiveConfig (GuildId, ChannelId) VALUES ($guildId, $channelId)";
        command.Parameters.AddWithValue("$guildId", (long)guildId);
        command.Parameters.AddWithValue("$channelId", (long)channelId);
        command.ExecuteNonQuery();
    }

    public ulong? GetArchiveChannel(ulong guildId)
    {
        using var connection = Open();
        var command = connection.CreateCommand();
        command.CommandText = "SELECT ChannelId FROM TicketArchiveConfig WHERE GuildId = $guildId";
        command.Parameters.AddWithValue("$guildId", (long)guildId);
        return command.ExecuteScalar() is long id ? (ulong)id : null;
    }

    public void MarkArchived(ulong threadId)
    {
        using var connection = Open();
        var command = connection.CreateCommand();
        command.CommandText = "INSERT OR IGNORE INTO ArchivedTickets (ThreadId) VALUES ($threadId)";
        command.Parameters.AddWithValue("$threadId", (long)threadId);
        command.ExecuteNonQuery();
    }

    // Every ticket without an archive post yet, open or closed; the caller checks Discord for which are closed.
    public IReadOnlyList<ulong> GetUnarchivedTicketIds(ulong guildId)
    {
        var ids = new List<ulong>();
        using var connection = Open();
        var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT ThreadId FROM Tickets
            WHERE GuildId = $guildId AND ThreadId NOT IN (SELECT ThreadId FROM ArchivedTickets)
            ORDER BY CreatedAt, rowid";
        command.Parameters.AddWithValue("$guildId", (long)guildId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            ids.Add((ulong)reader.GetInt64(0));
        return ids;
    }

    private static string Cut(string name)
    {
        if (name.Length <= MaxThreadNameLength) return name;
        var end = char.IsHighSurrogate(name[MaxThreadNameLength - 1]) ? MaxThreadNameLength - 1 : MaxThreadNameLength;
        return name[..end].TrimEnd();
    }

    public static string BuildThreadName(string playerName, string subject) =>
        Cut($"{playerName.Trim()} - {subject.Trim()}");

    public static string BuildClosedName(string currentName) =>
        currentName.StartsWith(ClosedPrefix, StringComparison.Ordinal) ? currentName : Cut(ClosedPrefix + currentName);

    public static bool IsStaff(IEnumerable<ulong> userRoleIds, IEnumerable<ulong> ticketRoleIds) =>
        userRoleIds.Intersect(ticketRoleIds).Any();

    public static bool CanClose(ulong userId, ulong ownerId, IEnumerable<ulong> userRoleIds, IEnumerable<ulong> ticketRoleIds) =>
        userId == ownerId || IsStaff(userRoleIds, ticketRoleIds);
}

public record OpenTicket(ulong ThreadId, ulong PlayerId, DateTimeOffset CreatedAt);
