param(
    [string]$GuildId,
    [switch]$NoRegister
)
$ErrorActionPreference = 'Stop'

$Repo = 'https://github.com/SaseQ/discord-mcp'
$Commit = 'e134c03714cfadf786b686e3045b92537042a240'
$MavenImage = 'maven:3.9.6-amazoncorretto-17'
$Target = Join-Path $env:LOCALAPPDATA 'discord-mcp'
$Source = Join-Path $Target 'build-src'

function Assert-Command([string]$Name, [string]$Hint) {
    if (-not (Get-Command $Name -ErrorAction SilentlyContinue)) { throw "$Name not found: $Hint" }
}
function Invoke-Native([scriptblock]$Block, [string]$What) {
    & $Block
    if ($LASTEXITCODE -ne 0) { throw "$What failed (exit $LASTEXITCODE)" }
}

Assert-Command git 'install Git'
Assert-Command java 'install a JDK 17+ (e.g. winget install Microsoft.OpenJDK.21)'
Assert-Command aet 'install AI Engine Tools (the token is kept in its DPAPI vault)'

New-Item -ItemType Directory -Force (Join-Path $Target 'logs') | Out-Null
if (Test-Path $Source) { Remove-Item -Recurse -Force $Source }

Invoke-Native { git clone -q $Repo $Source } 'git clone'
Invoke-Native { git -C $Source -c advice.detachedHead=false checkout -q $Commit } 'git checkout'
if ((git -C $Source rev-parse HEAD) -ne $Commit) { throw "HEAD differs from the audited commit $Commit" }

# Docker only builds the jar; the server runs on the host JVM so no container stays up.
if (Get-Command mvn -ErrorAction SilentlyContinue) {
    Push-Location $Source
    try { Invoke-Native { mvn -q -B package -DskipTests } 'mvn package' } finally { Pop-Location }
} else {
    Assert-Command docker 'install Maven or Docker Desktop to build'
    Invoke-Native { docker run --rm -v "${Source}:/app" -v discord-mcp-m2:/root/.m2 -w /app $MavenImage mvn -q -B package -DskipTests } 'Docker build'
}

$jar = Get-ChildItem (Join-Path $Source 'target') -Filter 'discord-mcp-*.jar' | Select-Object -First 1
if (-not $jar) { throw 'jar not produced in target/' }
Copy-Item $jar.FullName (Join-Path $Target 'discord-mcp.jar') -Force
Copy-Item (Join-Path $PSScriptRoot 'start.cmd') (Join-Path $Target 'start.cmd') -Force
Set-Content -Encoding ascii (Join-Path $Target 'COMMIT') $Commit
if ($GuildId) { Set-Content -Encoding ascii (Join-Path $Target 'guild.txt') $GuildId.Trim() }
Remove-Item -Recurse -Force $Source

Write-Host "discord-mcp installed in $Target (commit $($Commit.Substring(0, 7)))"

if ($NoRegister) { return }
Assert-Command claude 'install Claude Code or run with -NoRegister'
cmd /c "claude mcp get discord >nul 2>&1"
if ($LASTEXITCODE -eq 0) {
    Write-Host 'MCP "discord" is already registered in Claude Code; kept.'
} else {
    $start = Join-Path $Target 'start.cmd'
    Invoke-Native { cmd /c "claude mcp add discord -s user -- cmd /c `"$start`"" } 'claude mcp add'
    Write-Host 'MCP "discord" registered in the Claude Code user scope.'
}
Write-Host 'Next: add the bot token in the AI Engine Tools app (Framework > MCP servers > Credentials) with the name "discord".'
