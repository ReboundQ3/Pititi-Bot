using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using PititiBot.Services;

namespace PititiBot.Modules;

public class TicketModule : InteractionModuleBase<SocketInteractionContext>
{
    private readonly TicketService _tickets;

    public TicketModule(TicketService tickets)
    {
        _tickets = tickets;
    }

    [SlashCommand("ticket", "Open a ticket to talk with the GMs and Loremasters")]
    [CommandContextType(InteractionContextType.Guild)]
    public async Task TicketCommand()
    {
        if (!_tickets.IsConfigured(Context.Guild.Id))
        {
            await RespondAsync("Tickets aren't set up on this server yet.", ephemeral: true);
            return;
        }

        var modal = new ModalBuilder()
            .WithTitle("New ticket")
            .WithCustomId("ticket_modal")
            .AddTextInput("Subject", "subject", TextInputStyle.Short, null, 1, 80, true)
            .AddTextInput("What would you like to do?", "what", TextInputStyle.Paragraph, null, 10, 2000, true)
            .AddTextInput("How do you picture it?", "how", TextInputStyle.Paragraph, null, 0, 1000, false)
            .Build();

        await RespondWithModalAsync(modal);
    }

    [ModalInteraction("ticket_modal")]
    public async Task HandleTicketModal(TicketModal modal)
    {
        await DeferAsync(ephemeral: true);

        var guild = Context.Guild;
        var player = (SocketGuildUser)Context.User;

        if (_tickets.GetChannel(guild.Id) is not ulong channelId || guild.GetTextChannel(channelId) is not SocketTextChannel channel)
        {
            await FollowupAsync("The ticket channel no longer exists. Ask an admin to run /ticket-admin channel.", ephemeral: true);
            return;
        }

        var roleIds = _tickets.GetRoles(guild.Id).Where(id => guild.GetRole(id) != null).ToList();

        var embed = new EmbedBuilder()
            .WithTitle(modal.Subject.Trim())
            .WithDescription(modal.What)
            .WithFooter($"Opened by {player.DisplayName}");
        if (!string.IsNullOrWhiteSpace(modal.How))
            embed.AddField("How do you picture it?", modal.How);

        var mentions = $"{player.Mention} {string.Join(" ", roleIds.Select(id => $"<@&{id}>"))}".TrimEnd();
        var allowed = new AllowedMentions { UserIds = [player.Id], RoleIds = [.. roleIds] };

        IThreadChannel thread;
        try
        {
            thread = await channel.CreateThreadAsync(
                TicketService.BuildThreadName(player.DisplayName, modal.Subject),
                ThreadType.PrivateThread,
                invitable: false);
            _tickets.RegisterTicket(guild.Id, thread.Id, player.Id);
            await thread.SendMessageAsync(mentions, embed: embed.Build(), allowedMentions: allowed);
        }
        catch (Exception ex) when (ex is Discord.Net.HttpException or Microsoft.Data.Sqlite.SqliteException)
        {
            Console.WriteLine($"#> Error creating ticket: {ex.Message}");
            await FollowupAsync("I couldn't create the ticket thread. Ask an admin to check my permissions in the ticket channel.", ephemeral: true);
            return;
        }

        await FollowupAsync($"Your ticket is open: {thread.Mention}", ephemeral: true);
    }

    [SlashCommand("ticket-close", "Close this ticket. The thread is kept as history")]
    [CommandContextType(InteractionContextType.Guild)]
    public async Task TicketCloseCommand()
    {
        if (Context.Channel is not IThreadChannel thread || _tickets.GetTicketOwner(thread.Id) is not ulong ownerId)
        {
            await RespondAsync("This isn't a ticket thread.", ephemeral: true);
            return;
        }

        var user = (SocketGuildUser)Context.User;
        if (!TicketService.CanClose(user.Id, ownerId, user.Roles.Select(r => r.Id), _tickets.GetRoles(Context.Guild.Id)))
        {
            await RespondAsync("Only the player who opened this ticket or staff can close it.", ephemeral: true);
            return;
        }

        if (thread.IsLocked)
        {
            await RespondAsync("This ticket is already closed.", ephemeral: true);
            return;
        }

        await DeferAsync();
        try
        {
            await thread.ModifyAsync(p =>
            {
                p.Name = TicketService.BuildClosedName(thread.Name);
                p.Locked = true;
            });
            await FollowupAsync($"Ticket closed by {user.Mention}.", allowedMentions: AllowedMentions.None);
            await thread.ModifyAsync(p => p.Archived = true);
        }
        catch (Discord.Net.HttpException)
        {
            await FollowupAsync("I couldn't close this ticket. Ask an admin to check my Manage Threads permission.", ephemeral: true);
            return;
        }
    }

    [Group("ticket-admin", "Configure tickets")]
    [DefaultMemberPermissions(GuildPermission.ManageGuild)]
    [RequireUserPermission(GuildPermission.ManageGuild)]
    [CommandContextType(InteractionContextType.Guild)]
    public class TicketAdminModule : InteractionModuleBase<SocketInteractionContext>
    {
        private readonly TicketService _tickets;

        public TicketAdminModule(TicketService tickets)
        {
            _tickets = tickets;
        }

        [SlashCommand("channel", "Set the channel where ticket threads are created")]
        public async Task ChannelCommand([ChannelTypes(ChannelType.Text)] ITextChannel channel)
        {
            _tickets.SetChannel(Context.Guild.Id, channel.Id);
            await RespondAsync($"Tickets will open in {channel.Mention}.", ephemeral: true, allowedMentions: AllowedMentions.None);
        }

        [SlashCommand("add-role", "Add a role that receives tickets")]
        public async Task AddRoleCommand(IRole role)
        {
            var added = _tickets.AddRole(Context.Guild.Id, role.Id);
            await RespondAsync(added ? $"{role.Mention} will receive tickets." : $"{role.Mention} already receives tickets.",
                ephemeral: true, allowedMentions: AllowedMentions.None);
        }

        [SlashCommand("remove-role", "Remove a role from ticket notifications")]
        public async Task RemoveRoleCommand(IRole role)
        {
            var removed = _tickets.RemoveRole(Context.Guild.Id, role.Id);
            await RespondAsync(removed ? $"{role.Mention} no longer receives tickets." : $"{role.Mention} wasn't a ticket role.",
                ephemeral: true, allowedMentions: AllowedMentions.None);
        }

        [SlashCommand("settings", "Show the current ticket settings")]
        public async Task SettingsCommand()
        {
            var channelId = _tickets.GetChannel(Context.Guild.Id);
            var channel = channelId.HasValue ? $"<#{channelId}>" : "not set";
            var roles = _tickets.GetRoles(Context.Guild.Id)
                .Select(id => Context.Guild.GetRole(id) is { } r ? r.Mention : $"deleted role ({id})")
                .ToList();
            var rolesText = roles.Count > 0 ? string.Join(", ", roles) : "none";

            await RespondAsync($"Channel: {channel}\nRoles: {rolesText}", ephemeral: true, allowedMentions: AllowedMentions.None);
        }
    }
}

public class TicketModal : IModal
{
    public string Title => "New ticket";

    [InputLabel("Subject")]
    [ModalTextInput("subject")]
    public string Subject { get; set; } = string.Empty;

    [InputLabel("What would you like to do?")]
    [ModalTextInput("what")]
    public string What { get; set; } = string.Empty;

    [InputLabel("How do you picture it?")]
    [ModalTextInput("how")]
    public string How { get; set; } = string.Empty;
}
