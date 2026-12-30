#Requires -Version 5.1
<#
.SYNOPSIS
    Publishes the AwaDock WebAssembly app and deploys the static site (promo
    homepage + /app/ WebAssembly demo) to the gh-pages branch of origin
    (GitHub Pages).

.DESCRIPTION
    Steps:
      1. dotnet publish src\AwaDock.Browser\AwaDock.Browser.csproj -c Release -o artifacts\browser
      2. Verify site\index.html and artifacts\browser\wwwroot\index.html exist.
      3. Add .nojekyll so GitHub Pages serves the files verbatim.
      4. Replace the contents of the gh-pages branch in a throw-away staging
         repository (an orphan branch is created if gh-pages does not exist yet)
         and push it to origin. The promo homepage from site\ is placed at the
         repository root and the WebAssembly app from wwwroot\ goes under app\.

    GitHub Pages is published from the gh-pages branch; CI does not deploy.
    Homepage URL : https://mrsealhh.github.io/awa-dock/
    Demo app URL : https://mrsealhh.github.io/awa-dock/app/

.PARAMETER SkipPublish
    Reuse the existing artifacts\browser output instead of running dotnet publish.

.PARAMETER Message
    Commit message for the gh-pages commit. Defaults to
    "deploy: publish AwaDock web build yyyy-MM-dd HH:mm".

.EXAMPLE
    pwsh -File scripts\deploy-browser.ps1
    pwsh -File scripts\deploy-browser.ps1 -SkipPublish -Message "deploy: refresh splash"
#>
[CmdletBinding()]
param(
    [switch]$SkipPublish,
    [string]$Message = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$PagesUrl = 'https://mrsealhh.github.io/awa-dock/'
$AppUrl = $PagesUrl + 'app/'
$Root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$Project = Join-Path $Root 'src\AwaDock.Browser\AwaDock.Browser.csproj'
$PublishDir = Join-Path $Root 'artifacts\browser'
$WwwRoot = Join-Path $PublishDir 'wwwroot'
$SiteDir = Join-Path $Root 'site'
$Utf8NoBom = New-Object System.Text.UTF8Encoding($false)

function Invoke-Git {
    param(
        [Parameter(Mandatory = $true)][string]$WorkDir,
        [Parameter(Mandatory = $true)][string[]]$GitArgs
    )
    & git -C $WorkDir @GitArgs
    if ($LASTEXITCODE -ne 0) {
        throw ("git " + ($GitArgs -join ' ') + " failed with exit code $LASTEXITCODE")
    }
}

function Get-GitOutput {
    param(
        [Parameter(Mandatory = $true)][string]$WorkDir,
        [Parameter(Mandatory = $true)][string[]]$GitArgs
    )
    # Windows PowerShell 5.1 turns redirected native stderr into errors when
    # $ErrorActionPreference is Stop, so relax it just for this capture.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & git -C $WorkDir @GitArgs 2>&1
        $code = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $previous
    }
    if ($code -ne 0) {
        throw ("git " + ($GitArgs -join ' ') + " failed with exit code $code`n" + (($output | Out-String).Trim()))
    }
    return (($output | ForEach-Object { "$_" }) -join "`n").Trim()
}

Write-Host '== AwaDock pages deploy ==' -ForegroundColor Cyan
Write-Host "Repo root : $Root"
Write-Host "Homepage  : $PagesUrl  (site/ -> gh-pages root)"
Write-Host "Demo app  : $AppUrl  (wwwroot/ -> gh-pages app/)"
Write-Host ''

# ---------------------------------------------------------------------------
# 1. Publish the WebAssembly app
# ---------------------------------------------------------------------------
if ($SkipPublish) {
    Write-Host '[1/5] Skipping dotnet publish (-SkipPublish).' -ForegroundColor Yellow
} else {
    Write-Host '[1/5] Publishing AwaDock.Browser (Release)...' -ForegroundColor Cyan
    # Publish into a clean folder so stale fingerprinted .wasm assets from older
    # builds never leak into the gh-pages deployment.
    if (Test-Path -LiteralPath $PublishDir) {
        Remove-Item -LiteralPath $PublishDir -Recurse -Force
    }
    Push-Location $Root
    try {
        & dotnet publish $Project -c Release -o $PublishDir
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet publish failed with exit code $LASTEXITCODE"
        }
    } finally {
        Pop-Location
    }
}

# ---------------------------------------------------------------------------
# 2. Verify the promo homepage and the published WebAssembly app
# ---------------------------------------------------------------------------
$siteIndexPath = Join-Path $SiteDir 'index.html'
if (-not (Test-Path -LiteralPath $siteIndexPath -PathType Leaf)) {
    throw "Promo homepage was not found: $siteIndexPath (expected site\index.html in the repository)."
}
$indexPath = Join-Path $WwwRoot 'index.html'
if (-not (Test-Path -LiteralPath $indexPath -PathType Leaf)) {
    throw "Published wwwroot was not found: $indexPath (run without -SkipPublish first)."
}
$mainJsPath = Join-Path $WwwRoot 'main.js'
if (-not (Test-Path -LiteralPath $mainJsPath -PathType Leaf)) {
    Write-Warning "main.js is missing from $WwwRoot - the published site may be incomplete."
}
Write-Host "[2/5] Homepage verified : $SiteDir" -ForegroundColor Cyan
Write-Host "[2/5] Web app verified  : $WwwRoot" -ForegroundColor Cyan

