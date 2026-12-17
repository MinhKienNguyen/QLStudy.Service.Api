$ErrorActionPreference = "Stop"

$backendRoot = Split-Path -Parent $PSScriptRoot
$frontendRoot = Join-Path (Split-Path -Parent $backendRoot) "QLStudy.Web.Portal"
$outputRoot = Join-Path $PSScriptRoot "out\update-images"

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    throw "Docker CLI was not found. Install and start Docker Desktop first."
}
if (-not (Test-Path -LiteralPath (Join-Path $frontendRoot "Dockerfile"))) {
    throw "Frontend repository was not found at: $frontendRoot"
}

New-Item -ItemType Directory -Force -Path $outputRoot | Out-Null

docker buildx build --platform linux/amd64 --load --tag qlstudy-backend:latest $backendRoot
if ($LASTEXITCODE -ne 0) { throw "Backend image build failed." }
docker buildx build --platform linux/amd64 --target server --load --tag qlstudy-frontend:latest $frontendRoot
if ($LASTEXITCODE -ne 0) { throw "Frontend image build failed." }

$exportId = [Guid]::NewGuid().ToString("N")
$images = @(
    @{ File = "backend-linux-amd64.tar"; Tag = "qlstudy-backend:latest" },
    @{ File = "frontend-linux-amd64.tar"; Tag = "qlstudy-frontend:latest" }
)
$temporaryPaths = @()
try {
    # Export both images before replacing the files from a previous successful build.
    foreach ($image in $images) {
        $temporaryPath = Join-Path $outputRoot ($image.File + ".$exportId.tmp")
        $temporaryPaths += $temporaryPath
        docker save --output $temporaryPath $image.Tag
        if ($LASTEXITCODE -ne 0) { throw "Image export failed: $($image.Tag)" }
    }
    for ($index = 0; $index -lt $images.Count; $index++) {
        Move-Item -LiteralPath $temporaryPaths[$index] -Destination (Join-Path $outputRoot $images[$index].File) -Force
    }
}
finally {
    foreach ($temporaryPath in $temporaryPaths) {
        if (Test-Path -LiteralPath $temporaryPath) {
            Remove-Item -LiteralPath $temporaryPath -Force
        }
    }
}

foreach ($image in $images) {
    $path = Join-Path $outputRoot $image.File
    $hash = Get-FileHash -LiteralPath $path -Algorithm SHA256
    Write-Host ($hash.Hash.ToLowerInvariant() + "  " + $image.File)
}
Write-Host "Two update images are ready in: $outputRoot"
Write-Host "See deploy/UPDATE-IMAGES.md for the one-time server setting and update commands."
