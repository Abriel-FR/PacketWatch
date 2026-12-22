<#
.SYNOPSIS
    Publie PacketWatch en un seul exécutable autonome (dossier §8.1, V2 §V2.7, V2.1 lot 23) et affiche sa taille.

.DESCRIPTION
    1. (-RefreshVendors) Régénère la base des fabricants depuis le registre IEEE (tools/MacVendors/GenerateMacVendors.cs).
    2. Vérifie la base des fabricants : absente → arrêt (sauf -AllowNoVendors) ; plus de 90 jours → avertissement.
    3. Lance les tests (sauf -SkipTests) : rien n'est publié si un test échoue. Le nombre de tests est lu dans un
       rapport TRX (indépendant de la langue de dotnet) et comparé au nombre attendu (-ExpectedTests).
    4. Publie src/PacketWatch.App en Release, autonome, single-file, compressé (réglages dans le .csproj).
    5. Affiche le fichier, sa taille (et l'écart avec la publication précédente), son empreinte SHA-256,
       et écrit la fiche publish\<version>\publication-<runtime>.txt.

    Résultat : publish\<version>\<runtime>\PacketWatch.exe (Windows) ou ...\PacketWatch (Linux).
    Les publications précédentes (autres versions, archives .zip) ne sont pas touchées.

.PARAMETER Runtime
    win-x64 (par défaut) ou linux-x64.

.PARAMETER RefreshVendors
    Télécharge le registre IEEE MA-L et régénère src/PacketWatch.Core/Nearby/Resources/mac-vendors.bin.gz.

.PARAMETER VendorsCsv
    Avec -RefreshVendors : fichier oui.csv déjà téléchargé (navigateur) au lieu du téléchargement.

.PARAMETER AllowNoVendors
    Publie même sans base des fabricants (fabricants affichés « inconnu »).

.PARAMETER SkipTests
    Ne lance pas les tests avant la publication.

.PARAMETER ExpectedTests
    Nombre de tests attendu (1373 depuis le bouton d'aide ; 1372 en 1.0.0 ; 795 en 0.3.0). Un écart n'interrompt pas la publication : il est signalé en jaune
    et écrit dans la fiche (tests ajoutés ou retirés sans mise à jour du script, projet de tests incomplet).

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\publish.ps1 -RefreshVendors

.EXAMPLE
    .\publish.ps1 -Runtime linux-x64 -SkipTests
#>
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'linux-x64')]
    [string] $Runtime = 'win-x64',

    [switch] $RefreshVendors,

    [string] $VendorsCsv,

    [switch] $AllowNoVendors,

    [switch] $SkipTests,

    [int] $ExpectedTests = 1389
)

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot

# Build hors ligne sans attente : pas de télémétrie .NET ni Avalonia (décision du lot 6).
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:AVALONIA_TELEMETRY_OPTOUT = '1'

$fr = [System.Globalization.CultureInfo]::GetCultureInfo('fr-FR')

function Stop-Publication([string] $Message, [int] $Code = 1) {
    Write-Host $Message -ForegroundColor Red
    exit $Code
}

function Invoke-Step([string] $Title, [scriptblock] $Command) {
    Write-Host ''
    Write-Host "== $Title" -ForegroundColor Cyan
    & $Command
    if ($LASTEXITCODE -ne 0) {
        Stop-Publication "Échec : $Title (code $LASTEXITCODE). Publication interrompue." $LASTEXITCODE
    }
}

function Format-Mo([long] $Bytes) { ($Bytes / 1MB).ToString('0.0', $fr) }

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Stop-Publication 'Le SDK .NET 10 est introuvable (commande dotnet).'
}

# Version : Directory.Build.props (<Version>), aussi inscrite dans l'exe.
$props = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Directory.Build.props') -Raw
$version = if ($props -match '<Version>\s*([^<\s]+)\s*</Version>') { $Matches[1] } else { '0.0.0' }