# ---------------------------------------------------------------------------
# 3. Flag file for GitHub Pages (serve verbatim, no Jekyll processing)
# ---------------------------------------------------------------------------
[System.IO.File]::WriteAllBytes((Join-Path $WwwRoot '.nojekyll'), [byte[]]@())
Write-Host '[3/5] .nojekyll is in place.' -ForegroundColor Cyan

# ---------------------------------------------------------------------------
# 4. Stage gh-pages in a temporary repository and push it
# ---------------------------------------------------------------------------
if ([string]::IsNullOrWhiteSpace($Message)) {
    $Message = 'deploy: publish AwaDock homepage + web build ' + (Get-Date -Format 'yyyy-MM-dd HH:mm')
}

$remoteUrl = Get-GitOutput -WorkDir $Root -GitArgs @('remote', 'get-url', 'origin')
if ([string]::IsNullOrWhiteSpace($remoteUrl)) {
    throw "Git remote 'origin' is not configured in $Root."
}

$gitName = ''
$gitEmail = ''
try { $gitName = (Get-GitOutput -WorkDir $Root -GitArgs @('config', 'user.name')) } catch { $gitName = '' }
try { $gitEmail = (Get-GitOutput -WorkDir $Root -GitArgs @('config', 'user.email')) } catch { $gitEmail = '' }
if ([string]::IsNullOrWhiteSpace($gitName)) { $gitName = 'AwaDock Deploy' }
if ([string]::IsNullOrWhiteSpace($gitEmail)) { $gitEmail = 'deploy@awalens.local' }

$remoteHeads = Get-GitOutput -WorkDir $Root -GitArgs @('ls-remote', '--heads', 'origin', 'gh-pages')
$hasRemoteBranch = -not [string]::IsNullOrWhiteSpace($remoteHeads)

$stage = Join-Path ([System.IO.Path]::GetTempPath()) ('awa-dock-gh-pages-' + [Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $stage -Force)

try {
    Invoke-Git -WorkDir $stage -GitArgs @('init', '-q')
    Invoke-Git -WorkDir $stage -GitArgs @('remote', 'add', 'origin', $remoteUrl)

    if ($hasRemoteBranch) {
        Write-Host '  Fetching existing gh-pages branch (depth 1)...'
        Invoke-Git -WorkDir $stage -GitArgs @('fetch', '--depth', '1', 'origin', 'gh-pages')
        Invoke-Git -WorkDir $stage -GitArgs @('checkout', '-q', '-B', 'gh-pages', 'FETCH_HEAD')
    } else {
        Write-Host '  Remote branch gh-pages does not exist yet; creating an orphan branch.' -ForegroundColor Yellow
        Invoke-Git -WorkDir $stage -GitArgs @('checkout', '-q', '--orphan', 'gh-pages')
    }

    # Keep a custom-domain CNAME if the branch already carries one.
    $cnamePath = Join-Path $stage 'CNAME'
    $cnameText = $null
    if (Test-Path -LiteralPath $cnamePath -PathType Leaf) {
        $cnameText = [System.IO.File]::ReadAllText($cnamePath)
    }

    # Wipe the working tree (everything except .git), then copy the promo
    # homepage to the root and the WebAssembly app into the app/ subfolder.
    Get-ChildItem -LiteralPath $stage -Force | Where-Object { $_.Name -ne '.git' } | ForEach-Object {
        Remove-Item -LiteralPath $_.FullName -Recurse -Force
    }
    Copy-Item -Path (Join-Path $SiteDir '*') -Destination $stage -Recurse -Force
    $appDir = Join-Path $stage 'app'
    [void](New-Item -ItemType Directory -Path $appDir -Force)
    Copy-Item -Path (Join-Path $WwwRoot '*') -Destination $appDir -Recurse -Force
    if ($null -ne $cnameText -and $cnameText.Length -gt 0) {
        [System.IO.File]::WriteAllText($cnamePath, $cnameText, $Utf8NoBom)
    }
    # Copy-Item '*' skips dotfiles, so write .nojekyll explicitly at the root.
    [System.IO.File]::WriteAllBytes((Join-Path $stage '.nojekyll'), [byte[]]@())
    Write-Host '  Staged homepage files at gh-pages root and WebAssembly app under app\.' -ForegroundColor DarkGray

    Invoke-Git -WorkDir $stage -GitArgs @('-c', 'core.autocrlf=false', 'add', '-A')
    $pending = Get-GitOutput -WorkDir $stage -GitArgs @('status', '--porcelain')

    if ([string]::IsNullOrWhiteSpace($pending)) {
        Write-Host '[4/5] gh-pages is already up to date; nothing to commit.' -ForegroundColor Yellow
    } else {
        Invoke-Git -WorkDir $stage -GitArgs @('-c', "user.name=$gitName", '-c', "user.email=$gitEmail", 'commit', '-q', '-m', $Message)
        Write-Host "[4/5] Committed to gh-pages: $Message" -ForegroundColor Cyan
        Write-Host '  Pushing to origin gh-pages...'
        Invoke-Git -WorkDir $stage -GitArgs @('push', '--porcelain', 'origin', 'HEAD:refs/heads/gh-pages')
    }
} finally {
    if (Test-Path -LiteralPath $stage) {
        # git marks object files read-only on Windows; clear attributes before removal.
        Get-ChildItem -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue | ForEach-Object {
            try { $_.Attributes = [System.IO.FileAttributes]::Normal } catch { }
        }
        Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host ''
Write-Host '[5/5] Deployed successfully.' -ForegroundColor Green
Write-Host "Homepage    : $PagesUrl" -ForegroundColor Green
Write-Host "Online demo : $AppUrl" -ForegroundColor Green
Write-Host 'Note: it can take a minute for the Pages CDN to reflect the new build.'

