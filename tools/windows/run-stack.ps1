<#
  Starts the ConfReg stack on Windows. Browse http://localhost:5000 when it is up.

      .\tools\windows\run-stack.ps1                  everything (needs IIS Express for the net48 app)
      .\tools\windows\run-stack.ps1 -SkipLegacy      .NET 10 only: admin portal, no public wizard, no IIS needed
      .\tools\windows\run-stack.ps1 -RecreateDatabase
      .\tools\windows\run-stack.ps1 -Stop            stop what this script started
      .\tools\windows\run-stack.ps1 -SkipSqlContainer   SQL Server is already running (CI, or a local instance)
      .\tools\windows\run-stack.ps1 -LogToFile          write each app's output to %TEMP%\confreg instead of a window

  Prerequisites: Docker Desktop (SQL Server) and the .NET 10 SDK. Legacy.Web additionally needs IIS Express, because
  System.Web cannot run on Kestrel. Step-by-step equivalents and troubleshooting: docs/00-setup.md.

  Each process opens in its own window so its log is readable and it can be closed on its own.
  Convenience wrapper only. If a path differs on your machine, docs/00-setup.md lists the same steps as individual
  commands, which is the route to fall back on.
#>
[CmdletBinding()]
param(
  [switch]$RecreateDatabase,
  [switch]$SkipLegacy,
  [switch]$Stop,
  [switch]$SkipSqlContainer,
  [switch]$LogToFile,
  [string]$IisExpress
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot | Split-Path -Parent

function Default-Env($name, $value) {
  if (-not [Environment]::GetEnvironmentVariable($name)) { [Environment]::SetEnvironmentVariable($name, $value) }
}
# Demo values only. Real deployments supply these from user-secrets or the environment; see docs/03-libraries.md.
Default-Env 'ConfReg__ConnectionString' 'Server=localhost,1433;Database=ConfReg;User Id=sa;Password=ConfReg_Dev_Passw0rd!;TrustServerCertificate=True;'
Default-Env 'ConfReg__RemoteAppApiKey'  'deadbeefdeadbeefdeadbeefdeadbeef'
Default-Env 'ConfReg__LegacyCryptoKey'  'Y29uZnJlZy1kZW1vLWtleS1OT1QtQS1TRUNSRVQtMDA='
Default-Env 'ConfReg__LegacyCryptoIv'   'Y29uZnJlZy1kZW1vLWl2IQ=='
Default-Env 'ConfReg__PaymentApiKey'    'sk_test_DEMO_not_a_real_key'

function Step($text) { Write-Host "`n== $text" -ForegroundColor Cyan }

# A running .NET app holds its own DLLs open, so building over it fails with MSB3027 "The file is locked by ...".
# Any second run of this script would hit that, so stop previous instances BEFORE building. IIS Express is left alone:
# ASP.NET shadow-copies assemblies, so it does not lock Legacy.Web's bin, and killing every iisexpress.exe could take
# down unrelated sites. Use -Stop to shut that down too.
function Stop-ConfReg([switch]$IncludeIis) {
  $names = @('ConfReg.Gateway', 'ConfReg.Modern.Web', 'ConfReg.Jobs.Worker')
  foreach ($proc in @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $names -contains $_.ProcessName })) {
    Write-Host "  stopping $($proc.ProcessName) (pid $($proc.Id))"
    try { $proc | Stop-Process -Force -ErrorAction Stop } catch { Write-Warning "  could not stop $($proc.ProcessName): $_" }
  }
  if ($IncludeIis) {
    foreach ($proc in @(Get-Process -Name iisexpress -ErrorAction SilentlyContinue)) {
      Write-Host "  stopping iisexpress (pid $($proc.Id))"
      try { $proc | Stop-Process -Force -ErrorAction Stop } catch { Write-Warning "  could not stop iisexpress: $_" }
    }
  }
  Start-Sleep -Milliseconds 500   # let Windows release the file handles before MSBuild tries to overwrite them
}

