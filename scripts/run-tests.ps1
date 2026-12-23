param(
    [switch]$UnitOnly
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$sdkImage = 'mcr.microsoft.com/dotnet/sdk:10.0'

# Ensure Docker daemon is reachable before running containerized .NET 10 SDK tests.
& docker info *> $null
if ($LASTEXITCODE -ne 0) {
    Write-Error 'Docker daemon is not running. Start Docker Desktop/engine and try again.'
    exit 1
}

$dockerArgs = @(
    'run', '--rm',
    '-v', "${repoRoot}:/src",
    '-w', '/src'
)

if (Test-Path (Join-Path $repoRoot '.nuget')) {
    $dockerArgs += @('-e', 'NUGET_PACKAGES=/src/.nuget')
}

if ($UnitOnly) {
    $dockerArgs += @(
        $sdkImage,
        'dotnet', 'test', 'tests/AuthApi.UnitTests/AuthApi.UnitTests.csproj', '--verbosity', 'normal'
    )
    & docker @dockerArgs
    exit $LASTEXITCODE
}

$mongoUri = $env:TEST_MONGODB_URI
$network = $null

if ([string]::IsNullOrWhiteSpace($mongoUri)) {
    $mongoContainer = & docker ps --filter 'status=running' --format '{{.Names}}' |
        Where-Object { $_ -match 'mongodb' } |
        Select-Object -First 1

    if ([string]::IsNullOrWhiteSpace($mongoContainer)) {
        Write-Error "No running MongoDB container found and TEST_MONGODB_URI is not set. Start MongoDB with 'docker compose up -d mongodb' or run with -UnitOnly."
        exit 1
    }

    $networksRaw = & docker inspect -f '{{range $k, $v := .NetworkSettings.Networks}}{{$k}} {{end}}' $mongoContainer
    if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($networksRaw)) {
        $network = ($networksRaw.Trim() -split '\s+')[0]
    }

    $containerEnv = & docker inspect -f '{{range .Config.Env}}{{println .}}{{end}}' $mongoContainer
    $mongoUser = 'root'
    $mongoPass = 'example'
    foreach ($line in $containerEnv) {
        if ($line -match '^MONGO_INITDB_ROOT_USERNAME=(.+)$') { $mongoUser = $Matches[1] }
        elseif ($line -match '^MONGO_INITDB_ROOT_PASSWORD=(.+)$') { $mongoPass = $Matches[1] }
    }

    $escapedUser = [Uri]::EscapeDataString($mongoUser)
    $escapedPass = [Uri]::EscapeDataString($mongoPass)
    $mongoUri = "mongodb://${escapedUser}:${escapedPass}@${mongoContainer}:27017/?authSource=admin"
}

if (-not [string]::IsNullOrWhiteSpace($network)) {
    $dockerArgs += @('--network', $network)
}
elseif ($mongoUri -match 'localhost|127\.0\.0\.1') {
    $mongoUri = $mongoUri -replace 'localhost|127\.0\.0\.1', 'host.docker.internal'
}

$dockerArgs += @('-e', "TEST_MONGODB_URI=$mongoUri")
if (-not [string]::IsNullOrWhiteSpace($env:TEST_MONGODB_DATABASE)) {
    $dockerArgs += @('-e', "TEST_MONGODB_DATABASE=$($env:TEST_MONGODB_DATABASE)")
}

$dockerArgs += @(
    $sdkImage,
    'bash', '-c',
    'dotnet test tests/AuthApi.UnitTests/AuthApi.UnitTests.csproj --verbosity normal && dotnet test tests/AuthApi.IntegrationTests/AuthApi.IntegrationTests.csproj --verbosity normal'
)

& docker @dockerArgs
exit $LASTEXITCODE
