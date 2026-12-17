param(
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9_.-]*$')]
    [string]$Version = "1.0.3"
)

$ErrorActionPreference = "Stop"
$backendRoot = Split-Path -Parent $PSScriptRoot
$frontendRoot = Join-Path (Split-Path -Parent $backendRoot) "QLStudy.Web.Portal"
$outputRoot = Join-Path $PSScriptRoot "out"
$bundleRoot = Join-Path $outputRoot "server-$Version-linux-amd64"
$bundleArchive = Join-Path $outputRoot "qlstudy-server-$Version-linux-amd64.tar.gz"

New-Item -ItemType Directory -Force -Path $bundleRoot | Out-Null

docker buildx build --platform linux/amd64 --load --tag "qlstudy-backend:$Version" $backendRoot
if ($LASTEXITCODE -ne 0) { throw "Backend image build failed." }
docker buildx build --platform linux/amd64 --target server --load --tag "qlstudy-frontend:$Version" $frontendRoot
if ($LASTEXITCODE -ne 0) { throw "Frontend image build failed." }

foreach ($name in @("docker-compose.yml", "start.sh", "README.md", "BUILD-NOTES.md")) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "server\$name") -Destination (Join-Path $bundleRoot $name)
}

$envPath = Join-Path $bundleRoot ".env"
if (-not (Test-Path -LiteralPath $envPath)) {
    $randomGenerator = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $randomBytes = New-Object byte[] 48
        $randomGenerator.GetBytes($randomBytes)
        $jwtSecret = [BitConverter]::ToString($randomBytes).Replace("-", "").ToLowerInvariant()
    }
    finally { $randomGenerator.Dispose() }
    $environmentText = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot "server\.env.example"))
    $environmentText = [regex]::Replace($environmentText, '(?m)^APP_VERSION=[^\r\n]*', "APP_VERSION=$Version")
    $environmentText = $environmentText.Replace("CHANGE_ME_GENERATE_JWT_KEY", $jwtSecret)
    [System.IO.File]::WriteAllText($envPath, $environmentText, (New-Object System.Text.UTF8Encoding($false)))
}

$imageFiles = @(
    @{ File = "backend-linux-amd64.tar"; Tag = "qlstudy-backend:$Version" },
    @{ File = "frontend-linux-amd64.tar"; Tag = "qlstudy-frontend:$Version" }
)
$checksumLines = @()
foreach ($image in $imageFiles) {
    $imagePath = Join-Path $bundleRoot $image.File
    docker save --output $imagePath $image.Tag
    if ($LASTEXITCODE -ne 0) { throw "Image export failed: $($image.Tag)" }
    $hash = Get-FileHash -LiteralPath $imagePath -Algorithm SHA256
    $checksumLines += ($hash.Hash.ToLowerInvariant() + "  " + $image.File)
}
[System.IO.File]::WriteAllText((Join-Path $bundleRoot "images.sha256"), ($checksumLines -join "`n") + "`n", (New-Object System.Text.UTF8Encoding($false)))

tar.exe -czf $bundleArchive -C $bundleRoot .
if ($LASTEXITCODE -ne 0) { throw "Deployment bundle creation failed." }
$archiveHash = Get-FileHash -LiteralPath $bundleArchive -Algorithm SHA256
[System.IO.File]::WriteAllText(($bundleArchive + ".sha256"), $archiveHash.Hash.ToLowerInvariant() + "  " + (Split-Path -Leaf $bundleArchive) + "`n", (New-Object System.Text.UTF8Encoding($false)))
Write-Host "Server bundle ready: $bundleArchive"
Write-Host "Fill the server PostgreSQL account in .env, then run sudo sh ./start.sh on the VPS."