# Start "dotnet run" for a project in its OWN window.
# -WorkingDirectory is passed as a parameter rather than on the command line, so a repository path containing a space
# (for example "D:\New folder\...") cannot break it. Start-Process does NOT quote -ArgumentList entries, so passing
# --project <path-with-space> silently handed dotnet a truncated path and the window died instantly, which looked like
# "localhost refused to connect" with no error anywhere.
function Start-App([string]$projectDir, [string]$logName) {
  if (-not (Test-Path $projectDir)) { throw "Project directory not found: $projectDir" }
  if ($LogToFile) {
    # No console is attached on a build agent, so an app that dies at start-up would otherwise leave nothing to read.
    $logDir = Join-Path $env:TEMP 'confreg'
    New-Item -ItemType Directory -Force -Path $logDir | Out-Null
    Start-Process -FilePath 'dotnet' -ArgumentList @('run', '-c', 'Release') -WorkingDirectory $projectDir `
      -RedirectStandardOutput (Join-Path $logDir "$logName.log") `
      -RedirectStandardError  (Join-Path $logDir "$logName.err.log")
  } else {
    Start-Process -FilePath 'dotnet' -ArgumentList @('run', '-c', 'Release') -WorkingDirectory $projectDir
  }
}

# Poll a URL until it answers, so a process that died on startup is reported here instead of in the browser.
function Wait-Until([string]$url, [string]$label, [string]$projectDir, [int]$seconds = 40) {
  # An app that answers with an error is a different problem from one that is not listening yet, and the two used to
  # look identical here: both just timed out. The last HTTP status and error page are kept so the report can tell
  # "nothing is listening" from "it started and then threw", which is almost always a configuration mistake.
  $lastStatus = $null
  $lastBody = $null

  for ($i = 0; $i -lt $seconds; $i++) {
    try {
      Invoke-WebRequest -Uri $url -UseBasicParsing -TimeoutSec 2 | Out-Null
      Write-Host "  $label is up" -ForegroundColor Green
      return $true
    } catch {
      if ($_.Exception.Response) {
        $lastStatus = $_.Exception.Response.StatusCode
        # ErrorDetails.Message carries the response body for a failed Invoke-WebRequest on both Windows PowerShell
        # and PowerShell 7, which is where ASP.NET's error page ends up.
        if ($_.ErrorDetails -and $_.ErrorDetails.Message) { $lastBody = $_.ErrorDetails.Message }
      }
      Start-Sleep -Seconds 1
    }
  }

  if ($lastStatus) {
    Write-Warning "$label answered at $url but with HTTP $([int]$lastStatus) ($lastStatus), so it started and then failed."
    if ($lastBody) {
      # ASP.NET's error page is HTML. The tags are stripped so the exception and stack are readable in a log.
      $text = ($lastBody -replace '(?s)<script.*?</script>', '' -replace '(?s)<style.*?</style>', '' -replace '<[^>]+>', ' ') `
              -replace '&lt;', '<' -replace '&gt;', '>' -replace '&amp;', '&' -replace '&quot;', '"' -replace '&#39;', "'"
      $text = ($text -split '\r?\n' | ForEach-Object { $_.Trim() } | Where-Object { $_ }) -join [Environment]::NewLine
      Write-Host '---- error page ----' -ForegroundColor Yellow
      Write-Host (($text -split [Environment]::NewLine | Select-Object -First 40) -join [Environment]::NewLine)
    }
  } else {
    Write-Warning "$label did not come up at $url (nothing answered on that port)."
  }
  Write-Warning 'Read the error in its own window, or run it in the foreground to see it:'
  Write-Warning "    dotnet run -c Release --project $projectDir"
  return $false
}

if ($Stop) {
  Step 'Stopping ConfReg processes'
  Stop-ConfReg -IncludeIis
  Write-Host 'Stopped. SQL Server is still running; use "docker compose down" to stop it too.'
  return
}

Step 'Stopping anything still running from a previous run'
Stop-ConfReg

if ($SkipSqlContainer) {
  Step 'SQL Server (assumed already running)'
} else {
  Step 'SQL Server (Docker)'
  if (-not (Test-Path (Join-Path $root '.env'))) { Copy-Item (Join-Path $root '.env.example') (Join-Path $root '.env') }
  docker compose --project-directory $root up -d
  if ($LASTEXITCODE -ne 0) { throw 'docker compose failed. Is Docker Desktop running?' }
}

Step 'Build (Release)'
dotnet build (Join-Path $root 'ConfReg.sln') -c Release
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

Step 'Database (created without needing Legacy.Web)'
$dbArgs = @('run','-c','Release','--project',(Join-Path $root 'tools\DbInit'))
if ($RecreateDatabase) { $dbArgs += @('--','--recreate') }
& dotnet @dbArgs
if ($LASTEXITCODE -ne 0) { throw 'Database init failed. SQL Server may still be starting; wait a few seconds and retry.' }

if (-not $SkipLegacy) {
  if (-not $IisExpress) {
    $IisExpress = @("$env:ProgramFiles\IIS Express\iisexpress.exe",
                    "${env:ProgramFiles(x86)}\IIS Express\iisexpress.exe") |
                  Where-Object { Test-Path $_ } | Select-Object -First 1
  }
  if (-not $IisExpress) {
    Write-Warning 'IIS Express not found: skipping Legacy.Web, so the public wizard will be unavailable.'
    Write-Warning 'Install IIS Express, or pass -IisExpress <full path>, or use -SkipLegacy to silence this.'
    $SkipLegacy = $true
  } else {
    Step 'Legacy.Web on IIS Express (http://localhost:5080)'
    # The path is quoted explicitly: Start-Process does not quote -ArgumentList entries, and the repository path may
    # contain a space.
    $sitePath = Join-Path $root 'src\Legacy.Web'
    $iisArgs = @("/path:`"$sitePath`"", '/port:5080')
    if ($LogToFile) {
      $logDir = Join-Path $env:TEMP 'confreg'
      New-Item -ItemType Directory -Force -Path $logDir | Out-Null
      Start-Process -FilePath $IisExpress -ArgumentList $iisArgs `
        -RedirectStandardOutput (Join-Path $logDir 'iisexpress.log') `
        -RedirectStandardError  (Join-Path $logDir 'iisexpress.err.log')
    } else {
      Start-Process -FilePath $IisExpress -ArgumentList $iisArgs
    }
  }
}

Step 'Modern.Web (http://localhost:5100)'
# While the login page still lives on Legacy.Web, Modern.Web accepts that login via the shared session.
[Environment]::SetEnvironmentVariable('Auth__AcceptLegacySession', $(if ($SkipLegacy) { 'false' } else { 'true' }))
Start-App (Join-Path $root 'src\Modern.Web') 'modern'

Step 'Gateway (http://localhost:5000)'
# Without Legacy.Web there is nowhere to log in, so the login page has to come from Modern.Web.
if ($SkipLegacy) { [Environment]::SetEnvironmentVariable('Migration__Pages__Account', 'Modern') }
Start-App (Join-Path $root 'src\Gateway') 'gateway'

Step 'Waiting for the apps to answer'
$modernUp  = Wait-Until 'http://localhost:5100/health/live'   'Modern.Web' 'src\Modern.Web'
$gatewayUp = Wait-Until 'http://localhost:5000/gateway/health' 'Gateway'    'src\Gateway'

# Legacy.Web is probed as well, through IIS Express directly. It was not, and the result was a script that announced
# a healthy stack while the public wizard was dead: the gateway answered its own health endpoint, every page it
# forwards to Legacy.Web returned 502, and the first sign of trouble was the test harness saying the application was
# not answering - which pointed at the wrong app entirely.
$legacyUp = $true
if (-not $SkipLegacy) {
  $legacyUp = Wait-Until 'http://localhost:5080/Home/Index' 'Legacy.Web (IIS Express)' 'src\Legacy.Web'
  if (-not $legacyUp) {
    # Print what IIS Express said, here, rather than naming a file nobody will open. On an unattended agent that file
    # is the only account of why the legacy half did not start, and it disappears with the machine.
    foreach ($name in @('iisexpress.log', 'iisexpress.err.log')) {
      $file = Join-Path $env:TEMP "confreg\$name"
      if (Test-Path $file) {
        $text = (Get-Content $file -Tail 40) -join [Environment]::NewLine
        Write-Host "---- $name ----" -ForegroundColor Yellow
        Write-Host $(if ([string]::IsNullOrWhiteSpace($text)) { '(empty: IIS Express wrote nothing and exited)' } else { $text })
      }
    }
    $alive = Get-Process -Name 'iisexpress' -ErrorAction SilentlyContinue
    Write-Host "iisexpress process running: $([bool]$alive)" -ForegroundColor Yellow
  }
}

if (-not ($modernUp -and $gatewayUp -and $legacyUp)) {
  # Exit non-zero so an automated caller fails at the point of the problem. Without this a build agent sails past a
  # dead stack and reports "nothing is answering" from the test step instead, which hides the real error.
  Write-Error 'The stack is not fully up; see the errors above and the logs in $env:TEMP\confreg.'
  exit 1
}

Write-Host "`nOpen:" -ForegroundColor Green
Write-Host '  http://localhost:5000/Admin           admin portal  (served by .NET 10)'
if (-not $SkipLegacy) { Write-Host '  http://localhost:5000/Register/Step1  public wizard (served by .NET Framework 4.8)' }
Write-Host '  http://localhost:5000/gateway/routes  which app owns each page'
Write-Host "`nAdmin login: admin@confreg.example / ConfReg-Demo-1!"
