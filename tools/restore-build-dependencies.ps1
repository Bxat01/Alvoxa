$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression.FileSystem

$cache = Join-Path $env:LOCALAPPDATA "Alvoxa\build-deps"
$packages = @(
    @{
        Name = "Microsoft.Web.WebView2"
        Version = "1.0.4258.31"
        Url = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/1.0.4258.31/microsoft.web.webview2.1.0.4258.31.nupkg"
        Sha256 = "56F7F4B8BF9AEE4B8EFEFBBDD4F67D5F74EBD1B100ED0806DA71BF76AF481AA9"
        RequiredFiles = @(
            "lib\net462\Microsoft.Web.WebView2.Core.dll",
            "lib\net462\Microsoft.Web.WebView2.Wpf.dll",
            "runtimes\win-x64\native\WebView2Loader.dll"
        )
    },
    @{
        Name = "Microsoft.Net.Compilers.Toolset"
        Version = "4.14.0"
        Url = "https://api.nuget.org/v3-flatcontainer/microsoft.net.compilers.toolset/4.14.0/microsoft.net.compilers.toolset.4.14.0.nupkg"
        Sha256 = "941A9CF3EA618D88D01A3DD6B1A45A06BCF07716A9F81CE4031CAA3EDD24A845"
        RequiredFiles = @("tasks\net472\csc.exe")
    }
)

New-Item -ItemType Directory -Path $cache -Force | Out-Null

foreach ($package in $packages) {
    $destination = Join-Path $cache "$($package.Name).$($package.Version)"
    $missing = @($package.RequiredFiles | Where-Object {
        -not (Test-Path -LiteralPath (Join-Path $destination $_) -PathType Leaf)
    })
    if ($missing.Count -eq 0) {
        continue
    }

    $archive = Join-Path ([System.IO.Path]::GetTempPath()) "$($package.Name).$($package.Version).nupkg"
    try {
        Write-Host "Downloading $($package.Name) $($package.Version) from NuGet..."
        & curl.exe --fail --location --retry 3 --silent --show-error $package.Url --output $archive
        if ($LASTEXITCODE -ne 0) {
            throw "Download failed for $($package.Name) $($package.Version)."
        }

        $actualHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
        if ($actualHash -ne $package.Sha256) {
            throw "SHA-256 verification failed for $($package.Name) $($package.Version)."
        }

        if (Test-Path -LiteralPath $destination) {
            Remove-Item -LiteralPath $destination -Recurse -Force
        }
        [System.IO.Compression.ZipFile]::ExtractToDirectory($archive, $destination)

        $missing = @($package.RequiredFiles | Where-Object {
            -not (Test-Path -LiteralPath (Join-Path $destination $_) -PathType Leaf)
        })
        if ($missing.Count -gt 0) {
            throw "The $($package.Name) package is incomplete: $($missing -join ', ')."
        }
    }
    finally {
        if (Test-Path -LiteralPath $archive) {
            Remove-Item -LiteralPath $archive -Force
        }
    }
}

Write-Host "Build dependencies are ready in $cache."
