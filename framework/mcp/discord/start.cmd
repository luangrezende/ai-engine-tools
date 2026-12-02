@echo off
setlocal
set "BASE=%~dp0"
where java >nul 2>&1 || (echo discord-mcp: Java 17+ not found in PATH 1>&2 & exit /b 1)
where aet >nul 2>&1 || (echo discord-mcp: aet not found in PATH 1>&2 & exit /b 1)
if not defined DISCORD_GUILD_ID if exist "%BASE%guild.txt" set /p DISCORD_GUILD_ID=<"%BASE%guild.txt"
aet mcp run discord --env DISCORD_TOKEN -- java "-Dlogging.file.name=%BASE%logs\discord-mcp-server.log" -jar "%BASE%discord-mcp.jar"