# ── 1. Base des fabricants ───────────────────────────────────────────────
$vendorsFile = Join-Path $PSScriptRoot (Join-Path 'src' (Join-Path 'PacketWatch.Core' (Join-Path 'Nearby' (Join-Path 'Resources' 'mac-vendors.bin.gz'))))
$generator = Join-Path 'tools' (Join-Path 'MacVendors' 'GenerateMacVendors.cs')

if ($RefreshVendors) {
    if ($VendorsCsv) {
        if (-not (Test-Path -LiteralPath $VendorsCsv)) { Stop-Publication "Fichier introuvable : $VendorsCsv" }
        Invoke-Step 'Base des fabricants (fichier local)' { dotnet run $generator -- $VendorsCsv }
    }
    else {
        Invoke-Step 'Base des fabricants (registre IEEE)' { dotnet run $generator }
    }
}

$vendorsText = 'absente'
if (Test-Path -LiteralPath $vendorsFile) {
    $vendors = Get-Item -LiteralPath $vendorsFile
    $age = [int]((Get-Date) - $vendors.LastWriteTime).TotalDays
    $vendorsText = '{0} Ko, générée le {1}' -f [int]($vendors.Length / 1KB), $vendors.LastWriteTime.ToString('dd/MM/yyyy HH:mm', $fr)
    Write-Host ''
    Write-Host "Base des fabricants : $vendorsText"
    if ($age -gt 90) {
        Write-Host "Attention : base de plus de 90 jours ($age j). Relancer avec -RefreshVendors." -ForegroundColor Yellow
    }
}
elseif ($AllowNoVendors) {
    Write-Host 'Attention : base des fabricants absente, les fabricants seront « inconnus ».' -ForegroundColor Yellow
}
else {
    Stop-Publication ("Base des fabricants absente ($vendorsFile).`n" +
        'Relancer avec -RefreshVendors (ou -RefreshVendors -VendorsCsv C:\...\oui.csv), ou -AllowNoVendors.')
}

# ── 2. Tests ─────────────────────────────────────────────────────────────
$testsText = 'non lancés (-SkipTests)'
$testsWarning = $null
if (-not $SkipTests) {
    Write-Host ''
    Write-Host "== Tests (attendus : $ExpectedTests)" -ForegroundColor Cyan
    # Comptage lu dans un rapport TRX : la sortie console de dotnet test est traduite (« réussite », « total »…)
    # selon la langue de Windows, le TRX ne l'est pas. Sortie standard seulement (2>&1 ferait échouer
    # Windows PowerShell 5.1 sur la moindre ligne d'erreur).
    $trxDir = Join-Path ([System.IO.Path]::GetTempPath()) ('PacketWatch-tests-' + [guid]::NewGuid().ToString('N'))
    dotnet test PacketWatch.sln -c Release --nologo --logger 'trx;LogFileName=publish.trx' --results-directory $trxDir |
        ForEach-Object { Write-Host $_ }
    $testCode = $LASTEXITCODE
    $passed = $null; $total = $null; $failed = $null
    $trx = Join-Path $trxDir 'publish.trx'
    if (Test-Path -LiteralPath $trx) {
        $counters = ([xml](Get-Content -LiteralPath $trx -Raw -Encoding UTF8)).TestRun.ResultSummary.Counters
        if ($counters) { $passed = [int]$counters.passed; $total = [int]$counters.total; $failed = [int]$counters.failed }
    }
    Remove-Item -LiteralPath $trxDir -Recurse -Force -ErrorAction SilentlyContinue
    if ($testCode -ne 0) {
        $detail = if ($null -ne $total) { " : $failed échec(s) sur $total" } else { '' }
        Stop-Publication "Échec : Tests (code $testCode)$detail. Publication interrompue." $testCode
    }
    if ($null -eq $total) {
        $testsText = 'réussis (nombre non lu)'
        $testsWarning = "Nombre de tests non lu (rapport TRX absent) : vérifier « $ExpectedTests » dans la sortie ci-dessus."
    }
    else {
        $testsText = '{0}/{1} réussis' -f $passed, $total
        if ($total -ne $ExpectedTests) {
            $testsText += " (attendu : $ExpectedTests)"
            $testsWarning = "Attention : $total tests exécutés, $ExpectedTests attendus. Mettre à jour -ExpectedTests si des tests ont été ajoutés."
        }
    }
    Write-Host ''
    Write-Host "Tests : $testsText"
    if ($testsWarning) { Write-Host $testsWarning -ForegroundColor Yellow }
}

