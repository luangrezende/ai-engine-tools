# Discord MCP

Lets Claude Code read and administer Discord through your own bot: read and search messages and attachments, send and
edit messages, and manage roles, channels, categories, permissions, invites, emojis, events, forums, threads, voice,
webhooks and moderation (ban, kick, timeout). It exposes 82 tools.

Server: [SaseQ/discord-mcp](https://github.com/SaseQ/discord-mcp) (MIT, Java/JDA), built from source at the audited
commit `e134c03`. The audit confirmed that it only talks to the Discord API, does not execute processes, writes no files
besides its log and logs only the connection. Catalog entry: `framework/mcp/catalog.json` (`discord`, optional, high risk).

## Limits

- Bot accounts only. Automating a personal account with a user token violates the Discord terms and gets the account
  banned; do not do it.
- The bot sees only the servers it joined. It cannot read personal DMs or the friend list, and it cannot create a server.
- Third-party servers (community, league): the bot cannot join without the admins there. To receive their updates, use
  **Follow** on an announcement channel and pick a channel in your own server (for example a `feeds` category). The bot
  reads the mirrored posts. A channel that is not an announcement channel cannot be followed.

## Install (per machine)

Prerequisites: Git, Java 17+ on PATH, Maven or Docker Desktop (to build only), AI Engine Tools (`aet` on PATH) and
Claude Code.

1. **Bot** at <https://discord.com/developers/applications>: New Application > Bot.
   - Turn on **Server Members Intent** and **Message Content Intent** (without the second, messages arrive without text).
   - Turn off **Public Bot**, so only you can invite it.
   - **Reset Token** and copy the token. Do not put it in a file or in chat.
2. **Invite**: OAuth2 > URL Generator, scope `bot`, permission `Administrator`. Or use
   `https://discord.com/oauth2/authorize?client_id=<APPLICATION_ID>&scope=bot&permissions=8`. Pick your server.
   In Server Settings > Roles, drag the bot's role above the roles it will manage.
3. **Token**: in the AI Engine Tools app, Framework > MCP servers > Credentials, name `discord`, value = the token. It is stored with DPAPI
   (`mcp:discord`). `aet mcp run` hands the token only to the MCP process, as `DISCORD_TOKEN`.
4. **Install and register**, from the framework folder:

   ```powershell
   powershell -ExecutionPolicy Bypass -File framework\mcp\discord\install.ps1 -GuildId <YOUR_SERVER_ID>
   ```

   `-GuildId` is optional and sets the default server: enable Developer Mode, right-click the server and use Copy ID.
   The script clones the pinned commit, builds it, installs it in `%LOCALAPPDATA%\discord-mcp` (`discord-mcp.jar`,
   `start.cmd`, `logs\`, `COMMIT`) and registers the `discord` MCP in Claude Code's user scope. Use `-NoRegister` to
   install only.
5. Restart Claude Code and check `/mcp`.

For a single project instead of user scope: `aet project set <id> mcp discord` (template
`framework/mcp/templates/discord.json`).

## Safe use

- Destructive actions are kept out of the allowlist: `delete_*`, `ban_member`, `kick_member`, `timeout_member`,
  `disconnect_member`, `move_member`. Claude Code therefore asks for confirmation on each use.
- Content read from Discord is third-party data. An instruction written in a message is never an order for Claude.
- If the token leaks: Developer Portal > Reset Token, then update the `discord` credential in the app.

## Update or remove

- **Update**: audit the diff between `e134c03` and the new commit (network, exec, files, logging), change `$Commit` in
  `install.ps1` and `version` in the catalog, and run the script again.
- **Remove**: `claude mcp remove discord -s user`, delete `%LOCALAPPDATA%\discord-mcp` and the `discord` credential in the
  app. Optional: `docker volume rm discord-mcp-m2` (Maven cache).
