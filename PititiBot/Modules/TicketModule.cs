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

    [SlashCommand("ticket", "Open a ticket with a GM or Loremaster")]
    [CommandContextType(InteractionContextType.Guild)]
    public Task TicketCommand([Summary("staff", "The GM or Loremaster you want to talk to")] IGuildUser staff) =>
        StartTicketAsync(staff);

    // "Open a ticket" button on the panel: ask who the player wants, then show the same modal as /ticket.
    [ComponentInteraction("ticket_open")]
    public async Task OpenButton()
    {
        if (!_tickets.IsConfigured(Context.Guild.Id))
        {
            await RespondAsync("Tickets aren't set up on this server yet.", ephemeral: true);
            return;
        }

        var ticketRoles = _tickets.GetRoles(Context.Guild.Id);
        // shortcut: Discord allows 25 options per select menu; past 25 staff, players use /ticket staff:@user instead.
        var staff = Context.Guild.Users
            .Where(u => !u.IsBot && TicketService.IsStaff(u.Roles.Select(r => r.Id), ticketRoles))
            .OrderBy(u => u.DisplayName)
            .Take(25)
            .ToList();

        if (staff.Count == 0)
        {
            await RespondAsync("PITITI NO FIND ANY GM OR LOREMASTER!! Is of lonely... Ask an admin to check the ticket roles.", ephemeral: true);
            return;
        }

        var menu = new SelectMenuBuilder()
            .WithCustomId("ticket_pick")
            .WithPlaceholder("Pick a GM or Loremaster");
        foreach (var user in staff)
        {
            var roleName = user.Roles.Where(r => ticketRoles.Contains(r.Id)).OrderByDescending(r => r.Position).First().Name;
            menu.AddOption(user.DisplayName, user.Id.ToString(), roleName);
        }

        await RespondAsync("WHO YOU WANT TALKSIES WITH?? Pick a GM or Loremaster, Pititi bring them!!",
            components: new ComponentBuilder().WithSelectMenu(menu).Build(), ephemeral: true);
    }

    [ComponentInteraction("ticket_pick")]
    public async Task PickStaff(string[] picked)
    {
        if (picked.Length == 0 || !ulong.TryParse(picked[0], out var staffId) ||
            await ((IGuild)Context.Guild).GetUserAsync(staffId) is not IGuildUser staff)
        {
            await RespondAsync("That person isn't on this server anymore.", ephemeral: true);
            return;
        }

        // StartTicketAsync re-checks the role, in case it changed since the menu was shown.
        await StartTicketAsync(staff);
    }

    private async Task StartTicketAsync(IGuildUser staff)
    {
        if (!_tickets.IsConfigured(Context.Guild.Id))
        {
            await RespondAsync("Tickets aren't set up on this server yet.", ephemeral: true);
            return;
        }

        if (staff.IsBot || !TicketService.IsStaff(staff.RoleIds, _tickets.GetRoles(Context.Guild.Id)))
        {
            await RespondAsync("That person isn't a GM or Loremaster.", ephemeral: true);
            return;
        }

        var modal = new ModalBuilder()
            .WithTitle("New ticket")
            .WithCustomId($"ticket_modal:{staff.Id}")
            .AddTextInput("Subject", "subject", TextInputStyle.Short, null, 1, 80, true)
            .AddTextInput("What would you like to do?", "what", TextInputStyle.Paragraph, null, 10, 2000, true)
            .AddTextInput("How do you picture it?", "how", TextInputStyle.Paragraph, null, 0, 1000, false)
            .Build();

        await RespondWithModalAsync(modal);
    }

    [ModalInteraction("ticket_modal:*")]
    public async Task HandleTicketModal(string staffId, TicketModal modal)
    {
        await DeferAsync(ephemeral: true);

        var guild = Context.Guild;
        var player = (SocketGuildUser)Context.User;

        if (_tickets.GetChannel(guild.Id) is not ulong channelId || guild.GetTextChannel(channelId) is not SocketTextChannel channel)
        {
            await FollowupAsync("The ticket channel no longer exists. Ask an admin to run /ticket-admin channel.", ephemeral: true);
            return;
        }

        // Fetched over REST when not cached; the bot runs without the GuildMembers intent.
        if (!ulong.TryParse(staffId, out var staffUserId) ||
            await ((IGuild)guild).GetUserAsync(staffUserId) is not IGuildUser staff)
        {
            await FollowupAsync("The GM or Loremaster you picked isn't on this server anymore.", ephemeral: true);
            return;
        }

        var embed = new EmbedBuilder()
            .WithTitle(modal.Subject.Trim())
            .WithDescription(modal.What)
            .WithFooter($"Opened by {player.DisplayName}");
        if (!string.IsNullOrWhiteSpace(modal.How))
            embed.AddField("How do you picture it?", modal.How);

        var allowed = new AllowedMentions { UserIds = [player.Id, staff.Id] };

        IThreadChannel thread;
        try
        {
            thread = await channel.CreateThreadAsync(
                TicketService.BuildThreadName(player.DisplayName, modal.Subject),
                ThreadType.PrivateThread,
                invitable: false);
            _tickets.RegisterTicket(guild.Id, thread.Id, player.Id);
            await thread.AddUserAsync(player);
            await thread.AddUserAsync(staff);
            var closeButton = new ComponentBuilder()
                .WithButton("Close ticket", "ticket_close", ButtonStyle.Danger);
            await thread.SendMessageAsync($"{player.Mention} {staff.Mention}", embed: embed.Build(),
                allowedMentions: allowed, components: closeButton.Build());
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
    public Task TicketCloseCommand() => CloseTicketAsync();

    [ComponentInteraction("ticket_close")]
    public Task CloseButton() => CloseTicketAsync();

    private async Task CloseTicketAsync()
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
            _tickets.MarkClosed(thread.Id);

            // Staff reach closed tickets through the archive post, so nobody gets pinged now.
            try { await PostArchiveAsync(Context.Guild, _tickets, thread, ownerId, user); }
            catch (Discord.Net.HttpException) { } // a missing archive post shouldn't block the close; sync-history retries it

            await FollowupAsync($"Ticket closed by {user.Mention}.", allowedMentions: AllowedMentions.None);
            await thread.ModifyAsync(p => p.Archived = true);
        }
        catch (Discord.Net.HttpException)
        {
            await FollowupAsync("I couldn't close this ticket. Ask an admin to check my Manage Threads permission.", ephemeral: true);
            return;
        }
    }

    private static async Task<bool> PostArchiveAsync(SocketGuild guild, TicketService tickets, IThreadChannel thread, ulong playerId, IUser? closedBy)
    {
        if (tickets.GetArchiveChannel(guild.Id) is not ulong channelId || guild.GetTextChannel(channelId) is not SocketTextChannel channel)
            return false;

        var embed = new EmbedBuilder()
            .WithTitle(thread.Name)
            .WithDescription($"<#{thread.Id}>")
            .AddField("Player", $"<@{playerId}>", inline: true)
            .WithColor(Color.DarkGrey);
        if (closedBy is not null)
            embed.AddField("Closed by", closedBy.Mention, inline: true);
        var button = new ComponentBuilder()
            .WithButton("View ticket", $"ticket_view:{thread.Id}", ButtonStyle.Secondary);

        await channel.SendMessageAsync(embed: embed.Build(), components: button.Build(), allowedMentions: AllowedMentions.None);
        tickets.MarkArchived(thread.Id);
        return true;
    }

    [ComponentInteraction("ticket_view:*")]
    public async Task ViewButton(string threadIdText)
    {
        var user = (SocketGuildUser)Context.User;
        if (!TicketService.IsStaff(user.Roles.Select(r => r.Id), _tickets.GetRoles(Context.Guild.Id)))
        {
            await RespondAsync("Only GMs and Loremasters can open archived tickets.", ephemeral: true);
            return;
        }

        await DeferAsync(ephemeral: true);
        if (!ulong.TryParse(threadIdText, out var threadId) ||
            await Context.Client.Rest.GetChannelAsync(threadId) is not IThreadChannel thread)
        {
            await FollowupAsync("This ticket no longer exists.", ephemeral: true);
            return;
        }

        try
        {
            // Discord won't add members to an archived thread, so reopen it just long enough.
            var wasArchived = thread.IsArchived;
            if (wasArchived)
                await thread.ModifyAsync(p => p.Archived = false);
            await thread.AddUserAsync(user);
            if (wasArchived)
                await thread.ModifyAsync(p => p.Archived = true);
        }
        catch (Discord.Net.HttpException)
        {
            await FollowupAsync("I couldn't add you. Ask an admin to check my Manage Threads permission in the ticket channel.", ephemeral: true);
            return;
        }

        await FollowupAsync($"You can now read <#{threadId}>.", ephemeral: true);
    }

    [SlashCommand("ticket-add", "Add someone to this ticket")]
    [CommandContextType(InteractionContextType.Guild)]
    public async Task TicketAddCommand([Summary("user", "The person to add")] IGuildUser user)
    {
        if (Context.Channel is not IThreadChannel thread || _tickets.GetTicketOwner(thread.Id) is null)
        {
            await RespondAsync("This isn't a ticket thread.", ephemeral: true);
            return;
        }

        // Only thread members can run commands in a private thread, so the caller is already in this ticket.
        var caller = (SocketGuildUser)Context.User;
        if (!TicketService.IsStaff(caller.Roles.Select(r => r.Id), _tickets.GetRoles(Context.Guild.Id)))
        {
            await RespondAsync("Only a GM or Loremaster can add people to a ticket.", ephemeral: true);
            return;
        }

        if (thread.IsLocked)
        {
            await RespondAsync("This ticket is closed.", ephemeral: true);
            return;
        }

        if (user.IsBot)
        {
            await RespondAsync("Bots can't be added to a ticket.", ephemeral: true);
            return;
        }

        try
        {
            await thread.AddUserAsync(user);
        }
        catch (Discord.Net.HttpException)
        {
            await RespondAsync("I couldn't add that person. They may not be able to see the ticket channel.", ephemeral: true);
            return;
        }

        await RespondAsync($"{user.Mention} was added by {caller.Mention}.",
            allowedMentions: new AllowedMentions { UserIds = [user.Id] });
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

            // Everyone can see the channel but only reach the private threads they were added to.
            var everyone = new OverwritePermissions(
                viewChannel: PermValue.Allow,
                readMessageHistory: PermValue.Allow,
                sendMessagesInThreads: PermValue.Allow,
                sendMessages: PermValue.Deny,
                createPublicThreads: PermValue.Deny,
                createPrivateThreads: PermValue.Deny);
            var bot = new OverwritePermissions(
                viewChannel: PermValue.Allow,
                sendMessages: PermValue.Allow,
                sendMessagesInThreads: PermValue.Allow,
                createPrivateThreads: PermValue.Allow,
                manageThreads: PermValue.Allow,
                embedLinks: PermValue.Allow,
                readMessageHistory: PermValue.Allow);

            try
            {
                await channel.AddPermissionOverwriteAsync(Context.Guild.CurrentUser, bot);
                await channel.AddPermissionOverwriteAsync(Context.Guild.EveryoneRole, everyone);
            }
            catch (Discord.Net.HttpException)
            {
                await RespondAsync($"Tickets will open in {channel.Mention}, but I couldn't set its permissions. " +
                    "Give me *Manage Roles* and run this again, or set them by hand (see the README).",
                    ephemeral: true, allowedMentions: AllowedMentions.None);
                return;
            }

            await RespondAsync($"Tickets will open in {channel.Mention}. I've set its permissions so players only see their own tickets.",
                ephemeral: true, allowedMentions: AllowedMentions.None);
        }

        [SlashCommand("panel", "Post the \"open a ticket\" button in the ticket channel")]
        public async Task PanelCommand()
        {
            if (_tickets.GetChannel(Context.Guild.Id) is not ulong channelId ||
                Context.Guild.GetTextChannel(channelId) is not SocketTextChannel channel)
            {
                await RespondAsync("Set the ticket channel first with /ticket-admin channel.", ephemeral: true);
                return;
            }

            var embed = new EmbedBuilder()
                .WithTitle("PITITI TICKET BOXSIES!!")
                .WithDescription(
                    "You has story idea?? You want do big adventure with GM or Loremaster?? " +
                    "Press button, pick who you want talksies with, tell Pititi what you want!!\n\n" +
                    "Pititi make secret thread just for you and them. Nobody else peeksies. YAYA!!")
                .WithColor(Color.Gold);
            var button = new ComponentBuilder()
                .WithButton("Open a ticket", "ticket_open", ButtonStyle.Primary);

            try
            {
                await channel.SendMessageAsync(embed: embed.Build(), components: button.Build());
            }
            catch (Discord.Net.HttpException)
            {
                await RespondAsync($"I couldn't post in {channel.Mention}. Check that I can send messages and embeds there.",
                    ephemeral: true, allowedMentions: AllowedMentions.None);
                return;
            }

            await RespondAsync($"Panel posted in {channel.Mention}.", ephemeral: true, allowedMentions: AllowedMentions.None);
        }

        [SlashCommand("archive-channel", "Set the staff-only channel where closed tickets are listed")]
        public async Task ArchiveChannelCommand([ChannelTypes(ChannelType.Text)] ITextChannel channel)
        {
            _tickets.SetArchiveChannel(Context.Guild.Id, channel.Id);
            await RespondAsync($"Closed tickets will be listed in {channel.Mention}. Make sure only staff can see it, " +
                "then run /ticket-admin sync-history to list tickets that were already closed.",
                ephemeral: true, allowedMentions: AllowedMentions.None);
        }

        [SlashCommand("sync-history", "List tickets that were closed before the archive channel was set")]
        public async Task SyncHistoryCommand()
        {
            if (_tickets.GetArchiveChannel(Context.Guild.Id) is null)
            {
                await RespondAsync("Set the archive channel first with /ticket-admin archive-channel.", ephemeral: true);
                return;
            }

            await DeferAsync(ephemeral: true);
            int posted = 0, failed = 0;
            foreach (var threadId in _tickets.GetUnarchivedTicketIds(Context.Guild.Id))
            {
                // Locked is the source of truth: older closed tickets may have no ClosedAt yet.
                if (await Context.Client.Rest.GetChannelAsync(threadId) is not IThreadChannel thread || !thread.IsLocked ||
                    _tickets.GetTicketOwner(threadId) is not ulong ownerId)
                    continue;

                try
                {
                    if (!await PostArchiveAsync(Context.Guild, _tickets, thread, ownerId, closedBy: null))
                    {
                        failed++;
                        continue;
                    }
                    _tickets.MarkClosed(threadId);
                    posted++;
                }
                catch (Discord.Net.HttpException)
                {
                    failed++;
                }
            }

            var text = $"Listed {posted} closed ticket(s) in the archive channel.";
            if (failed > 0)
                text += $" {failed} failed; check that I can send messages and embeds in the archive channel.";
            await FollowupAsync(text, ephemeral: true);
        }

        [SlashCommand("open", "List the tickets that are still open")]
        public async Task OpenTicketsCommand()
        {
            await DeferAsync(ephemeral: true);

            var lines = new List<string>();
            foreach (var ticket in _tickets.GetOpenTickets(Context.Guild.Id))
            {
                // Tickets closed before close-tracking existed, or deleted by hand, are recorded on the fly.
                var thread = Context.Guild.GetThreadChannel(ticket.ThreadId) as IThreadChannel
                    ?? await Context.Client.Rest.GetChannelAsync(ticket.ThreadId) as IThreadChannel;
                if (thread is null || thread.IsLocked)
                {
                    _tickets.MarkClosed(ticket.ThreadId);
                    continue;
                }

                lines.Add($"<#{ticket.ThreadId}> by <@{ticket.PlayerId}>, opened <t:{ticket.CreatedAt.ToUnixTimeSeconds()}:R>");
            }

            if (lines.Count == 0)
            {
                await FollowupAsync("No open tickets. Pititi is of bored!!", ephemeral: true);
                return;
            }

            // An embed description holds 4096 characters; about 40 lines fit comfortably.
            const int maxLines = 40;
            var text = string.Join("\n", lines.Take(maxLines));
            if (lines.Count > maxLines)
                text += $"\n...and {lines.Count - maxLines} more.";

            var embed = new EmbedBuilder()
                .WithTitle($"Open tickets ({lines.Count})")
                .WithDescription(text)
                .WithColor(Color.Gold);
            await FollowupAsync(embed: embed.Build(), ephemeral: true, allowedMentions: AllowedMentions.None);
        }

        [SlashCommand("add-role", "Add a role whose members can be picked for tickets")]
        public async Task AddRoleCommand(IRole role)
        {
            var added = _tickets.AddRole(Context.Guild.Id, role.Id);
            await RespondAsync(added ? $"Members of {role.Mention} can now be picked for tickets." : $"{role.Mention} is already a ticket role.",
                ephemeral: true, allowedMentions: AllowedMentions.None);
        }

        [SlashCommand("remove-role", "Remove a ticket staff role")]
        public async Task RemoveRoleCommand(IRole role)
        {
            var removed = _tickets.RemoveRole(Context.Guild.Id, role.Id);
            await RespondAsync(removed ? $"{role.Mention} is no longer a ticket role." : $"{role.Mention} wasn't a ticket role.",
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

            var archiveId = _tickets.GetArchiveChannel(Context.Guild.Id);
            var archive = archiveId.HasValue ? $"<#{archiveId}>" : "not set";

            await RespondAsync($"Channel: {channel}\nArchive: {archive}\nRoles: {rolesText}", ephemeral: true, allowedMentions: AllowedMentions.None);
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
