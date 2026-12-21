using Microsoft.Data.Sqlite;
using PititiBot.Services;

namespace PititiBot.Tests;

public class TicketServiceTests : IDisposable
{
    private const ulong GuildA = 1, GuildB = 2, Channel = 10, Channel2 = 11, RoleGm = 20, RoleLore = 21;

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"tickets-{Guid.NewGuid()}.db");
    private readonly TicketService _svc;

    public TicketServiceTests() => _svc = new TicketService(_path);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        File.Delete(_path);
    }

    [Fact]
    public void GetChannel_NotSet_ReturnsNull() => Assert.Null(_svc.GetChannel(GuildA));

    [Fact]
    public void SetChannel_ThenGet_ReturnsIt()
    {
        _svc.SetChannel(GuildA, Channel);
        Assert.Equal(Channel, _svc.GetChannel(GuildA));
    }

    [Fact]
    public void SetChannel_Twice_KeepsLatest()
    {
        _svc.SetChannel(GuildA, Channel);
        _svc.SetChannel(GuildA, Channel2);
        Assert.Equal(Channel2, _svc.GetChannel(GuildA));
    }

    [Fact]
    public void AddRole_Twice_StoredOnce()
    {
        Assert.True(_svc.AddRole(GuildA, RoleGm));
        Assert.False(_svc.AddRole(GuildA, RoleGm));
        Assert.Equal(new[] { RoleGm }, _svc.GetRoles(GuildA));
    }

    [Fact]
    public void RemoveRole_Present_RemovesIt()
    {
        _svc.AddRole(GuildA, RoleGm);
        _svc.AddRole(GuildA, RoleLore);
        Assert.True(_svc.RemoveRole(GuildA, RoleGm));
        Assert.Equal(new[] { RoleLore }, _svc.GetRoles(GuildA));
    }

    [Fact]
    public void RemoveRole_Absent_ReturnsFalse() => Assert.False(_svc.RemoveRole(GuildA, RoleGm));

    [Fact]
    public void Config_IsIsolatedPerGuild()
    {
        _svc.SetChannel(GuildA, Channel);
        _svc.AddRole(GuildA, RoleGm);
        Assert.Null(_svc.GetChannel(GuildB));
        Assert.Empty(_svc.GetRoles(GuildB));
    }

    [Fact]
    public void IsConfigured_NoChannel_False()
    {
        _svc.AddRole(GuildA, RoleGm);
        Assert.False(_svc.IsConfigured(GuildA));
    }

    [Fact]
    public void IsConfigured_NoRoles_False()
    {
        _svc.SetChannel(GuildA, Channel);
        Assert.False(_svc.IsConfigured(GuildA));
    }

    [Fact]
    public void IsConfigured_ChannelAndRole_True()
    {
        _svc.SetChannel(GuildA, Channel);
        _svc.AddRole(GuildA, RoleGm);
        Assert.True(_svc.IsConfigured(GuildA));
    }

    [Fact]
    public void RegisterTicket_ThenGetOwner_ReturnsPlayer()
    {
        _svc.RegisterTicket(GuildA, 500, 42);
        Assert.Equal(42UL, _svc.GetTicketOwner(500));
    }

    [Fact]
    public void GetTicketOwner_UnknownThread_ReturnsNull() => Assert.Null(_svc.GetTicketOwner(999));

    [Fact]
    public void Data_SurvivesNewServiceInstance()
    {
        _svc.SetChannel(GuildA, Channel);
        Assert.Equal(Channel, new TicketService(_path).GetChannel(GuildA));
    }

    [Fact]
    public void BuildThreadName_Normal() =>
        Assert.Equal("Player - Smugglers in sector 7", TicketService.BuildThreadName("Player", "Smugglers in sector 7"));

    [Fact]
    public void BuildThreadName_LongSubject_CutTo100()
    {
        var n = TicketService.BuildThreadName("Player", new string('x', 200));
        Assert.Equal(100, n.Length);
        Assert.StartsWith("Player - ", n);
    }

    [Fact]
    public void BuildThreadName_CutAtSpace_NoTrailingSpace()
    {
        // "Player - " is 9 chars, so 90 x's then a space puts a space at index 99, the last kept char.
        var n = TicketService.BuildThreadName("Player", new string('x', 90) + " tail");
        Assert.Equal("Player - " + new string('x', 90), n);
    }

    [Fact]
    public void BuildThreadName_CutInsideSurrogatePair_DropsWholePair()
    {
        var n = TicketService.BuildThreadName("Player", new string('x', 90) + "\U0001F600\U0001F600");
        Assert.Equal(99, n.Length);
        Assert.False(char.IsHighSurrogate(n[^1]));
    }

    [Fact]
    public void BuildThreadName_LongPlayerName_StaysWithinLimit() =>
        Assert.True(TicketService.BuildThreadName(new string('p', 150), "Subject").Length <= 100);

    [Fact]
    public void BuildThreadName_TrimsWhitespace() =>
        Assert.Equal("Player - Subject", TicketService.BuildThreadName(" Player ", "  Subject  "));

    [Fact]
    public void BuildClosedName_AddsPrefix() =>
        Assert.Equal("[Closed] Player - Subject", TicketService.BuildClosedName("Player - Subject"));

    [Fact]
    public void BuildClosedName_FullLengthName_CutTo100() =>
        Assert.Equal(100, TicketService.BuildClosedName(new string('x', 100)).Length);

    [Fact]
    public void BuildClosedName_AlreadyClosed_DoesNotDoublePrefix() =>
        Assert.Equal("[Closed] A - B", TicketService.BuildClosedName("[Closed] A - B"));

    [Fact]
    public void CanClose_Owner_True() => Assert.True(TicketService.CanClose(42, 42, [], [RoleGm]));

    [Fact]
    public void CanClose_TicketRoleMember_True() =>
        Assert.True(TicketService.CanClose(7, 42, [RoleLore], [RoleGm, RoleLore]));

    [Fact]
    public void CanClose_OtherMember_False() => Assert.False(TicketService.CanClose(7, 42, [99], [RoleGm]));

    [Fact]
    public void IsStaff_HasTicketRole_True() => Assert.True(TicketService.IsStaff([99, RoleLore], [RoleGm, RoleLore]));

    [Fact]
    public void IsStaff_NoTicketRole_False() => Assert.False(TicketService.IsStaff([99], [RoleGm, RoleLore]));

    [Fact]
    public void IsStaff_NoTicketRolesConfigured_False() => Assert.False(TicketService.IsStaff([RoleGm], []));

    [Fact]
    public void GetOpenTickets_ExcludesClosedAndOtherGuilds()
    {
        _svc.RegisterTicket(GuildA, 500, 42);
        _svc.RegisterTicket(GuildA, 501, 43);
        _svc.RegisterTicket(GuildB, 502, 44);
        _svc.MarkClosed(501);

        var open = _svc.GetOpenTickets(GuildA);

        Assert.Single(open);
        Assert.Equal(500UL, open[0].ThreadId);
        Assert.Equal(42UL, open[0].PlayerId);
    }

    [Fact]
    public void GetOpenTickets_OldestFirst()
    {
        _svc.RegisterTicket(GuildA, 600, 1);
        Thread.Sleep(5);
        _svc.RegisterTicket(GuildA, 601, 2);

        Assert.Equal(new[] { 600UL, 601UL }, _svc.GetOpenTickets(GuildA).Select(t => t.ThreadId));
    }

    [Fact]
    public void GetUnarchivedTicketIds_ExcludesArchivedAndOtherGuilds()
    {
        _svc.RegisterTicket(GuildA, 800, 1);
        _svc.RegisterTicket(GuildA, 801, 2);
        _svc.RegisterTicket(GuildA, 803, 4);
        _svc.RegisterTicket(GuildB, 802, 3);
        _svc.MarkClosed(801);
        _svc.MarkArchived(803);
        _svc.MarkArchived(803);

        Assert.Equal([800UL, 801UL], _svc.GetUnarchivedTicketIds(GuildA));
    }

    [Fact]
    public void ArchiveChannel_SetGetAndOverwrite()
    {
        Assert.Null(_svc.GetArchiveChannel(GuildA));
        _svc.SetArchiveChannel(GuildA, 900);
        _svc.SetArchiveChannel(GuildA, 901);

        Assert.Equal(901UL, _svc.GetArchiveChannel(GuildA));
        Assert.Null(_svc.GetArchiveChannel(GuildB));
    }

    [Fact]
    public void MarkClosed_UnknownThread_DoesNothing()
    {
        _svc.MarkClosed(999);
        Assert.Empty(_svc.GetOpenTickets(GuildA));
    }

    [Fact]
    public void ExistingDatabaseWithoutClosedAt_IsMigrated()
    {
        var legacyPath = Path.Combine(Path.GetTempPath(), $"tickets-legacy-{Guid.NewGuid()}.db");
        try
        {
            using (var connection = new SqliteConnection($"Data Source={legacyPath}"))
            {
                connection.Open();
                var command = connection.CreateCommand();
                command.CommandText = @"
                    CREATE TABLE Tickets (ThreadId INTEGER PRIMARY KEY, GuildId INTEGER NOT NULL, PlayerId INTEGER NOT NULL, CreatedAt TEXT NOT NULL);
                    INSERT INTO Tickets VALUES (700, 1, 42, '2026-12-01T00:00:00+00:00');";
                command.ExecuteNonQuery();
            }

            var svc = new TicketService(legacyPath);
            Assert.Single(svc.GetOpenTickets(GuildA));
            svc.MarkClosed(700);
            Assert.Empty(svc.GetOpenTickets(GuildA));
            Assert.Equal([700UL], svc.GetUnarchivedTicketIds(GuildA));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(legacyPath);
        }
    }
}