# ── 3. Publication ───────────────────────────────────────────────────────
$publishRoot = Join-Path $PSScriptRoot 'publish'
$output = Join-Path $publishRoot (Join-Path $version $Runtime)
if (Test-Path -LiteralPath $output) { Remove-Item -LiteralPath $output -Recurse -Force }

$appProject = Join-Path 'src' (Join-Path 'PacketWatch.App' 'PacketWatch.App.csproj')
Invoke-Step "Publication $version $Runtime" {
    dotnet publish $appProject -c Release -r $Runtime -o $output --nologo
}

$exeName = if ($Runtime -like 'win-*') { 'PacketWatch.exe' } else { 'PacketWatch' }
$exe = Get-Item -LiteralPath (Join-Path $output $exeName)
$others = @(Get-ChildItem -LiteralPath $output -File | Where-Object { $_.Name -ne $exeName })
$hash = (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash
$fileVersion = if ($Runtime -like 'win-*' -and $exe.VersionInfo.ProductVersion) { $exe.VersionInfo.ProductVersion } else { $version }

# Publication précédente la plus récente du même runtime (autre dossier), pour l'écart de taille.
$previous = Get-ChildItem -LiteralPath $publishRoot -Recurse -File -Filter $exeName -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -ne $exe.FullName -and $_.Directory.Name -eq $Runtime } |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1

$sizeText = '{0} Mo ({1} octets)' -f (Format-Mo $exe.Length), $exe.Length.ToString('N0', $fr)
$deltaText = $null
if ($previous) {
    $delta = $exe.Length - $previous.Length
    $sign = if ($delta -ge 0) { '+' } else { '−' }
    $deltaText = '{0}{1} Mo par rapport à {2} ({3} Mo)' -f $sign, (Format-Mo ([math]::Abs($delta))), $previous.FullName.Substring($PSScriptRoot.Length + 1), (Format-Mo $previous.Length)
}

$sdk = (dotnet --version) 2>$null

Write-Host ''
Write-Host '== Résultat' -ForegroundColor Green
Write-Host ("Fichier     : {0}" -f $exe.FullName)
Write-Host ("Version     : {0}" -f $fileVersion)
Write-Host ("Taille      : {0}" -f $sizeText)
if ($deltaText) { Write-Host ("Écart       : {0}" -f $deltaText) }
Write-Host ("SHA-256     : {0}" -f $hash)
Write-Host ("Fabricants  : {0}" -f $vendorsText)
Write-Host ("Tests       : {0}" -f $testsText)
if ($testsWarning) { Write-Host $testsWarning -ForegroundColor Yellow }
if ($others.Count -gt 0) {
    Write-Host ("Attention : {0} fichier(s) en plus de l'exe : {1}" -f $others.Count, (($others | ForEach-Object Name) -join ', ')) -ForegroundColor Yellow
}

# Fiche de publication (à joindre à la recette).
$sheet = Join-Path $publishRoot (Join-Path $version "publication-$Runtime.txt")
$lines = @(
    "PacketWatch $fileVersion — $Runtime",
    ("Publié le   : {0}" -f (Get-Date).ToString('dd/MM/yyyy HH:mm:ss', $fr)),
    ("Machine     : {0}" -f [Environment]::MachineName),
    ("SDK .NET    : {0}" -f $sdk),
    ("Fichier     : {0}" -f $exe.FullName),
    ("Taille      : {0}" -f $sizeText)
)
if ($deltaText) { $lines += ("Écart       : {0}" -f $deltaText) }
$lines += @(
    ("SHA-256     : {0}" -f $hash),
    ("Fabricants  : {0}" -f $vendorsText),
    ("Tests       : {0}" -f $testsText)
)
[System.IO.File]::WriteAllLines($sheet, $lines, (New-Object System.Text.UTF8Encoding($true)))
Write-Host ("Fiche       : {0}" -f $sheet)
