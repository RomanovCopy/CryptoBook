[CmdletBinding()]
param(
    [string] $Destination = (Join-Path $PSScriptRoot '..\..\artifacts\ffmpeg-core-source')
)

$ErrorActionPreference = 'Stop'
$Destination = [IO.Path]::GetFullPath($Destination)
[IO.Directory]::CreateDirectory($Destination) | Out-Null
$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\..\compliance\ffmpeg\package-manifest.json') -Raw | ConvertFrom-Json

$sources = @(
    [ordered]@{
        Name = 'ffmpeg'
        Repository = $manifest.nativeBuild.ffmpegRepository
        Commit = $manifest.nativeBuild.ffmpegCommit
        Archive = "ffmpeg-$($manifest.nativeBuild.ffmpegCommit).zip"
    },
    [ordered]@{
        Name = 'flyleaf'
        Repository = 'https://github.com/SuRGeoNix/Flyleaf.git'
        Commit = $manifest.runtimeSource.releaseCommit
        Archive = "flyleaf-$($manifest.runtimeSource.releaseCommit).zip"
    }
)

$records = [Collections.Generic.List[object]]::new()
foreach ($source in $sources) {
    $work = [IO.Path]::GetFullPath((Join-Path $Destination ".work-$($source.Name)"))
    $destinationPrefix = $Destination.TrimEnd([IO.Path]::DirectorySeparatorChar) +
        [IO.Path]::DirectorySeparatorChar
    if (-not $work.StartsWith($destinationPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to use a work directory outside the destination: $work"
    }
    if (Test-Path -LiteralPath $work) {
        throw "Temporary clone already exists: $work"
    }

    try {
        & git clone --quiet --filter=blob:none --no-checkout $source.Repository $work
        if ($LASTEXITCODE -ne 0) { throw "Clone failed: $($source.Repository)" }
        & git -C $work fetch --quiet --depth=1 origin $source.Commit
        if ($LASTEXITCODE -ne 0) { throw "Fetch failed: $($source.Commit)" }
        $resolved = (& git -C $work rev-parse $source.Commit).Trim()
        if ($resolved -cne $source.Commit) {
            throw "Commit mismatch for $($source.Name): $resolved"
        }

        $archivePath = Join-Path $Destination $source.Archive
        & git -C $work archive --format=zip `
            --prefix="$($source.Name)-$($source.Commit)/" `
            --output=$archivePath $source.Commit
        if ($LASTEXITCODE -ne 0) { throw "Archive failed: $($source.Name)" }

        $file = Get-Item -LiteralPath $archivePath
        $records.Add([ordered]@{
            name = $source.Name
            repository = $source.Repository
            commit = $source.Commit
            file = $file.Name
            size = $file.Length
            sha256 = (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash
        })
    }
    finally {
        if (Test-Path -LiteralPath $work) {
            $resolvedWork = [IO.Path]::GetFullPath((Resolve-Path -LiteralPath $work).Path)
            if (-not $resolvedWork.StartsWith($destinationPrefix, [StringComparison]::OrdinalIgnoreCase)) {
                throw "Refusing to remove a work directory outside the destination: $resolvedWork"
            }
            Remove-Item -LiteralPath $resolvedWork -Recurse -Force
        }
    }
}

$record = [ordered]@{
    schemaVersion = 1
    scope = 'Exact patched FFmpeg source and Flyleaf release source. The customized BtbN build infrastructure and linked-library sources remain outstanding.'
    artifacts = $records
}
$recordPath = Join-Path $Destination 'SHA256SUMS.json'
[IO.File]::WriteAllText(
    $recordPath,
    (($record | ConvertTo-Json -Depth 6) + "`n"),
    [Text.UTF8Encoding]::new($false))

Get-ChildItem -LiteralPath $Destination | Select-Object Name,Length
