param([string]$Installer, [switch]$SkipFfmpeg)
$ErrorActionPreference = 'Stop'

function Invoke-WebRequest {
    param($Uri, $Headers, $OutFile, [switch]$UseBasicParsing)
    $base = "https://github.com/digablesolutions/luotsi/releases/download/$env:TEST_TAG"
    switch ($Uri) {
        "https://api.github.com/repos/digablesolutions/luotsi/releases/tags/$env:TEST_TAG" {
            return @{ Content = (@{ tag_name = $env:TEST_TAG } | ConvertTo-Json) }
        }
        "$base/SHA256SUMS" { Copy-Item -LiteralPath $env:TEST_SUMS -Destination $OutFile }
        "$base/$env:TEST_ASSET" {
            if ($env:TEST_FAULT -eq 'interrupted') {
                Set-Content -LiteralPath $OutFile -Value partial
                throw 'simulated interruption'
            }
            Copy-Item -LiteralPath $env:TEST_ARCHIVE -Destination $OutFile
            if ($env:TEST_FAULT -eq 'corrupt') { Add-Content -LiteralPath $OutFile -Value x }
        }
        'https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-full_build-shared.zip' {
            Microsoft.PowerShell.Utility\Invoke-WebRequest -Uri $Uri -OutFile $OutFile
        }
        default { throw 'Unexpected installer request' }
    }
}

& $Installer -Version $env:TEST_TAG -SkipPathUpdate -SkipFfmpeg:$SkipFfmpeg
